// Ported from iOpenPod (src/iOpenPod/app/media/music_paths.py), Copyright (C) 2025-2026 John Gibbons,
// GPL-3.0-or-later.

using System.Text.RegularExpressions;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// Picks short, firmware-friendly song paths ("iPod_Control/Music/F07/WHAB.mp3") across the iPod's music folders.
/// Names already used — with any extension, including files about to be removed — are never reused, so old files
/// survive until the new database is safely in place. Collisions never make a name longer.
/// </summary>
public sealed partial class MusicPathAllocator
{
    private const int NamesPerDirectory = 26 * 26 * 26 * 26;
    private static readonly HashSet<string> Extensions = ["mp3", "m4a", "m4b", "m4v", "mp4", "wav", "aif", "aiff"];

    private readonly int _directoryCount;
    private readonly int _capacity;
    private readonly HashSet<int> _reserved = [];
    private readonly Func<string, bool>? _exists;
    private int _cursor;

    [GeneratedRegex(@"^ipod_control/music/f([0-9]{2,})/([a-z]{4})(?:\.[^/]+)?$")]
    private static partial Regex TrackPath();

    /// <param name="directoryCount">Number of Fxx music folders (the iPod's profile; 50 on an iPod classic).</param>
    /// <param name="occupiedPaths">Paths already in use, in any form (":iPod_Control:Music:F00:ABCD.mp3" works).</param>
    /// <param name="exists">Optional check that a path is free on the drive (relative path in, true = taken).</param>
    /// <param name="start">Starting slot; random by default (tests pass a fixed one).</param>
    public MusicPathAllocator(int directoryCount, IEnumerable<string> occupiedPaths, Func<string, bool>? exists = null, int? start = null)
    {
        if (directoryCount < 1) throw new ArgumentException("Song file names need at least one music folder.");
        _directoryCount = directoryCount;
        _capacity = directoryCount * NamesPerDirectory;
        _cursor = start is { } s ? ((s % _capacity) + _capacity) % _capacity : Random.Shared.Next(_capacity);
        _exists = exists;
        foreach (var path in occupiedPaths)
        {
            var normalized = path.Replace('\\', '/').Replace(':', '/').TrimStart('/').ToLowerInvariant();
            var match = TrackPath().Match(normalized);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, out var directory) || directory >= directoryCount
                || match.Groups[1].Value != directory.ToString("00")) continue;
            var name = 0;
            foreach (var letter in match.Groups[2].Value) name = name * 26 + (letter - 'a');
            _reserved.Add(name * directoryCount + directory);
        }
    }

    /// <summary>Reserve one unused name with this extension (e.g. "mp3"); returns "iPod_Control/Music/Fxx/ABCD.ext".</summary>
    public string Allocate(string extension)
    {
        extension = extension.ToLowerInvariant();
        if (!Extensions.Contains(extension)) throw new ArgumentException("Choose a supported iPod media file extension.");
        lock (_reserved)
        {
            while (_reserved.Count < _capacity)
            {
                var slot = _cursor;
                _cursor = (slot + 1) % _capacity;
                if (!_reserved.Add(slot)) continue;
                var (name, directory) = Math.DivRem(slot, _directoryCount);
                var letters = new char[4];
                for (var i = 3; i >= 0; i--) { letters[i] = (char)('A' + name % 26); name /= 26; }
                var path = $"iPod_Control/Music/F{directory:00}/{new string(letters)}.{extension}";
                if (_exists is null || !_exists(path)) return path;
            }
        }
        throw new InvalidOperationException("No unused four-letter song file names remain on this iPod. Remove unwanted songs first, then try again.");
    }
}
