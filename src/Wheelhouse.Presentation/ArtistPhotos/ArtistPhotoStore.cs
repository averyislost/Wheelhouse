using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.ArtistPhotos;

public sealed record PhotoCredit(string Author, string License, string Page);

/// <summary>The photos chosen for artists: one file each and an index with their credits. Deleting the folder brings the album
/// art back. Thread-safe.</summary>
public sealed class ArtistPhotoStore
{
    public const string IndexName = "index.json";

    /// <param name="Chosen">By the person. An early version looked photos up by itself and wrote entries without this: those aren't shown.</param>
    private sealed record Entry(string? File, string Author = "", string License = "", string Page = "", bool Chosen = false);

    private readonly object _lock = new();
    private readonly string _folder;
    private readonly Dictionary<string, Entry> _entries;

    public ArtistPhotoStore(string folder)
    {
        _folder = folder;
        _entries = Load();
    }

    private string Index => Path.Combine(_folder, IndexName);

    private Dictionary<string, Entry> Load()
    {
        try
        {
            var all = File.Exists(Index) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllBytes(Index)) ?? [] : [];
            return all.Where(e => e.Value is { Chosen: true }).ToDictionary(e => e.Key, e => e.Value);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return []; }
    }

    private string? FileOf(string artistKey) => _entries.TryGetValue(artistKey, out var e) && e.File is { } name && Path.GetFileName(name) == name
        && File.Exists(Path.Combine(_folder, name)) ? Path.Combine(_folder, name) : null;

    /// <summary>The photo to show; null = album art.</summary>
    public string? PathOf(string artistKey)
    {
        lock (_lock) return FileOf(artistKey);
    }

    public PhotoCredit? CreditOf(string artistKey)
    {
        lock (_lock) return FileOf(artistKey) is not null && _entries[artistKey] is var e ? new PhotoCredit(e.Author, e.License, e.Page) : null;
    }

    /// <summary>Keeps this photo for the artist, in place of an earlier one.</summary>
    public void Save(string artistKey, ArtistPhoto photo)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_folder);
            var before = FileOf(artistKey);
            // The name says nothing about the artist, any artist name makes a valid one, and another photo gets another name.
            var name = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(artistKey))) + "-" + Convert.ToHexString(SHA1.HashData(photo.Bytes))[..8]
                + (photo.Bytes[0] == 0x89 ? ".png" : ".jpg");
            var path = Path.Combine(_folder, name);
            Write(path, photo.Bytes);
            _entries[artistKey] = new Entry(name, photo.Author, photo.License, photo.Page, Chosen: true);
            SaveIndex();
            if (before is not null && before != path) Delete(before);
        }
    }

    /// <summary>The photo for another name too, unless that one has its own.</summary>
    public void Copy(string fromKey, string toKey)
    {
        lock (_lock)
            if (FileOf(fromKey) is { } file && CreditOf(fromKey) is { } c && FileOf(toKey) is null)
                Save(toKey, new ArtistPhoto(File.ReadAllBytes(file), c.Author, c.License, c.Page));
    }

    /// <summary>Back to album art.</summary>
    public void Remove(string artistKey)
    {
        lock (_lock)
        {
            var before = FileOf(artistKey);
            if (!_entries.Remove(artistKey)) return;
            SaveIndex();
            if (before is not null) Delete(before);
        }
    }

    /// <summary>A file left behind does no harm.</summary>
    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void SaveIndex()
    {
        Directory.CreateDirectory(_folder);
        Write(Index, JsonSerializer.SerializeToUtf8Bytes(_entries));
    }

    private static void Write(string path, byte[] bytes)
    {
        AtomicFile.WriteTemp(path + ".tmp", s => s.Write(bytes));
        AtomicFile.Swap(path + ".tmp", path);
    }
}
