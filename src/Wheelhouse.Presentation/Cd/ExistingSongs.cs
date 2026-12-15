using System.Text.RegularExpressions;
using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Presentation.Cd;

/// <summary>A song to look for: what its file would be named after, and how long it is on the CD.</summary>
internal sealed record SongToFind(int Number, RipTrackInfo Info, long DurationMs);

/// <summary>A file that already holds a song of the CD. <paramref name="Quality"/>: "FLAC", "MP3 320".
/// <paramref name="IsSame"/>: the format (and bit rate) that the import would make.</summary>
public sealed record ExistingSong(int Number, string Path, string Quality, bool IsSame);

/// <summary>The answer to <see cref="ExistingSongsQuestion"/>.</summary>
public enum ExistingSongsAnswer { Cancel, Import, OnlyTheOthers }

/// <summary>What to ask before an import that finds its songs in the folder. <paramref name="Primary"/> goes on with every
/// ticked song; <paramref name="Others"/> (null = not offered) leaves out the songs that would be overwritten.</summary>
public sealed record ExistingSongsQuestion(string Title, string Message, string Primary, string? Others, IReadOnlyList<string> Files);

/// <summary>
/// Which songs of a CD are already in the folder an import would put them in. A song's file is known by its name
/// ("01 Title", also "01 Title (2)", with any music file's ending) and its length, so a different recording that happens
/// to have the same name isn't taken for it. Reads files: never on the UI thread.
/// </summary>
internal static partial class ExistingSongs
{
    /// <summary>The same song from another pressing can differ a little.</summary>
    private const long LengthTolerance = 5000;

    [GeneratedRegex(@" \(\d{1,4}\)$")]
    private static partial Regex CopyNumber();

    public static IReadOnlyList<ExistingSong> Find(string root, IReadOnlyList<SongToFind> songs, RipFormat format, RipFolderLayout layout, CancellationToken ct)
    {
        var found = new List<ExistingSong>();
        var listed = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in songs)
        {
            // The room for the title depends a little on the format, so a long name can differ by a character.
            List<string> names;
            try { names = new[] { RipCodec.Flac, RipCodec.Mp3 }.Select(c => RipNaming.PathFor(root, song.Info, new RipFormat(c), layout)).ToList(); }
            catch (PathTooLongException) { continue; }   // the import says so
            var stems = names.Select(n => Path.GetFileNameWithoutExtension(n)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var folder = Path.GetDirectoryName(names[0])!;
            if (!listed.TryGetValue(folder, out var files)) listed[folder] = files = MusicFilesIn(folder);
            // "01 Title" before "01 Title (2)": the first is the one to overwrite.
            foreach (var path in files.Where(f => IsNamed(f, stems)).OrderBy(f => f.Length).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var track = TagReader.Read(path);
                if (track.ReadFailed || Math.Abs(track.DurationMs - song.DurationMs) > LengthTolerance) continue;
                var quality = Quality(track);
                found.Add(new ExistingSong(song.Number, path, quality, quality == Quality(format)));
            }
        }
        return found;
    }

    private static bool IsNamed(string path, HashSet<string> stems)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        return stems.Contains(stem) || stems.Contains(CopyNumber().Replace(stem, ""));
    }

    private static List<string> MusicFilesIn(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(FormatInfo.IsAudioFile).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string Quality(RipFormat f) => f.Codec.ToString().ToUpperInvariant() + (f.IsLossless ? "" : $" {f.Bitrate}");

    /// <summary>"FLAC", "AAC 256". A file says its average bit rate, which is a little off the one it was made with.</summary>
    internal static string Quality(Track t)
    {
        var name = FormatInfo.ShortName(t.Format);
        if (FormatInfo.IsLossless(t.Format) || t.Bitrate <= 0) return name;
        var usual = RipFormat.Bitrates.MinBy(b => Math.Abs(b - t.Bitrate));
        return $"{name} {(Math.Abs(usual - t.Bitrate) <= usual * 0.08 ? usual : t.Bitrate)}";
    }

    /// <summary>The file each song would overwrite: its first one in the same format.</summary>
    public static IReadOnlyDictionary<int, string> ToOverwrite(IReadOnlyList<ExistingSong> found) =>
        found.Where(f => f.IsSame).GroupBy(f => f.Number).ToDictionary(g => g.Key, g => g.First().Path);

    /// <summary>Null when there is nothing to ask.</summary>
    /// <param name="ticked">How many songs are to be imported.</param>
    public static ExistingSongsQuestion? Ask(IReadOnlyList<ExistingSong> found, int ticked, RipFormat format)
    {
        if (found.Count == 0) return null;
        var wanted = Quality(format);
        var overwrite = ToOverwrite(found);
        // The rest are there in other formats only: "2 as MP3 320, 1 as AAC 256 and MP3 128".
        var otherwise = found.Where(f => !overwrite.ContainsKey(f.Number)).GroupBy(f => f.Number)
            .Select(g => string.Join(" and ", g.Select(f => f.Quality).Distinct())).GroupBy(q => q).Select(g => (Quality: g.Key, Count: g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Quality, StringComparer.Ordinal).ToList();
        var added = otherwise.Sum(o => o.Count);
        var qualities = otherwise.Count == 1 ? otherwise[0].Quality : string.Join(", ", otherwise.Select(o => $"{o.Count} as {o.Quality}"));

        var files = found.Where(f => !f.IsSame || overwrite[f.Number] == f.Path).OrderBy(f => f.Number)
            .Select(f => $"{Path.GetFileName(f.Path)}  ({f.Quality}{(f.IsSame ? ", would be overwritten" : "")})").ToList();

        if (overwrite.Count == 0)
            return new ExistingSongsQuestion(added == 1 ? "Song already in the folder" : "Songs already in the folder",
                $"{Of(added, ticked)} already in the folder in a different format: {qualities}.\n\n"
                + $"Import {(ticked == 1 ? "it" : "the songs")} as {wanted} anyway? The existing files stay, and the new ones are added to the folder.",
                $"Import as {wanted}", null, files);

        var message = $"{Of(overwrite.Count, ticked)} already in the folder as {wanted}.";
        if (added > 0)
            message += $"\n\n{added} more {(added == 1 ? "is" : "are")} there in a different format: {qualities}. Those files stay, and new {wanted} files are added to the folder.";
        message += overwrite.Count == 1 ? "\n\nOverwrite the existing file? It is replaced for good." : $"\n\nOverwrite the {overwrite.Count} existing files? They are replaced for good.";
        return new ExistingSongsQuestion(overwrite.Count == 1 ? "Overwrite existing file?" : "Overwrite existing files?", message,
            "Overwrite", overwrite.Count < ticked ? "Import Only the Others" : null, files);

        static string Of(int count, int ticked) => ticked == 1 ? "This song is"
            : count == ticked ? $"All {ticked} ticked songs are"
            : $"{count} of the {ticked} ticked songs {(count == 1 ? "is" : "are")}";
    }
}
