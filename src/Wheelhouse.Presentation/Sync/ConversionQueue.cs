using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Converts songs ahead of the copying (spec "Pipeline"): up to <c>parallelism</c> at once, at most
/// <c>lookAheadSongs</c> songs / <c>lookAheadBytes</c> estimated bytes converted but not yet released (failed songs don't
/// count). Files go in its own temp folder, deleted on Release and on Dispose. Songs start in the order given; a song
/// someone is waiting for (<see cref="Get"/>) may start past the look-ahead limits, so a wait never blocks forever.
/// A song starts only if the temp drive keeps twice its estimate plus <see cref="SpareBytes"/> free, counting the
/// conversions already running (their space is reserved under the lock, so parallel starts can't all pass at once).
/// </summary>
public sealed class ConversionQueue : IDisposable
{
    /// <summary>Free space always left on the PC's temp drive, on top of twice the song's estimate.</summary>
    public const long SpareBytes = 1L << 30;
    public const string NoRoom = "there isn't enough free space on your PC to convert it";
    /// <summary>Leftover folders of this kind (from a crash) older than this are swept when a queue starts.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);
    public const string FolderPrefix = "Wheelhouse-convert-";

    private readonly IAudioConverter _converter;
    private readonly int _parallelism;
    private readonly int _lookAheadSongs;
    private readonly long _lookAheadBytes;
    private readonly Func<long> _freeSpace;
    private readonly object _gate = new();
    private readonly List<Entry> _order = [];
    private readonly Dictionary<long, Entry> _byId = [];
    private readonly List<Task> _workers = [];
    /// <summary>How many times each song was queued (for unique file names).</summary>
    private readonly Dictionary<long, int> _queued = [];
    private bool _disposed;
    /// <summary>Conversions running now, dropped ones included (they still use a slot until they stop).</summary>
    private int _running;
    /// <summary>Twice the estimates of the conversions running now: space they may still take on the temp drive.</summary>
    private long _reserved;

    /// <summary>The folder the converted files go in (made by this queue, removed on Dispose).</summary>
    public string Folder { get; }

    private enum State { Waiting, Running, Done }

    private sealed class Entry(Track song, IpodPlan plan, long estimate, string path)
    {
        public Track Song { get; } = song;
        public IpodPlan Plan { get; } = plan;
        public long Estimate { get; } = estimate;
        public string Path { get; } = path;
        /// <summary>Where the converter says it wrote the file (normally <see cref="Path"/>).</summary>
        public string? ResultPath { get; set; }
        public State State { get; set; }
        public bool Failed { get; set; }
        public bool Wanted { get; set; }
        /// <summary>Released or dropped: its file is deleted as soon as its conversion is over.</summary>
        public bool Gone { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public TaskCompletionSource<ConversionResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Counts against the look-ahead: converting now, or converted and not yet released.</summary>
        public bool Holds => State == State.Running || (State == State.Done && !Failed);
    }

    /// <param name="freeSpace">Free bytes on the temp drive (tests pass a fake); null = ask the drive.</param>
    public ConversionQueue(IAudioConverter converter, string tempRoot, int parallelism, int lookAheadSongs, long lookAheadBytes,
        Func<long>? freeSpace = null)
    {
        _converter = converter;
        _parallelism = Math.Max(1, parallelism);
        _lookAheadSongs = Math.Max(1, lookAheadSongs);
        _lookAheadBytes = Math.Max(1, lookAheadBytes);
        SweepStale(tempRoot, DateTime.UtcNow);
        Folder = Path.Combine(tempRoot, FolderPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        _freeSpace = freeSpace ?? DriveFreeSpace;
    }

    /// <summary>Deletes this queue's kind of folder (only <see cref="FolderPrefix"/>*) left in <paramref name="tempRoot"/> for over a day.</summary>
    public static void SweepStale(string tempRoot, DateTime utcNow)
    {
        try
        {
            if (!Directory.Exists(tempRoot)) return;
            foreach (var dir in Directory.EnumerateDirectories(tempRoot, FolderPrefix + "*"))
            {
                try
                {
                    if (utcNow - Directory.GetLastWriteTimeUtc(dir) > StaleAfter) Directory.Delete(dir, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private long DriveFreeSpace()
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return long.MaxValue; }
    }

    /// <summary>
    /// Songs in the order they will be needed. Replaces any earlier order: songs no longer listed are cancelled/deleted,
    /// and a song whose plan changed is converted again.
    /// </summary>
    public void SetOrder(IReadOnlyList<(Track Song, IpodPlan Plan)> songs)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var keep = new HashSet<long>();
            var order = new List<Entry>();
            foreach (var (song, plan) in songs)
            {
                if (!keep.Add(song.Id)) continue;
                if (_byId.TryGetValue(song.Id, out var old) && old.Plan != plan)
                {
                    _order.Remove(old);
                    Drop(old);
                }
                if (!_byId.TryGetValue(song.Id, out var entry))
                {
                    // "{id}.m4a"; a song queued again gets "{id}-2.m4a" so an old worker still finishing can't delete the new file.
                    var n = _queued[song.Id] = _queued.GetValueOrDefault(song.Id) + 1;
                    entry = new Entry(song, plan, Math.Max(0, FormatInfo.EstimateIpodBytes(song, plan)),
                        Path.Combine(Folder, song.Id + (n > 1 ? "-" + n : "") + FormatInfo.OutputExtension(plan)));
                    _byId[song.Id] = entry;
                }
                order.Add(entry);
            }
            foreach (var dropped in _order.Where(e => !keep.Contains(e.Song.Id)).ToList()) Drop(dropped);
            _order.Clear();
            _order.AddRange(order);
            Pump();
        }
    }

    /// <summary>Blocks until this song is converted (or failed). Throws OperationCanceledException on ct.</summary>
    public ConversionResult Get(long trackId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task<ConversionResult> task;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_byId.TryGetValue(trackId, out var entry)) return ConversionResult.Fail("it wasn't queued for converting");
            entry.Wanted = true;
            Pump();
            task = entry.Result.Task;
        }
        try { task.Wait(ct); }
        catch (AggregateException e) when (e.InnerException is OperationCanceledException) { throw new OperationCanceledException(ct); }
        return task.Result;
    }

    /// <summary>The song was copied (or given up): delete its file and make room for the next.</summary>
    public void Release(long trackId)
    {
        lock (_gate)
        {
            if (_byId.TryGetValue(trackId, out var entry))
            {
                _order.Remove(entry);
                Drop(entry);
            }
            if (!_disposed) Pump();
        }
    }

    /// <summary>Cancels the workers and deletes the temp folder with everything in it.</summary>
    public void Dispose()
    {
        Task[] workers;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var e in _byId.Values.ToList()) Drop(e);
            _order.Clear();
            workers = [.. _workers];
        }
        var finished = true;
        try { finished = Task.WaitAll(workers, TimeSpan.FromSeconds(30)); }
        catch (AggregateException) { /* each worker reports its own result */ }
        if (!TryDeleteFolder() && !finished)
        {
            // A converter still holding a file open: give it a moment more, then try once again.
            try { Task.WaitAll(workers, TimeSpan.FromSeconds(5)); }
            catch (AggregateException) { }
            TryDeleteFolder();
        }
    }

    private bool TryDeleteFolder()
    {
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Forgets a song: cancels its conversion, deletes its file (now, or when its worker finishes). Under the lock.</summary>
    private void Drop(Entry entry)
    {
        if (_byId.TryGetValue(entry.Song.Id, out var current) && current == entry) _byId.Remove(entry.Song.Id);
        entry.Gone = true;
        switch (entry.State)
        {
            case State.Waiting:
                entry.State = State.Done;
                entry.Failed = true;
                entry.Result.TrySetResult(ConversionResult.Fail("it was taken off the list"));
                entry.Cancel.Dispose();
                break;
            case State.Running:
                entry.Cancel.Cancel();   // the worker deletes the file and disposes the token when it stops
                break;
            default:
                DeleteFiles(entry);
                break;
        }
    }

    /// <summary>Starts conversions in order while there is a free slot, room ahead and room on the drive. Under the lock.</summary>
    private void Pump()
    {
        var heldSongs = _order.Count(e => e.Holds);
        var heldBytes = _order.Where(e => e.Holds).Sum(e => e.Estimate);
        var blocked = false;
        long? free = null;   // asked once per pass; _reserved covers what this pass starts
        foreach (var e in _order)
        {
            if (_running >= _parallelism) return;
            if (e.State != State.Waiting) continue;
            blocked |= heldSongs > 0 && (heldSongs + 1 > _lookAheadSongs || heldBytes + e.Estimate > _lookAheadBytes);
            // Strictly in order: once a song waits for room, only a song someone is waiting for may start.
            if (blocked && !e.Wanted) continue;
            free ??= _freeSpace();
            if (free.Value - _reserved < e.Estimate * 2 + SpareBytes)
            {
                // Others still converting may free their reserve: wait for them (each finish pumps again).
                if (_running > 0) return;
                // A song nobody waits for yet waits too: Release (files deleted) and Get (Wanted) pump again.
                if (!e.Wanted)
                {
                    blocked = true;
                    continue;
                }
                // Wanted, nothing running and still no room: this song fails now (holding no room).
                e.State = State.Done;
                e.Failed = true;
                e.Result.TrySetResult(ConversionResult.Fail(NoRoom));
                e.Cancel.Dispose();
                continue;
            }
            e.State = State.Running;
            _running++;
            _reserved += e.Estimate * 2;
            heldSongs++;
            heldBytes += e.Estimate;
            _workers.RemoveAll(w => w.IsCompleted);
            _workers.Add(Task.Run(() => Work(e)));
        }
    }

    private void Work(Entry e)
    {
        ConversionResult result;
        try { result = _converter.Convert(e.Song, e.Plan, e.Path, e.Cancel.Token); }
        catch (OperationCanceledException) { result = ConversionResult.Fail("the conversion was stopped"); }
        catch (Exception ex) { result = ConversionResult.Fail(ex.Message); }

        lock (_gate)
        {
            _running--;
            _reserved -= e.Estimate * 2;
            e.State = State.Done;
            e.Failed = !result.Ok;
            e.ResultPath = result.Audio?.Path;
            e.Cancel.Dispose();
            if (e.Gone || e.Failed) DeleteFiles(e);
            e.Result.TrySetResult(result);
            if (!_disposed) Pump();
        }
    }

    private static void DeleteFiles(Entry e)
    {
        TryDelete(e.Path);
        if (e.ResultPath is { } other && !string.Equals(other, e.Path, StringComparison.OrdinalIgnoreCase)) TryDelete(other);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
