using System.Globalization;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What the Backups tab says, and the lines of its Restore window. Pure.</summary>
public static class IpodBackupText
{
    public const string About = "Wheelhouse makes a backup before every sync. It holds the iPod's song list, playlists and covers, not the audio files.";
    public const string Rule = "Keeps the 10 newest, the newest of each month and those marked Keep.";
    public const string NotThisIpod = "This backup isn't known to be from this iPod.";
    public const string Unknown = "From an unknown iPod", Other = "From another iPod";
    public const string ChooseOne = "Choose a backup in the list first.";
    public const string CleanUpTitle = "Delete Old iPod Backups";

    public static string When(DateTime made) => made.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);

    public static string Reason(IpodBackupReason reason) => reason switch
    {
        IpodBackupReason.Sync => "Before a sync",
        IpodBackupReason.Removal => "Before removing",
        IpodBackupReason.Restore => "Before a restore",
        IpodBackupReason.Manual => "Made by hand",
        _ => "",
    };

    /// <summary>"34 backups · 7.7 GB"</summary>
    public static string Total(IReadOnlyList<IpodBackupInfo> all) =>
        all.Count == 0 ? "No backups yet" : TimeFormat.Count(all.Count, "backup", "backups") + " · " + TimeFormat.Size(all.Sum(b => b.Bytes));

    public static string CleanUpQuestion(IReadOnlyList<IpodBackupInfo> old) =>
        $"{TimeFormat.Count(old.Count, "old backup", "old backups")} of this iPod can go, which frees {TimeFormat.Size(old.Sum(b => b.Bytes))}.\n\n"
        + "Wheelhouse keeps the 10 newest, the newest of each month and those you marked Keep. Your music and your iPod aren't touched. Deleted backups can't be brought back.\n\n"
        + "From then on, Wheelhouse does this by itself after each sync. You can turn that off on the Backups tab.";

    public static string DeleteQuestion(IReadOnlyList<IpodBackupInfo> chosen)
    {
        var what = chosen.Count == 1 ? $"the backup of {When(chosen[0].Made)}" : $"these {chosen.Count:N0} backups";
        var kept = chosen.Count(b => b.Label.Kept);
        return $"Delete {what} ({TimeFormat.Size(chosen.Sum(b => b.Bytes))})?"
            + (kept == 0 ? "" : chosen.Count == 1 ? " You marked it Keep." : $" You marked {kept:N0} of them Keep.")
            + "\n\nYour music and your iPod aren't touched. Deleted backups can't be brought back.";
    }

    public static string Deleted(IpodBackupsDeleted done) => $"Deleted {TimeFormat.Count(done.Count, "backup", "backups")} ({TimeFormat.Size(done.Bytes)}).";

    public static string Restored(IpodRestorePlan plan) =>
        $"Restored the song list: {Afterwards(plan)}.";

    /// <summary>"3,838 songs, 1 podcast episode and 7 playlists"</summary>
    private static string Afterwards(IpodRestorePlan plan) =>
        IpodPreview.Join([.. IpodPreview.Counts(plan.Songs), TimeFormat.Count(plan.Playlists.Count, "playlist", "playlists")]);

    /// <summary>What a backup holds, for the list: "3,838 songs and 1 podcast episode"; "" = its song list can't be read.</summary>
    public static string Holds(IpodBackupLabel label)
    {
        if (label.Songs is not { } all) return "";
        var (episodes, books) = (label.PodcastEpisodes ?? 0, label.AudiobookFiles ?? 0);
        var parts = new (MediaKind Kind, int N)[] { (MediaKind.Music, all - episodes - books), (MediaKind.Audiobook, books), (MediaKind.Podcast, episodes) }
            .Where(p => p.N > 0).Select(p => IpodPreview.Count(p.Kind, p.N)).ToList();
        return parts.Count == 0 ? IpodPreview.Count(MediaKind.Music, 0) : IpodPreview.Join(parts);
    }

    // ---------- The Restore window ----------

    public static string RestoreQuestion(IpodBackupInfo backup, IpodRestorePlan plan) =>
        $"Go back to the song list of {When(backup.Made)}? It will have {Afterwards(plan)}.";

    public static IReadOnlyList<string> RestoreWarnings(IpodRestorePlan plan, IReadOnlySet<ulong> filesDeleted)
    {
        var all = new List<string>();
        if (plan.PlaysLost > 0)
            all.Add($"{TimeFormat.Count(plan.PlaysLost, "play", "plays")} made on the iPod since its last sync will be lost, with any ratings given there. To keep them, cancel and sync first.");
        var stay = plan.Leaves.Where(t => !filesDeleted.Contains(t.DbTrackId)).ToList();
        if (stay.Count > 0)
            all.Add($"The {(stay.Count == 1 ? "file" : "files")} of {IpodPreview.Items(stay)} leaving the list will stay on the iPod and take up space, because Wheelhouse "
                + "didn't put them there or your library doesn't have them.");
        return all;
    }

    public static IReadOnlyList<string> RestoreNotes(bool entireLibrary) =>
    [
        "Wheelhouse first backs up the iPod as it is now, so you can undo this.",
        entireLibrary ? "The iPod syncs your entire library, so the next sync adds what is missing again." : "The next sync adds what you selected for this iPod again.",
    ];

    public static IReadOnlyList<IpodOverviewNode> RestoreLines(IpodRestorePlan plan, IReadOnlySet<ulong> filesDeleted)
    {
        var lines = new List<IpodOverviewNode>();
        void Songs(string id, IpodPreviewKind kind, string title, string? detail, IReadOnlyList<IpodTrack> songs)
        {
            if (songs.Count == 0) return;
            lines.Add(new IpodOverviewNode(id, kind, $"{title}: {IpodPreview.Items(songs)}", detail, TimeFormat.Size(songs.Sum(s => (long)s.Size)),
                Prefixed(id, IpodContentsTree.Make(songs.Select(s => new IpodOnlySong(s, null, null, 0)).ToList(), _ => true))));
        }
        Songs("back", IpodPreviewKind.Add, "Comes back", null, plan.ComesBack);
        Songs("leave", IpodPreviewKind.Remove, "Leaves the iPod's list",
            filesDeleted.Count == 0 ? "The files stay on the iPod" : filesDeleted.Count == plan.Leaves.Count ? "The files are deleted from the iPod; your library has them"
                : $"{filesDeleted.Count:N0} of the files are deleted; your library has them", plan.Leaves);
        Songs("out", IpodPreviewKind.Skipped, "Can't come back", "No longer on the iPod, and backups hold no audio files", plan.LeftOut);
        if (plan.Playlists.Count > 0)
            lines.Add(new IpodOverviewNode("playlists", IpodPreviewKind.Playlists, $"Playlists afterwards ({plan.Playlists.Count:N0})", null, "", plan.Playlists
                .Select(p => new IpodOverviewNode("playlist:" + p.PlaylistId.ToString("X", CultureInfo.InvariantCulture), IpodPreviewKind.Playlists,
                    string.IsNullOrWhiteSpace(p.Name) ? "Untitled playlist" : p.Name, null, "", [])).ToList()));
        return lines;
    }

    /// <summary>The same artist can be under two headings: each line needs an id of its own.</summary>
    private static IReadOnlyList<IpodOverviewNode> Prefixed(string id, IReadOnlyList<IpodOverviewNode> nodes) =>
        nodes.Select(n => new IpodOverviewNode($"{id}/{n.Id}", n.Kind, n.Title, n.Detail, n.SizeText, Prefixed(id, n.Children))).ToList();
}
