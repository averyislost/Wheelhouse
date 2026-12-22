#if DEBUG
using System.IO;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.App.Practice;

/// <summary>"checkup-made-up": a small library with something for every check. Its files are empty and in the run's temp folder.</summary>
public static class CheckupSongs
{
    public static IReadOnlyList<Track> Create(string folder)
    {
        var songs = new List<Track>();
        Track Add(string artist, string album, int number, string title, AudioFormat format = AudioFormat.Flac, int kbps = 900, bool file = true, string? root = null)
        {
            var path = Path.Combine(root ?? folder, artist, album, $"{number:00} {title}{(format == AudioFormat.Mp3 ? ".mp3" : ".flac")}");
            if (file)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, []);
            }
            var song = new Track
            {
                Path = path, Title = title, Artist = artist, AlbumArtist = artist, Album = album, TrackNumber = number, TrackCount = 0, Genre = "Rock", Year = 2004,
                Format = format, Bitrate = kbps, SampleRate = 44100, BitsPerSample = 16, DurationMs = 180_000 + songs.Count * 3000, FileSize = 1000,
                HasEmbeddedArtwork = true, DateAddedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(songs.Count),
            };
            songs.Add(song);
            return song;
        }

        foreach (var n in Enumerable.Range(1, 6)) Add("The Paper Kites Club", "Harbour Lights", n, $"Harbour Song {n}").HasEmbeddedArtwork = false;
        foreach (var n in Enumerable.Range(1, 4)) Add("Low Tide", "Night Ferry", n, $"Ferry Song {n}").HasEmbeddedArtwork = false;
        foreach (var n in new[] { 1, 2, 3, 5, 6, 8, 9, 10, 11, 12 }) Add("Anna Quist", "Twelve Rooms", n, $"Room {n}").TrackCount = 12;
        foreach (var n in new[] { 2, 5, 9 }) Add("Old Lantern", "Long Way Down", n, $"Step {n}", AudioFormat.Mp3, 128);
        var bare = Add("Mossbank", "Field Notes", 1, "Barley", AudioFormat.Mp3, 320);
        (bare.Genre, bare.Year) = ("", 0);
        Add("Mossbank", "Field Notes", 2, "Clover", AudioFormat.Mp3, 320).Genre = "";
        var (one, two, three) = (Add("Red Kettle", "Steam", 1, "Whistle"), Add("Red Kettle", "Best of Red Kettle", 1, "Whistle", AudioFormat.Mp3, 256), Add("Red Kettle", "Steam (Old Copy)", 1, "Whistle", AudioFormat.Mp3, 128));
        (two.DurationMs, three.DurationMs) = (one.DurationMs + 400, one.DurationMs + 900);
        Add("Winter Coats", "First Snow", 1, "Mittens", file: false);
        Add("Winter Coats", "First Snow", 2, "Scarf", file: false);
        foreach (var n in Enumerable.Range(1, 8)) Add("Far Away", "On Another Drive", n, $"Distant Song {n}", file: false, root: @"Q:\Music");
        return songs;
    }
}
#endif
