using Wheelhouse.Cd;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// The CDs that can be played, by drive: the player opens their songs here, and an import or Eject has the drive freed first
/// and keeps it to itself (<see cref="Hold"/>). Any thread may ask; nothing here waits for a drive, except <see cref="Dispose"/>.
/// </summary>
public sealed class CdPlaybackDrives : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, CdPlaybackDrive> _drives = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Drives whose CD has gone, still letting go.</summary>
    private readonly List<(string Root, Task Done)> _closing = [];
    /// <summary>Drives kept for an import or Eject, with how many hold them.</summary>
    private readonly Dictionary<string, int> _held = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A CD that can be played from now on, in place of the drive's last one. The drive isn't touched until a song is opened.</summary>
    public CdPlaybackDrive Add(string root, CdToc toc, Func<ICdDrive> open)
    {
        var drive = new CdPlaybackDrive(toc, open);
        CdPlaybackDrive? old;
        lock (_lock)
        {
            _drives.TryGetValue(root, out old);
            _drives[root] = drive;
        }
        if (old is not null) CloseForGood(root, old);
        return drive;
    }

    /// <summary>The CD has gone. Its drive is closed in the background (one that hangs holds nothing up).</summary>
    public void Remove(string root, CdPlaybackDrive drive)
    {
        lock (_lock) if (_drives.TryGetValue(root, out var current) && ReferenceEquals(current, drive)) _drives.Remove(root);
        CloseForGood(root, drive);
    }

    private void CloseForGood(string root, CdPlaybackDrive drive)
    {
        lock (_lock)
        {
            _closing.RemoveAll(c => c.Done.IsCompleted);
            _closing.Add((root, Task.Run(drive.Dispose)));
        }
    }

    /// <summary>
    /// Stops reading the CD in this drive and opens no song of it until the result is disposed. <paramref name="free"/> is done
    /// once the drive is free for others; for the drive's last CD that is at most 2 s, as <see cref="CdPlaybackDrive.Dispose"/> waits.
    /// </summary>
    public IDisposable Hold(string root, out Task free)
    {
        lock (_lock)
        {
            _held[root] = _held.GetValueOrDefault(root) + 1;
            var waits = _closing.Where(c => string.Equals(c.Root, root, StringComparison.OrdinalIgnoreCase)).Select(c => c.Done).ToList();
            if (_drives.TryGetValue(root, out var drive)) waits.Add(drive.CloseAsync());
            free = Task.WhenAll(waits);
        }
        return new Held(this, root);
    }

    private sealed class Held(CdPlaybackDrives owner, string root) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            lock (owner._lock)
            {
                if (_done) return;
                _done = true;
                if (--owner._held[root] == 0) owner._held.Remove(root);
            }
        }
    }

    /// <summary>The sound of the CD song at this path; null when it is an ordinary file's path. For the player.</summary>
    /// <exception cref="IOException">That CD is no longer in the drive, or the drive is kept for something else.</exception>
    public IPcmStream? Open(string path)
    {
        if (!CdTracks.TryParse(path, out var root, out var number)) return null;
        lock (_lock)
        {
            if (_held.ContainsKey(root)) throw new IOException("The CD drive is being used for something else.");
            return _drives.TryGetValue(root, out var drive) ? drive.OpenSong(number) : throw new IOException("The CD is no longer in the drive.");
        }
    }

    /// <summary>Wheelhouse is closing: lets go of every drive, waiting a moment for each.</summary>
    public void Dispose()
    {
        Task[] closing;
        lock (_lock)
        {
            foreach (var (root, drive) in _drives) _closing.Add((root, Task.Run(drive.Dispose)));
            _drives.Clear();
            closing = [.. _closing.Select(c => c.Done)];
        }
        Task.WaitAll(closing, TimeSpan.FromSeconds(3));
    }
}
