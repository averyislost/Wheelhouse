// iPod model list ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod)
// src/device_registry/models.py + data/catalog.py at a03fa8d44f1d90c7281723aa54321c08608937fe.
using Wheelhouse.IPod.ArtworkDb;

namespace Wheelhouse.IPod.Models;

public enum IpodFamily { Ipod, Mini, Nano, Classic }

/// <summary>
/// One per row of iOpenPod's capability table (its family + generation pairs). Names follow Apple's generation
/// numbering; the full-size 4th generation comes in three kinds, as in iOpenPod: mono, photo and colour.
/// </summary>
public enum IpodGeneration
{
    Ipod1, Ipod2, Ipod3, Ipod4, Ipod4Photo, Ipod4Color, Video5, Video55,
    Classic6, Classic65, Classic7,
    Mini1, Mini2,
    Nano1, Nano2, Nano3, Nano4, Nano5, Nano6, Nano7,
}

public enum IpodChecksum { None, Hash58, Hash72, HashAB }

/// <param name="CapacityGb">As iOpenPod lists it (whole gigabytes).</param>
/// <param name="Color">iOpenPod's finish text, or null.</param>
public sealed record IpodModel(string ModelNumber, IpodGeneration Generation, int CapacityGb, string? Color)
{
    public IpodFamily Family => IpodModelCatalog.FamilyOf(Generation);
    /// <summary>"iPod classic 160 GB (7th generation), Black".</summary>
    public string DisplayName =>
        $"{IpodModelCatalog.FamilyName(Generation)} {CapacityGb} GB ({IpodModelCatalog.GenerationName(Generation)})"
        + (Color is { Length: > 0 } c ? $", {c}" : "");
    /// <summary>"iPod nano (4th generation)": for messages that don't need size or colour.</summary>
    public string ShortName => IpodModelCatalog.ShortName(Generation);
}

/// <param name="Checksum">Database signature this model needs.</param>
/// <param name="DatabaseVersion">Database version iOpenPod writes for it (0x13 / 0x30).</param>
/// <param name="MusicFolders">Default number of F00… folders when the iPod has none yet.</param>
/// <param name="CoverFormats">Album-art formats, in iOpenPod's order. Empty = no artwork.</param>
/// <param name="UsesCompressedDatabase">iTunesCDB + SQLite databases (nano 5th–7th gen).</param>
/// <param name="DatabaseLimitBytes">Largest database iOpenPod will write (32 or 64 MiB). Per generation, except that
/// <see cref="IpodModelCatalog.Capabilities(IpodModel)"/> applies iOpenPod's 64 MiB high-memory rule for some 5th/5.5th
/// generation models.</param>
/// <param name="Supported">Wheelhouse can write this model's song list (all but the 1st and 2nd generation iPod). Set by
/// <see cref="IpodModelCatalog"/>; the generated rows leave it false.</param>
public sealed record IpodCapabilities(IpodChecksum Checksum, int DatabaseVersion, int MusicFolders,
    IReadOnlyList<IthmbFormat> CoverFormats, bool UsesCompressedDatabase, long DatabaseLimitBytes, bool Supported = false,
    bool SharedCovers = false, uint ArtworkRoot = 6, bool ExtraCoverRecord = true, bool Podcasts = true)
{
    /// <summary>Equal when every value is, cover formats compared one by one (not as list objects).</summary>
    public bool Equals(IpodCapabilities? other) =>
        other is not null && Checksum == other.Checksum && DatabaseVersion == other.DatabaseVersion
        && MusicFolders == other.MusicFolders && CoverFormats.SequenceEqual(other.CoverFormats)
        && UsesCompressedDatabase == other.UsesCompressedDatabase && DatabaseLimitBytes == other.DatabaseLimitBytes
        && Supported == other.Supported && SharedCovers == other.SharedCovers && ArtworkRoot == other.ArtworkRoot
        && ExtraCoverRecord == other.ExtraCoverRecord && Podcasts == other.Podcasts;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Checksum);
        hash.Add(DatabaseVersion);
        hash.Add(MusicFolders);
        foreach (var f in CoverFormats) hash.Add(f);
        hash.Add(UsesCompressedDatabase);
        hash.Add(DatabaseLimitBytes);
        hash.Add(Supported);
        hash.Add((SharedCovers, ArtworkRoot, ExtraCoverRecord, Podcasts));
        return hash.ToHashCode();
    }
}
