using Wheelhouse.Cd;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Where songs copied from an iPod go: its own settings, with the same choices and defaults as the CD import's.</summary>
public static class IpodImportSettings
{
    /// <summary>The chosen folder, else the first watched music folder, else null (the page then asks for one).</summary>
    public static string? Folder(AppSettings s, IReadOnlyList<string> watchFolders) =>
        !string.IsNullOrWhiteSpace(s.IpodImportFolder) ? s.IpodImportFolder : watchFolders.FirstOrDefault();

    public static RipFolderLayout Layout(AppSettings s) => s.IpodImportLayout is { } l && Enum.IsDefined(l) ? l : RipFolderLayout.ArtistAlbum;
}
