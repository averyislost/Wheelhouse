using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Every piece of text the iPod page shows, in one place so it can be checked and kept plain.</summary>
public static class IpodPageText
{
    public const string Unplugged = "The iPod was unplugged during the sync. Nothing was changed. Plug it back in and press Sync.";
    public const string RemovalDeclined = "Sync cancelled. Nothing was changed.";
    public const string LoadedFromBackup = "Wheelhouse's notes about this iPod were damaged, so it is using an older backup copy. The next sync counts plays from the iPod carefully so none are added twice.";
    public const string NeedsRecovery = "An earlier sync of this iPod was interrupted. Pressing Sync first finishes repairing it (after making a backup).";
    public const string StartFreshTitle = "Start fresh";
    public const string StartFreshQuestion = "Wheelhouse will forget what it knew about this iPod and match its songs with your library again. Nothing on the iPod changes until you press Sync.";
    public const string Ejected = "Your iPod was ejected. It's safe to unplug it.";
    public const string Ejecting = "Ejecting the iPod…";
    public const string Disconnected ="Your iPod was disconnected.";
    public const string Stopping = "Stopping at a safe point…";
    public const string UpToDate = "Everything is up to date.";
    /// <summary>The header tag while Wheelhouse's notes about the iPod can't be opened (it may or may not have synced before).</summary>
    public const string RecordBusyTag = "Sync history not available right now";
    /// <summary>Shown instead of the preview while those notes can't be opened.</summary>
    public const string PreviewWaitingForRecord = "The preview will appear once Wheelhouse can read its notes about this iPod. Unplug the iPod and plug it back in to try again.";

    /// <summary>Wheelhouse's notes about the iPod couldn't be read for an unexpected reason.</summary>
    public static string RecordUnreadable(string reason) =>
        $"Wheelhouse couldn't read its notes about this iPod ({reason.Trim().TrimEnd('.')}). Unplug the iPod and plug it back in to try again.";

    /// <summary>"149 GB · FAT32" ("149 GB" when the format is blank).</summary>
    public static string DetailLine(long capacity, string format) =>
        string.IsNullOrWhiteSpace(format) ? TimeFormat.Size(capacity) : TimeFormat.Size(capacity) + " · " + format.Trim();

    /// <summary>"Synced Wednesday, December 9, 2026 at 4:12 PM", or "Not synced with Wheelhouse yet".</summary>
    public static string SyncedTag(DateTime? lastSyncedUtc, TimeZoneInfo zone, CultureInfo culture)
    {
        if (lastSyncedUtc is not { } utc) return "Not synced with Wheelhouse yet";
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
        return "Synced " + local.ToString("D", culture) + " at " + local.ToString("t", culture);
    }

    /// <summary>
    /// A synced result: "Added 12, updated 3, removed 0. Synced 4:12 PM."; otherwise (or when it stopped part way:
    /// "Stopped: 120 of 3,069 songs added. Sync again to add the rest.") the result's message.
    /// </summary>
    public static string ResultLine(IpodSyncResult result, DateTime localNow, CultureInfo culture) =>
        result.Synced && !result.Incomplete
            ? $"Added {result.Added.ToString("N0", culture)}, updated {result.Updated.ToString("N0", culture)}, removed {result.Removed.ToString("N0", culture)}. Synced {localNow.ToString("t", culture)}."
            : result.Message;

    /// <summary>Like <see cref="Unplugged"/> but without "Nothing was changed.", for when the runner had already changed the iPod.</summary>
    public const string UnpluggedAfterChange = "The iPod was unplugged during the sync. Plug it back in and press Sync; Wheelhouse will finish or undo what was interrupted.";

    /// <summary>A sync that didn't happen because the iPod is gone says so plainly (promising "Nothing was changed." only
    /// when the runner did); anything else keeps the runner's message.</summary>
    public static string FailureMessage(IpodSyncResult result, bool ipodStillThere) =>
        result.Synced || ipodStillThere ? result.Message
        : result.Message.Contains("Nothing was changed.") ? Unplugged : UnpluggedAfterChange;

    public static string NotEnoughSpace(long needsMore) =>
        $"Not enough space: this sync needs {TimeFormat.Size(needsMore)} more. Unselect some playlists or artists.";

    public static string BigRemovalQuestion(int count) =>
        $"This sync will remove {count.ToString("N0", CultureInfo.CurrentCulture)} songs from your iPod. Remove them?";

    public static string ReadFailed(string reason) =>
        $"Wheelhouse couldn't read this iPod ({reason.Trim().TrimEnd('.')}). Unplug it, plug it back in, and try again.";

    public static string EjectFailed(string reason) => "Wheelhouse couldn't eject the iPod. " + reason;

    /// <summary>Why Sync is off (shown next to the button).</summary>
    public const string PreviewWorking = "Working out the preview…";
    public const string Reading = "Reading the iPod…";
    public const string NeedsStartFreshFirst = "Press Start fresh before syncing.";
    public const string NoIdentity = "Wheelhouse can't tell which iPod this is, so it won't write to it.";
    /// <summary>The preview changed while the big-removal question was open.</summary>
    public const string PreviewChangedWhileAsking = "The preview changed while you were deciding. Check it and press Sync again. Nothing was changed.";
    /// <summary>Added to the result line when "Eject when done" couldn't run because the iPod was being read again.</summary>
    public const string EjectSkipped = "Wheelhouse didn't eject the iPod because it was still reading it. Press Eject when you're ready.";
    /// <summary>Shown before the first progress report arrives.</summary>
    public const string Starting = "Starting the sync…";

    /// <summary>The runner (or something under it) threw instead of returning a result.</summary>
    public static string SyncStopped(string reason) => "The sync stopped: " + reason;

    /// <summary>The Review dialog's opening line.</summary>
    public static string ReviewSummary(int count) => count == 1
        ? "1 song on your iPod isn't in your library. Keep it, remove it, or pair it with a library song."
        : $"{count.ToString("N0", CultureInfo.CurrentCulture)} songs on your iPod aren't in your library. Keep them, remove them, or pair each with a library song.";

    /// <summary>A Review row's reason: "Not in your library" or "2 possible matches in your library".</summary>
    public static string ReviewReason(int candidates) => candidates == 0
        ? "Not in your library"
        : TimeFormat.Count(candidates, "possible match", "possible matches") + " in your library";

    /// <summary>"1,204 songs · 5.1 GB · fits" or "… · doesn't fit".</summary>
    public static string PickerTotal(int songs, long bytes, bool fits) =>
        RowCount(songs, bytes) + (fits ? " · fits" : " · doesn't fit");

    // ---------- The format setting ----------

    /// <summary>The question Sync asks when the chosen format leaves less than a tenth of the iPod free.</summary>
    public const string WontFitTitle = "Sync anyway?";

    /// <summary>The page's "Leaves too little room…" line, then the question.</summary>
    public static string WontFitQuestion(string wontFit) =>
        wontFit + " Your iPod would have less than a tenth of its space free. Sync anyway?";

    /// <summary>The person said no to a question Sync asked.</summary>
    public const string SyncDeclined = "Sync cancelled. Nothing was changed.";

    /// <summary>Shown under the format setting when ffmpeg wasn't found.</summary>
    public const string ConverterMissing = "The converter (ffmpeg) isn't included in this copy of Wheelhouse, so songs that need converting are skipped.";

    /// <summary>A playlist or album with its own format that has left the library.</summary>
    public static string MissingOverride(string name) => name + " (not in library)";

    /// <summary>The small tag on a row with its own format: "ALAC", "AAC 256", "MP3 192".</summary>
    public static string FormatTag(IpodFormatChoice choice) =>
        choice == IpodFormatChoice.Alac ? "ALAC" : $"{(IpodFormatChoices.IsAac(choice) ? "AAC" : "MP3")} {IpodFormatChoices.Kbps(choice)}";

    /// <summary>The Format menu's last line: "Use the default format (AAC 256 kbps)".</summary>
    public static string UseDefaultFormat(IpodFormatChoice main) => $"Use the default format ({IpodFormatChoices.Label(main)})";

    /// <summary>The title of the window that lists every playlist and album with its format.</summary>
    public const string FormatsWindowTitle = "Formats for albums and playlists";

    /// <summary>
    /// The line under the format setting: "2 albums and 1 playlist use their own format", "1 album uses its own
    /// format", or "Albums and playlists can have their own format" when none do.
    /// </summary>
    public static string FormatExceptions(int albums, int playlists)
    {
        if (albums <= 0 && playlists <= 0) return "Albums and playlists can have their own format";
        var parts = new List<string>(2);
        if (albums > 0) parts.Add(TimeFormat.Count(albums, "album", "albums"));
        if (playlists > 0) parts.Add(TimeFormat.Count(playlists, "playlist", "playlists"));
        var one = Math.Max(albums, 0) + Math.Max(playlists, 0) == 1;
        return string.Join(" and ", parts) + (one ? " uses its own format" : " use their own format");
    }

    /// <summary>The link after <see cref="FormatExceptions"/>: "Show…" when some have their own format, else "Choose…".</summary>
    public static string FormatExceptionsLink(bool any) => any ? "Show…" : "Choose…";

    /// <summary>The right-click menu's Format line (with its access key) for one row.</summary>
    public const string FormatMenu = "_Format";

    /// <summary>The Format line when it acts on every ticked row of a list: "_Format (5 albums)", "_Format (1 playlist)".</summary>
    public static string FormatMenuFor(int count, bool playlists)
    {
        var kind = playlists ? (count == 1 ? "playlist" : "playlists") : (count == 1 ? "album" : "albums");
        return $"{FormatMenu} ({count.ToString("N0", CultureInfo.CurrentCulture)} {kind})";
    }

    /// <summary>"Artist – Album" for an album override ("(no album)" when blank).</summary>
    public static string AlbumName(string artist, string album) =>
        (string.IsNullOrWhiteSpace(artist) ? "Unknown artist" : artist.Trim()) + " – " + (string.IsNullOrWhiteSpace(album) ? "(no album)" : album.Trim());

    /// <summary>"12 songs · 48 MB" / "1 song · 4 MB".</summary>
    public static string RowCount(int songs, long bytes) =>
        TimeFormat.Count(songs, "song", "songs") + " · " + TimeFormat.Size(bytes);
}
