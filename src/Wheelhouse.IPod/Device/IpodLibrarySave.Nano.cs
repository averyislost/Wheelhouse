// Follows iOpenPod (src/iPodDB/library/_write_preparation.py _finalize_itunes/_prepare_sqlite, src/iOpenPod/app/services/
// device_coordinator.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using Wheelhouse.IPod.Nano;
using static Wheelhouse.IPod.ITunesDb.ITunesDbDocument;   // NothingChanged

namespace Wheelhouse.IPod.Device;

/// <summary>The iPod nano 5th to 7th generation: a packed song list, five small databases made from it, and their signatures.</summary>
public sealed partial class IpodLibrarySave
{
    /// <summary>The nano's current databases (missing ones left out) and the signature of the one with the song places.</summary>
    private Dictionary<string, byte[]> _nanoFiles = [];

    private void ReadNanoFiles()
    {
        foreach (var name in NanoDatabases.Files.Append(NanoDatabases.BookFile))
            if (Path.Combine(_root, NanoDatabases.Folder.Replace('/', Path.DirectorySeparatorChar), name) is var path && File.Exists(path))
                _nanoFiles[name] = File.ReadAllBytes(path);
    }

    /// <summary>Whether the iPod's current song list fits its model and is signed for this GUID; refuses the save if not.</summary>
    private void CheckSongList(IpodCapabilities? capabilities, byte[]? firewireGuid)
    {
        if (Document.ForNano != (capabilities?.UsesCompressedDatabase ?? false))
            throw new NotSupportedException($"This iPod's song list isn't the kind its model uses, so Wheelhouse can't safely change it. {NothingChanged}");
        var scheme = _database.Length >= HashingSchemeOffset + 2 ? BitConverter.ToUInt16(_database, HashingSchemeOffset) : 0;
        if (capabilities?.Checksum == IpodChecksum.None || scheme is not (Hash58Scheme or HashAbScheme)) return;
        // A signed database must be re-signed with the same GUID, or the iPod would show no songs.
        if (firewireGuid is null)
            throw new InvalidOperationException($"This iPod's database is signed, but its FireWire GUID wasn't found. {NothingChanged}");
        if (!(scheme == HashAbScheme ? HashAb.Verify(_database, firewireGuid) : Hash58.Verify(_database, firewireGuid)))
            throw new InvalidOperationException($"The FireWire GUID doesn't match this iPod's database signature. {NothingChanged}");
    }

    /// <summary>What a nano (5th generation) signs with, besides its GUID: from its HashInfo file, else from one of its own signatures.</summary>
    private Hash72Material FindHash72(byte[] guid)
    {
        var info = Path.Combine(_root, "iPod_Control", "Device", "HashInfo");
        return (File.Exists(info) ? Hash72.FromHashInfo(File.ReadAllBytes(info), guid) : null)
            ?? Hash72.FromDatabase(_database)
            ?? (_nanoFiles.TryGetValue(NanoDatabases.LocationsFile, out var places) && _nanoFiles.TryGetValue(NanoDatabases.BookFile, out var book)
                ? LocationsBook.Recover(places, book) : null)
            ?? throw new NotSupportedException($"This iPod nano needs to have been synced once with Apple's own software before Wheelhouse can write to it. {NothingChanged}");
    }

    /// <summary>
    /// The files to publish: the five databases, their checksum book, an empty iTunesDB and, last, the packed and signed song list.
    /// Everything is checked again before it goes out.
    /// </summary>
    private List<(string Path, byte[] Data)> NanoOutput(ITunesDbDocument document, ArtworkDbDocument? artwork, IpodCapabilities capabilities, byte[] guid,
        NanoChanges changes, TimeZoneInfo? zone)
    {
        var material = capabilities.Checksum == IpodChecksum.Hash72 ? FindHash72(guid) : null;
        var databases = NanoDatabases.Build(document.NanoView((owner, direct) => artwork?.ResolveImageId(owner, direct) ?? 0, zone),
            _nanoFiles.Where(f => f.Key != NanoDatabases.BookFile).ToDictionary(f => f.Key, f => f.Value), changes);
        var places = databases[NanoDatabases.LocationsFile];
        var book = LocationsBook.Build(places, guid, material);

        var logical = document.Write();
        var packed = CompressedDatabase.Pack(logical);
        var database = material is null ? HashAb.Sign(packed, guid) : Hash58.Sign(Hash72.Sign(packed, material), guid);
        var signed = material is null ? HashAb.Verify(database, guid) : Hash58.Verify(database, guid) && Hash72.FromDatabase(database) is not null;
        if (!signed || !LocationsBook.Verify(places, book, guid, material) || !SameSongList(CompressedDatabase.Unpack(database), logical))
            throw new InvalidDataException($"The new song list didn't pass its own check. {NothingChanged}");

        var files = databases.Select(f => ($"{NanoDatabases.Folder}/{f.Key}", f.Value)).ToList();
        files.Add(($"{NanoDatabases.Folder}/{NanoDatabases.BookFile}", book));
        files.Add((IpodSongList.Plain, []));
        files.Add((IpodSongList.Packed, database));
        return files;
    }

    /// <summary>Everything after the root header, which holds the signatures.</summary>
    private static bool SameSongList(byte[] a, byte[] b) =>
        BitConverter.ToInt32(a, 4) is var header && a.AsSpan(header).SequenceEqual(b.AsSpan(header));
}
