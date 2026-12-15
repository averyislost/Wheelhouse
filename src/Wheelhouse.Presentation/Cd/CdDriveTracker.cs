using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// The logic of "which audio CDs are in the drives" (the sibling of IpodDriveTracker): reads the drives' tables of
/// contents on a background thread, leaves out discs without songs, and raises <see cref="Changed"/> only when a disc
/// came, went or was swapped. A Windows notice asks for another look after 0.5 s, 2 s, 5 s and 10 s, because a CD takes a
/// while to spin up (so does the start), and only at the drives it names, so plugging in an iPod never wakes the CD drive
/// (the search for iPods leaves CD drives alone too: IpodDevice.MayBeIpod).
/// </summary>
public sealed class CdDriveTracker : ICdWatcher
{
    private static readonly TimeSpan[] DefaultDelays = [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];
    private const uint AllDrives = uint.MaxValue;

    private readonly Func<IReadOnlyList<string>> _drives;
    private readonly Func<string, CdToc> _readToc;
    private readonly Action<string, Exception>? _onError;
    private readonly IReadOnlyList<TimeSpan> _delays;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly CancellationTokenSource _cts = new();
    /// <summary>Guards <see cref="_current"/>.</summary>
    private readonly object _lock = new();
    /// <summary>One look at a time, so an older one can't land after a newer one.</summary>
    private readonly object _scanLock = new();
    private readonly List<Task> _pending = [];
    private IReadOnlyList<CdSeen> _current = [];
    private volatile bool _disposed;

    /// <param name="drives">The roots of the CD drives ("D:\"), with or without a disc. Runs on a background thread.</param>
    /// <param name="readToc">Reads the disc in a drive. May be slow; a <see cref="CdReadException"/> means there is no
    /// disc (or none that can be read).</param>
    /// <param name="onError">Told about anything else that threw (what failed, the exception).</param>
    /// <param name="delays">When to look again after a Windows notice.</param>
    /// <param name="wait">Waits for a delay (tests pass one that returns at once).</param>
    public CdDriveTracker(Func<IReadOnlyList<string>> drives, Func<string, CdToc> readToc, Action<string, Exception>? onError = null,
        IReadOnlyList<TimeSpan>? delays = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _drives = drives;
        _readToc = readToc;
        _onError = onError;
        _delays = delays ?? DefaultDelays;
        _wait = wait ?? Task.Delay;
    }

    public IReadOnlyList<CdSeen> Current
    {
        get { lock (_lock) return _current; }
    }

    public event EventHandler? Changed;

    /// <summary>The first look at every drive, started at once in the background, and the same later looks as after a
    /// notice: a disc that was already in gets no notice, and its drive may still be spinning up.</summary>
    public void Start()
    {
        _ = RescanAsync();
        LookAgainSoon();
    }

    /// <summary>Looks now (on a background thread). Completes once the look and any <see cref="Changed"/> are done.</summary>
    /// <param name="letters">The drives to look at, one bit per letter (bit 0 = A, as Windows' notices have them).</param>
    public Task RescanAsync(uint letters = AllDrives)
    {
        if (_disposed) return Task.CompletedTask;
        return Track(Task.Run(() => Rescan(letters)));
    }

    public void LookAgainSoon() => _ = VolumeEventAsync(AllDrives);

    /// <summary>A disc or drive arrived or left: looks again after each delay. Completes when the last look is done.</summary>
    public Task VolumeEventAsync(uint letters)
    {
        if (_disposed) return Task.CompletedTask;
        var waits = _delays.Select(d => _wait(d, _cts.Token)).ToList();
        return Track(Task.WhenAll(waits.Select(async w =>
        {
            try { await w.ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            await RescanAsync(letters).ConfigureAwait(false);
        })));
    }

    /// <summary>Waits until no look is running or waiting.</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                tasks = [.. _pending];
            }
            if (tasks.Length == 0) return;
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (Exception) { /* a failed task has nothing left to wait for */ }
        }
    }

    private Task Track(Task task)
    {
        lock (_pending)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
        return task;
    }

    private void Rescan(uint letters)
    {
        bool changed;
        lock (_scanLock)
        {
            if (_disposed) return;
            IReadOnlyList<string> drives;
            try { drives = _drives().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Report("Looking for CD drives failed", e);
                return;
            }
            var before = Current;
            var found = new List<CdSeen>();
            foreach (var drive in drives)
            {
                if (_disposed) return;
                var seen = IsIn(letters, drive) ? Look(drive) : before.FirstOrDefault(c => Same(c.Drive, drive));
                if (seen is not null) found.Add(seen);
            }
            changed = found.Count != before.Count || found.Zip(before).Any(p => !Same(p.First.Drive, p.Second.Drive) || !p.First.Toc.IsSameDisc(p.Second.Toc));
            if (changed) lock (_lock) _current = found;
        }
        if (changed && !_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The disc in the drive, or null: none, one without songs, or one that can't be read (tried twice).</summary>
    private CdSeen? Look(string drive)
    {
        for (var attempt = 1; ; attempt++)
            try
            {
                var toc = _readToc(drive);
                return toc.FirstAudio is null ? null : new CdSeen(drive, toc);
            }
            catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError && attempt == 1) { }
            catch (Exception e) when (e is CdReadException or ArgumentException) { return null; }   // also: the drive has just gone
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Report("Looking at the CD failed", e);
                return null;
            }
    }

    private void Report(string what, Exception e)
    {
        try { _onError?.Invoke(what, e); }
        catch (Exception) { /* logging must not break the watching */ }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsIn(uint letters, string drive)
    {
        var i = drive.Length == 0 ? -1 : char.ToUpperInvariant(drive[0]) - 'A';
        return i is >= 0 and < 26 ? (letters >> i & 1) == 1 : letters == AllDrives;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
    }
}
