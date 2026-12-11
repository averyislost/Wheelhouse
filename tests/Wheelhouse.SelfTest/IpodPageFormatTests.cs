using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's format setting: drop-down sizes, saving, overrides, the won't-fit question (fake iPod).</summary>
public static class IpodPageFormatTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: format setting (fake iPod):");
        await ChooseAndOverride(t, dir);
        await OverrideRace(t, dir);
        await LinkedSizes(t, dir);
        await MissingPlaylist(t, dir);
        await WontFit(t, dir);
        await NoConverter(t, dir);
        await SyncKeepsSettings(t, dir);
    }

    /// <summary>Makes new song 200 a lossless (FLAC) song, optionally with a given file size.</summary>
    private static Track MakeLossless(IpodSyncRunnerTests.Rig r, long? size = null)
    {
        var song = r.Songs[200];
        var scanned = new Track { Path = song.Path };
        scanned.CopyFileDataFrom(song);
        scanned.Format = AudioFormat.Flac;
        scanned.BitsPerSample = 16;
        scanned.SampleRate = 44100;
        if (size is { } s) scanned.FileSize = s;
        r.Library.AddOrUpdateFromScan([scanned]);
        return r.Library.Snapshot().Single(x => x.Id == song.Id);
    }

    private static IpodPreviewLineViewModel? AddLine(IpodPageViewModel page, long id)
    {
        var key = page.Plan?.Add.FirstOrDefault(a => a.Song.Id == id).Item?.Key;
        return page.Sections.FirstOrDefault(s => s.Kind == IpodPreviewKind.Add)?.Lines.FirstOrDefault(l => l.Key == key);
    }

    private static IpodFormatOption Option(IpodPageViewModel page, IpodFormatChoice choice) => page.FormatOptions.Single(o => o.Choice == choice);

    private static async Task ChooseAndOverride(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var flac = MakeLossless(r);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        t.True("format: after load every format has a size and one is recommended",
            page.FormatOptions.Count == IpodFormatChoices.Offered.Count && page.FormatOptions.All(o => o.Sized)
            && page.FormatOptions.Count(o => o.Recommended) == 1, string.Join(" | ", page.FormatOptions.Select(o => o.DisplayText)));
        t.True("format: ALAC is chosen to start with and nothing warns", page.SelectedFormat?.Choice == IpodFormatChoice.Alac
            && page.WontFitText is null && page.ConverterMissingText is null);
        t.True("format: a line reads like 'ALAC – lossless · about 4 MB · fits'",
            Option(page, IpodFormatChoice.Alac).Text.StartsWith("ALAC – lossless · about ") && Option(page, IpodFormatChoice.Alac).Text.EndsWith(" · fits"),
            Option(page, IpodFormatChoice.Alac).Text);

        t.True("format: Shrink is off while everything is ALAC", !page.CanShrink && page.FormatChoice == IpodFormatChoice.Alac);
        page.FormatChoice = null;   // what the drop-down sends while its lines are replaced
        t.True("format: a null choice from the drop-down is ignored", page.ConvertTo == IpodFormatChoice.Alac);
        page.FormatChoice = IpodFormatChoice.Aac256;
        await page.WhenIdleAsync();
        t.True("format: choosing AAC 256 (by value) turns Shrink on and keeps the choice after the sizes arrive", page.CanShrink
            && page.FormatChoice == IpodFormatChoice.Aac256 && page.SelectedFormat?.Choice == IpodFormatChoice.Aac256 && page.FormatOptions.All(o => o.Sized));
        t.True("format: choosing AAC 256 is saved in the record", r.Records.Load(IpodSyncRunnerTests.Identity)?.ConvertTo == "aac256",
            r.Records.Load(IpodSyncRunnerTests.Identity)?.ConvertTo);
        t.True("format: the plan uses AAC 256 for the lossless song", spy.LastInput.FormatSettings?.ConvertTo == "aac256"
            && page.Plan!.Formats[flac.Id].Label == "AAC 256" && AddLine(page, flac.Id)?.Detail == "→ AAC 256", AddLine(page, flac.Id)?.Detail);

        page.IsAddOverrideOpen = true;
        await page.WhenIdleAsync();
        var album = page.OverrideCandidates.FirstOrDefault(c => c.AlbumKey == flac.AlbumKey);
        t.True("format: Add… lists playlists then albums, including the song's album", album is not null
            && page.OverrideCandidates.SkipWhile(c => c.PlaylistId is not null).All(c => c.AlbumKey is not null));
        page.OverrideSearch = "no album is called this";
        await page.WhenIdleAsync();
        t.True("format: the Add… search filters the list", page.OverrideCandidates.Count == 0);
        page.OverrideSearch = "";
        await page.WhenIdleAsync();

        page.AddOverrideCommand.Execute(album);
        await page.WhenIdleAsync();
        var row = page.FormatOverrides.SingleOrDefault();
        t.True("format: adding an album override shows a row with the main format and closes the popup", row is { Missing: false }
            && row.Choice == IpodFormatChoice.Aac256 && !page.IsAddOverrideOpen && page.HasFormatOverrides);
        row!.SelectedChoice = IpodFormatChoiceOption.For(IpodFormatChoice.Alac);
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity)!;
        t.True("format: the override is saved", saved.Overrides.Count == 1 && saved.Overrides[0].AlbumKey == flac.AlbumKey
            && saved.Overrides[0].ConvertTo == "alac" && saved.ConvertTo == "aac256");
        t.True("format: the album is planned in its own format", page.Plan!.Formats[flac.Id].Action == IpodAction.ToAlac);

        page.IsAddOverrideOpen = true;
        await page.WhenIdleAsync();
        t.True("format: an album that has its own format isn't offered again", page.OverrideCandidates.All(c => c.AlbumKey != flac.AlbumKey));
        page.IsAddOverrideOpen = false;

        row.RemoveCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("format: Remove takes the override away and the main format comes back", page.FormatOverrides.Count == 0
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0 && page.Plan!.Formats[flac.Id].Label == "AAC 256");
    }

    /// <summary>A change made on a row that is about to be rebuilt keeps every override (the list, not the rows, is the truth).</summary>
    private static async Task OverrideRace(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        var one = new IpodFormatOverrideCandidate(null, "made-up artist\u001fone", "Made-up Artist – One");
        var two = new IpodFormatOverrideCandidate(null, "made-up artist\u001ftwo", "Made-up Artist – Two");
        page.AddOverride(one);
        await page.WhenIdleAsync();
        var oldRow = page.FormatOverrides.Single();

        ui.QueuePosts = true;   // the rows for the new list are made but not shown yet
        page.AddOverride(two);
        await Task.Delay(50);
        t.True("format race: while the rows rebuild, only the old row shows", page.FormatOverrides.Count == 1);
        oldRow.SelectedChoice = IpodFormatChoiceOption.For(IpodFormatChoice.Aac192);
        ui.RunQueuedPosts();
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides;
        t.True("format race: a change on the old row keeps the override added meanwhile", saved.Count == 2
            && saved[0].AlbumKey == one.AlbumKey && saved[0].ConvertTo == "aac192" && saved[1].AlbumKey == two.AlbumKey,
            string.Join(", ", saved.Select(o => o.AlbumKey + "=" + o.ConvertTo)));
        t.True("format race: the rows end up matching the list", page.FormatOverrides.Count == 2
            && page.FormatOverrides[0].Choice == IpodFormatChoice.Aac192 && page.FormatOverrides[1].AlbumKey == two.AlbumKey);

        ui.QueuePosts = true;
        var stale = page.FormatOverrides[1];
        page.FormatOverrides[0].RemoveCommand.Execute(null);
        stale.RemoveCommand.Execute(null);
        ui.RunQueuedPosts();
        await page.WhenIdleAsync();
        t.True("format race: removing from rows that are being rebuilt removes exactly those overrides",
            r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0 && page.FormatOverrides.Count == 0 && !page.HasFormatOverrides);
    }

    /// <summary>Songs already on the iPod count at their iPod size unless the choice would send them again.</summary>
    private static async Task LinkedSizes(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using (var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy()))
        {
            await TestPage.LoadAsync(page);
            await page.SyncAsync();
            await page.WhenIdleAsync();
            var synced = r.Records.Load(IpodSyncRunnerTests.Identity)!;
            t.True("format sizes: after a sync the added MP3s say how they were sent (matched songs don't)",
                synced.Songs.Count(l => l.SentAs == "copy") == 3 && synced.Songs.Count(l => l.SentAs is null) == 6,
                string.Join(", ", synced.Songs.Select(l => l.SentAs ?? "null")));

            page.SelectedFormat = Option(page, IpodFormatChoice.Aac128);
            page.ShrinkLossy = true;
            await page.WhenIdleAsync();
            var alac = Option(page, IpodFormatChoice.Alac).Bytes;
            t.True("format sizes: shrinking MP3s sent as they were changes the AAC 128 size",
                Option(page, IpodFormatChoice.Aac128).Bytes != alac && page.Plan!.Reconvert.Count > 0);
            foreach (var line in page.Sections.Single(s => s.Kind == IpodPreviewKind.Reconvert).Lines) line.IsTicked = false;
            await page.WhenIdleAsync();
            t.Equal("format sizes: unticked re-converts keep their iPod size", alac, Option(page, IpodFormatChoice.Aac128).Bytes);
        }

        // Links from before formats were remembered (no SentAs) are never re-sent for a format change.
        var record = r.Records.Load(IpodSyncRunnerTests.Identity)!;
        foreach (var link in record.Songs) link.SentAs = null;
        r.Records.Save(IpodSyncRunnerTests.Identity, record);
        using var again = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(again);
        t.True("format sizes: older links keep their iPod size under every choice",
            again.FormatOptions.All(o => o.Bytes == Option(again, IpodFormatChoice.Alac).Bytes) && again.Plan!.Reconvert.Count == 0,
            string.Join(" | ", again.FormatOptions.Select(o => o.DisplayText)));
    }

    private static async Task MissingPlaylist(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var playlist = r.Library.CreatePlaylist("Road trip");
        r.Library.AddToPlaylist(playlist.Id, [r.Songs[200].Id]);
        var spy = new PlanSpy();
        using (var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy))
        {
            await TestPage.LoadAsync(page);
            page.AddOverride(new IpodFormatOverrideCandidate(playlist.Id, null, playlist.Name));
            await page.WhenIdleAsync();
            t.True("format: a playlist override shows its name", page.FormatOverrides.SingleOrDefault()?.DisplayName == "Road trip");
        }
        r.Library.DeletePlaylist(playlist.Id);
        using var again = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(again);
        var row = again.FormatOverrides.SingleOrDefault();
        t.True("format: an override for a deleted playlist shows '(not in library)'", row is { Missing: true }
            && row.DisplayName == "Road trip (not in library)", row?.DisplayName);
        t.True("format: a missing override doesn't stop the plan", again.Plan is not null && again.CanSync);
    }

    private static async Task WontFit(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var snap = IpodSnapshot.Read(r.Root);
        // A lossless song big enough that ALAC leaves less than a tenth of the "iPod" (the temp drive) free, but still fits.
        var margin = Math.Max(4 * IpodSyncPlan.SpaceReserve, snap.CapacityBytes / 50);
        var target = snap.FreeBytes - margin;
        if (target <= 0 || margin >= snap.CapacityBytes / 10)
        {
            t.True("format: won't fit (skipped: the temp drive is too full for this check)", true);
            return;
        }
        var flac = MakeLossless(r, (long)(target / 1.05));
        var ui = new FakeUi { ConfirmAnswer = false };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        t.True("format: ALAC is marked as not fitting and a smaller format is recommended", !Option(page, IpodFormatChoice.Alac).Fits
            && page.FormatOptions.Single(o => o.Recommended).Choice != IpodFormatChoice.Alac && page.CanSync,
            string.Join(" | ", page.FormatOptions.Select(o => o.DisplayText)));
        var better = page.FormatOptions.Single(o => o.Recommended);
        t.True("format: the warning says how far over the 10% it is and what would fit", page.WontFitText is { } w
            && w.StartsWith("Leaves too little room: about ") && w.EndsWith($" over the 10% your iPod should keep free. {better.Label} would fit."),
            page.WontFitText);
        t.True("format: the recommended line says so", better.DisplayText.EndsWith(" (Recommended)") && better.Text.EndsWith(" · fits"));

        await page.SyncAsync();
        t.True("format: Sync asks first when it won't fit, and No syncs nothing", ui.Confirms.Count == 1
            && ui.Confirms[0].Title == "Sync anyway?" && ui.Confirms[0].Message == page.WontFitText
                + " Your iPod would have less than a tenth of its space free. Sync anyway?"
            && page.ResultText == IpodPageText.SyncDeclined && r.Records.Load(IpodSyncRunnerTests.Identity)?.LastSyncedUtc is null);

        page.SelectedFormat = better;
        await page.WhenIdleAsync();
        t.True("format: choosing the recommended format clears the warning", page.WontFitText is null && page.Plan!.Formats[flac.Id].Action != IpodAction.ToAlac);
    }

    private static async Task NoConverter(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var flac = MakeLossless(r);
        var spy = new PlanSpy();
        using var page = new IpodPageViewModel(r.Root, r.Library, TestAccess.For(r, r.Runner, []), new FakeUi(), new IpodPageOptions
        {
            Plan = spy.Plan, Debounce = TimeSpan.Zero, SaveDelay = TimeSpan.Zero, CanConvert = false,
        }) { IsActive = true };
        await TestPage.LoadAsync(page);
        t.True("format: without ffmpeg the page says why converting songs are skipped", page.ConverterMissingText == IpodPageText.ConverterMissing);
        t.True("format: without ffmpeg the lossless song is skipped with the converter reason",
            page.Plan!.Skipped.Any(s => s.Song.Id == flac.Id && s.Reason == "the converter (ffmpeg) is missing"));
    }

    private static async Task SyncKeepsSettings(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        page.SelectedFormat = Option(page, IpodFormatChoice.Aac192);
        page.ShrinkLossy = true;
        await page.WhenIdleAsync();
        await page.SyncAsync();
        await page.WhenIdleAsync();
        var record = r.Records.Load(IpodSyncRunnerTests.Identity);
        t.True("format: after a sync the record still has the format settings", record is { LastSyncedUtc: not null, ConvertTo: "aac192", ShrinkLossy: true },
            $"{record?.LastSyncedUtc} {record?.ConvertTo} {record?.ShrinkLossy} / {page.ResultText}");
        t.True("format: after a sync the page keeps the chosen format", page.ConvertTo == IpodFormatChoice.Aac192 && page.ShrinkLossy);
    }
}
