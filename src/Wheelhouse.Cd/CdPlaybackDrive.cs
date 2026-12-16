using Wheelhouse.Core.Playback;

namespace Wheelhouse.Cd;

/// <summary>
/// One audio CD being played: hands out a stream per song and reads ahead for them on a thread of its own.
/// <list type="bullet">
/// <item><b>Nothing waits for the drive.</b> The drive is opened, read and closed on the reading thread alone, and the lock
/// is never held meanwhile: it only guards short copies and the book-keeping. What hasn't been read yet is silence.</item>
/// <item><b>Open periods.</b> The thread starts with the first song opened and ends when the last one is disposed, the CD or drive
/// goes away, or <see cref="CloseAsync"/> is called; the drive is then free for others. A song opened after that starts a
/// new period, which first waits (on its own thread) until the one before has let go of the drive.</item>
/// <item><b>Order.</b> The song being heard comes first until it has 2 s in hand, then the other songs' starts, then the heard
/// song up to 10 s.</item>
/// <item><b>Bad sectors.</b> A block that fails is read again sector by sector, each tried twice; what still fails is silence.
/// Each of those sectors is a step of its own, so a scratch in the next song can't starve the one being heard.</item>
/// </list>
/// </summary>
public sealed class CdPlaybackDrive : IDisposable
{
    private const int BufferSectors = 750;                              // 10 s
    private const int EnoughFrames = 2 * 75 * CdAudio.SamplesPerSector; // 2 s: then the other songs' starts may go first
    private const int QuietSpeed = 8;
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(2);

    private readonly CdToc _toc;
    private readonly Func<ICdDrive> _open;
    private readonly object _lock = new();
    private Period? _current;                      // the one new songs join; null = the next song starts one
    private Task _free = Task.CompletedTask;       // done when the newest period (so every earlier one too) has freed the drive
    private bool _disposed;

    /// <summary><paramref name="toc"/>: the disc these songs are on; another disc in the drive counts as taken out.
    /// <paramref name="open"/> opens the drive; it is called on the reading thread, and the drive is disposed there if it can be.</summary>
    public CdPlaybackDrive(CdToc toc, Func<ICdDrive> open) => (_toc, _open) = (toc, open);

    /// <summary>Part of this song (its number) couldn't be read and is silence. Once per opened song, on the reading thread.</summary>
    public event Action<int>? PartUnreadable;

    /// <summary>A song's sound, from its start. Returns at once; if the drive can't be opened, the stream's Read says so.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The disc has no audio track with this number.</exception>
    public IPcmStream OpenSong(int number)
    {
        lock (_lock) ObjectDisposedException.ThrowIf(_disposed, this);
        var track = _toc.Track(number);
        if (!track.IsAudio) throw new ArgumentOutOfRangeException(nameof(number), $"Track {number} isn't a song.");
        var song = new Song(this, number, track.StartLba, Math.Max(_toc.LengthSectors(number), 0));
        Period period;
        Task? before = null;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current is null)
            {
                _current = new Period();
                (before, _free) = (_free, _current.Freed.Task);
            }
            period = song.Period = _current;
            period.Songs.Add(song);
            Monitor.PulseAll(_lock);
        }
        if (before is not null) new Thread(() => Run(period, before)) { IsBackground = true, Name = "CD playback" }.Start();
        return song;
    }

    /// <summary>Stops reading. The task is done once the drive is free for others (at once if it already is). Songs still open
    /// give what they have in hand and then end; opening a song afterwards starts again.</summary>
    public Task CloseAsync()
    {
        lock (_lock)
        {
            if (_current is not null) End(_current);
            return _free;
        }
    }

    /// <summary><see cref="CloseAsync"/> for good, waiting at most 2 s for a drive that hangs.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        CloseAsync().Wait(DisposeWait);
    }

    // ---- the reading thread ------------------------------------------------------------------------------------

    /// <summary>One stretch of time with the drive open, and its thread. Everything in it is guarded by the lock.</summary>
    private sealed class Period
    {
        public readonly List<Song> Songs = new();
        public Song? Heard;                // the song Read most recently
        public bool Started;               // its turn with the drive has come
        public bool Ended;                 // no more reading; the thread frees the drive as soon as it can
        public bool Idle;                  // the thread waits for something to do
        public (CdReadErrorKind Kind, string Message, Exception? Inner)? Failure;
        // Asynchronously: whoever waits for the drive must not run on the reading thread.
        public readonly TaskCompletionSource Freed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The next thing to read: a block, or one sector of a block that failed.</summary>
    private readonly record struct Job(Song Song, int Turn, int Lba, int Count, bool Single, bool LastSingle, bool NoneReadSoFar);

    private void Run(Period period, Task before)
    {
        try
        {
            before.Wait();
            lock (_lock)
            {
                if (period.Songs.Count == 0) End(period);
                if (period.Ended) return;
                period.Started = true;
            }
            UseDrive(period);
        }
        catch (Exception e) { Fail(period, e, e.Message); }
        finally { period.Freed.SetResult(); }
    }

    private void UseDrive(Period period)
    {
        ICdDrive drive;
        try { drive = _open(); }
        catch (Exception e)
        {
            Fail(period, e, e.Message);
            return;
        }
        var speedAsked = false;
        try
        {
            if (HasEnded(period)) return;
            CdToc toc;
            try { toc = drive.ReadToc(); }
            catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError)
            {
                if (HasEnded(period)) return;
                toc = drive.ReadToc();   // a drive that was just asleep may fail once
            }
            if (!toc.IsSameDisc(_toc)) throw OtherDisc();
            if (HasEnded(period)) return;
            speedAsked = true;
            SetSpeed(drive, QuietSpeed);
            var block = new byte[SecureReader.BlockSectors * CdAudio.SectorBytes];
            while (NextJob(period) is { } job) Do(period, drive, job, block);
        }
        catch (Exception e)
        {
            Fail(period, e, (e as CdReadException)?.Kind switch
            {
                CdReadErrorKind.NoDisc => "The CD was taken out.",
                CdReadErrorKind.DriveGone => "The CD drive was unplugged.",
                _ => e.Message,
            });
        }
        finally
        {
            if (speedAsked) SetSpeed(drive, null);
            try { (drive as IDisposable)?.Dispose(); }
            catch (Exception) { /* nothing more to be done with it */ }
        }
    }

    private static CdReadException OtherDisc() => new(-1, "Another CD is in the drive", CdReadErrorKind.NoDisc);

    /// <summary>A drive that refuses runs at its own speed, which is fine.</summary>
    private static void SetSpeed(ICdDrive drive, int? times)
    {
        try { drive.TrySetSpeed(times); }
        catch (Exception) { }
    }

    /// <summary>Waits until there is something to read; null = the period has ended.</summary>
    private Job? NextJob(Period period)
    {
        lock (_lock)
            while (true)
            {
                if (period.Ended) return null;
                if (Choose(period) is { } song) return song.NextJob();
                period.Idle = true;
                Monitor.Wait(_lock);
                period.Idle = false;
            }
    }

    /// <summary>Whose turn it is to be read, or null when every song has enough. Under the lock; also asked on the audio thread.</summary>
    private static Song? Choose(Period period)
    {
        var heard = period.Heard;
        if (heard is { CanRead: true } && heard.FramesInHand < EnoughFrames) return heard;
        foreach (var song in period.Songs)
            if (song != heard && song.CanRead) return song;
        return heard is { CanRead: true } ? heard : null;
    }

    private void Do(Period period, ICdDrive drive, in Job job, byte[] block)
    {
        var bytes = block.AsSpan(0, job.Count * CdAudio.SectorBytes);
        var read = TryRead(drive, job, bytes);
        if (!read && job.Single)
        {
            if (!IsWanted(period, job)) return;
            read = TryRead(drive, job, bytes);
            if (!read) bytes.Clear();
        }
        // Windows doesn't always say clearly that the disc has gone: when nothing of a block could be read, look.
        if (!read && job is { LastSingle: true, NoneReadSoFar: true } && IsWanted(period, job)) CheckDisc(drive);
        bool tell;
        lock (_lock)
        {
            if (!IsWanted(period, job)) return;   // closed or moved meanwhile: this is for the old place
            tell = job.Song.Take(job, read, bytes);
        }
        if (!tell) return;
        try { PartUnreadable?.Invoke(job.Song.Number); }
        catch (Exception) { /* whoever listens can't stop the music */ }
    }

    private static bool TryRead(ICdDrive drive, in Job job, Span<byte> into)
    {
        try
        {
            drive.ReadSectors(job.Lba, job.Count, into);
            return true;
        }
        catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError) { return false; }
    }

    /// <summary>Throws if the disc or drive has gone, or the disc is another one; a drive that merely can't tell is believed to
    /// have it still.</summary>
    private void CheckDisc(ICdDrive drive)
    {
        CdToc toc;
        try { toc = drive.ReadToc(); }
        catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError) { return; }
        if (!toc.IsSameDisc(_toc)) throw OtherDisc();
    }

    private bool IsWanted(Period period, in Job job)
    {
        lock (_lock) return !period.Ended && job.Song.Turn == job.Turn;
    }

    private bool HasEnded(Period period)
    {
        lock (_lock) return period.Ended;
    }

    /// <summary>Under the lock: no more reading, and the next song starts a new period.</summary>
    private void End(Period period)
    {
        period.Ended = true;
        if (_current == period) _current = null;
        Monitor.PulseAll(_lock);
    }

    /// <summary>Every open song fails from now on. Nothing happens if the period had ended anyway.</summary>
    private void Fail(Period period, Exception e, string message)
    {
        lock (_lock)
        {
            if (period.Ended) return;
            period.Failure = ((e as CdReadException)?.Kind ?? CdReadErrorKind.DriveGone, message, e);
            End(period);
        }
    }

    // ---- a song ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A song and what is in hand of it: the sectors from the one the position is in up to (not including)
    /// <see cref="_next"/>. A sector's place in the ring follows from its number, so nothing needs moving.
    /// </summary>
    private sealed class Song : IPcmStream
    {
        private readonly CdPlaybackDrive _owner;
        private readonly int _startLba, _sectors, _ringSectors;
        private byte[] _ring;
        private long _position;                    // frames
        private int _next;                         // the next sector to read, from the song's start
        private int _singleFrom, _singleTo;        // the block being read sector by sector, while _next < _singleTo
        private int _failed;                       // sectors of that block that couldn't be read
        private bool _tellDue, _told;              // PartUnreadable
        private bool _disposed;

        public Period Period = null!;              // set by OpenSong before anyone else sees the song
        public int Number { get; }
        /// <summary>Goes up when what is being read for the song is no longer wanted.</summary>
        public int Turn { get; private set; }

        public Song(CdPlaybackDrive owner, int number, int startLba, int sectors)
        {
            (_owner, Number, _startLba, _sectors) = (owner, number, startLba, sectors);
            _ringSectors = Math.Min(sectors, BufferSectors);
            _ring = GC.AllocateUninitializedArray<byte>(_ringSectors * CdAudio.SectorBytes);
            LengthFrames = (long)sectors * CdAudio.SamplesPerSector;
        }

        public long LengthFrames { get; }

        public long PositionFrames
        {
            get { lock (_owner._lock) return _position; }
            set
            {
                lock (_owner._lock)
                {
                    if (_disposed) return;
                    var to = Math.Clamp(value, 0, LengthFrames);
                    var sector = (int)(to / CdAudio.SamplesPerSector);
                    // Forward inside what is in hand, or in the very sector that comes next: reading just goes on.
                    var keep = sector == _next || to >= _position && sector < _next;
                    _position = to;
                    if (!keep)
                    {
                        Turn++;
                        _next = sector;
                        _singleFrom = _singleTo = _failed = 0;
                    }
                    Monitor.PulseAll(_owner._lock);
                }
            }
        }

        public int Read(Span<byte> buffer)
        {
            int given, wanted;
            bool ended;
            (CdReadErrorKind Kind, string Message, Exception? Inner)? failure;
            lock (_owner._lock)
            {
                if (_disposed) return 0;
                (ended, failure) = (Period.Ended, Period.Failure);
                wanted = (int)Math.Min(buffer.Length / CdAudio.BytesPerSample, LengthFrames - _position) * CdAudio.BytesPerSample;
                given = failure is null ? (int)Math.Min(wanted, FramesInHand * CdAudio.BytesPerSample) : 0;
                if (given > 0)
                {
                    var at = (int)(_position * CdAudio.BytesPerSample % _ring.Length);
                    var first = Math.Min(given, _ring.Length - at);
                    _ring.AsSpan(at, first).CopyTo(buffer);
                    _ring.AsSpan(0, given - first).CopyTo(buffer[first..]);
                    _position += given / CdAudio.BytesPerSample;
                }
                Period.Heard = this;
                if (Period.Idle && Choose(Period) is not null) Monitor.PulseAll(_owner._lock);
            }
            if (failure is { } f) throw new CdReadException(-1, f.Message, f.Kind, f.Inner);
            if (ended) return given;
            buffer[given..wanted].Clear();
            return wanted;
        }

        public void Dispose()
        {
            lock (_owner._lock)
            {
                if (_disposed) return;
                _disposed = true;
                Turn++;
                _ring = [];
                Period.Songs.Remove(this);
                if (Period.Heard == this) Period.Heard = null;
                // A period still waiting for the drive stays for the next song, so clicking about while a drive hangs
                // doesn't pile up threads.
                if (Period.Songs.Count == 0 && Period is { Started: true, Ended: false }) _owner.End(Period);
            }
        }

        // For the reading thread, under the lock.

        public long FramesInHand => Math.Max((long)_next * CdAudio.SamplesPerSector - _position, 0);

        private int NextCount => _next < _singleTo ? 1 : Math.Min(SecureReader.BlockSectors, _sectors - _next);

        /// <summary>There is more to read, and room for all of it (no small reads while the song plays).</summary>
        public bool CanRead => _next < _sectors && _ringSectors - (_next - (int)(_position / CdAudio.SamplesPerSector)) >= NextCount;

        public Job NextJob() => new(this, Turn, _startLba + _next, NextCount,
            Single: _next < _singleTo, LastSingle: _next == _singleTo - 1, NoneReadSoFar: _failed == _next - _singleFrom);

        /// <summary>Takes what was read (silence for a single sector that failed twice), or goes on sector by sector with a block
        /// that failed. True = tell now that part of the song can't be read: only once the disc is known to be there.</summary>
        public bool Take(in Job job, bool read, ReadOnlySpan<byte> bytes)
        {
            if (!read && !job.Single)
            {
                (_singleFrom, _singleTo, _failed) = (_next, _next + job.Count, 0);
                return false;
            }
            if (!read)
            {
                _failed++;
                _tellDue = true;
            }
            var at = _next % _ringSectors * CdAudio.SectorBytes;
            var first = Math.Min(bytes.Length, _ring.Length - at);
            bytes[..first].CopyTo(_ring.AsSpan(at));
            bytes[first..].CopyTo(_ring);
            _next += job.Count;
            if (!_tellDue || _told || !read && !job.LastSingle) return false;
            return _told = true;
        }
    }
}
