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
        SummaryText(t);
        await ChooseAndOverride(t, dir);
        await BulkFromPicker(t, dir);
        await TagsDuringRebuild(t, dir);
        await ManyTargets(t, dir);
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

    private static IpodOverviewNode? AddLine(IpodPageViewModel page, long id)
    {
        var key = page.Plan?.Add.FirstOrDefault(a => a.Song.Id == id).Item?.Key;
        return page.SongLines(IpodPreviewKind.Add).FirstOrDefault(l => l.Key == key);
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

        t.True("format: starts with ALAC", page.FormatChoice == IpodFormatChoice.Alac);
        t.True("choose format: starts off (Wheelhouse uses ALAC by itself)", !page.ChoosesOwnFormat);
        t.True("choose format: an old record with another format starts on, a new one off",
            IpodFormatSettings.From(new IpodDeviceRecord { ConvertTo = "aac256" }).ChooseFormat
            && !IpodFormatSettings.From(new IpodDeviceRecord()).ChooseFormat
            && !IpodFormatSettings.From(new IpodDeviceRecord { ConvertTo = "aac256", ChooseFormat = false }).ChooseFormat);
        page.FormatChoice = null;   // what the drop-down sends while its lines are replaced
        t.True("format: a null choice from the drop-down is ignored", page.ConvertTo == IpodFormatChoice.Alac);
        page.FormatChoice = IpodFormatChoice.Aac256;
        await page.WhenIdleAsync();
        t.True("format: choosing AAC 256 (by value) keeps the choice after the sizes arrive",
            page.FormatChoice == IpodFormatChoice.Aac256 && page.SelectedFormat?.Choice == IpodFormatChoice.Aac256 && page.FormatOptions.All(o => o.Sized));
        t.True("format: choosing AAC 256 is saved in the record", r.Records.Load(IpodSyncRunnerTests.Identity)?.ConvertTo == "aac256",
            r.Records.Load(IpodSyncRunnerTests.Identity)?.ConvertTo);
        t.True("format: the plan uses AAC 256 for the lossless song", spy.LastInput.FormatSettings?.ConvertTo == "aac256"
            && page.Plan!.Formats[flac.Id].Label == "AAC 256" && AddLine(page, flac.Id)?.Detail == "→ AAC 256", AddLine(page, flac.Id)?.Detail);
        t.True("choose format: choosing a format turns it on, and that is saved",
            page.ChoosesOwnFormat && r.Records.Load(IpodSyncRunnerTests.Identity)?.ChooseFormat == true);

        page.ChoosesOwnFormat = false;
        await page.WhenIdleAsync();
        t.True("choose format: turning it off goes back to ALAC, saved and planned", page.ConvertTo == IpodFormatChoice.Alac
            && r.Records.Load(IpodSyncRunnerTests.Identity) is { ConvertTo: "alac", ChooseFormat: false }
            && spy.LastInput.FormatSettings is { ConvertTo: "alac", ChooseFormat: false } && page.Plan!.Formats[flac.Id].Action == IpodAction.ToAlac,
            page.Plan?.Formats[flac.Id].Label);
        t.True("choose format: off, the overview has no \"Keep … songs as they are\" line", page.Line(IpodPreviewKind.Kept) is null
            && page.Line(IpodPreviewKind.Add) is not null);
        page.ChoosesOwnFormat = true;
        await page.WhenIdleAsync();
        t.True("choose format: on, the overview says which songs are kept as they are, even with ALAC still chosen",
            page.ConvertTo == IpodFormatChoice.Alac && page.Line(IpodPreviewKind.Kept)?.Title.EndsWith("as they are") == true);
        page.FormatChoice = IpodFormatChoice.Aac256;
        await page.WhenIdleAsync();
        t.True("choose format: on again, AAC 256 can be chosen again", page.ChoosesOwnFormat && page.ConvertTo == IpodFormatChoice.Aac256
            && r.Records.Load(IpodSyncRunnerTests.Identity) is { ConvertTo: "aac256", ChooseFormat: true });

        // The Formats window: the song's album is listed; its Format menu gives it its own format.
        var list = page.OpenFormatsList();
        await page.WhenIdleAsync();
        var albumRow = list.Rows.FirstOrDefault(x => x.Target.AlbumKey == flac.AlbumKey);
        t.True("formats window: lists playlists then albums, including the song's album (no tag yet)", albumRow is { Missing: false, FormatTag: null }
            && !list.IsLoading && list.Title == "Formats for albums and playlists"
            && list.Rows.SkipWhile(x => x.Target.IsPlaylist).All(x => !x.Target.IsPlaylist));
        list.Search = "no album is called this";
        await page.WhenIdleAsync();
        t.True("formats window: the search filters the list", list.Rows.Count == 0);
        list.Search = "";
        await page.WhenIdleAsync();

        var menu = list.FormatMenuFor([albumRow])!;
        t.True("format menu: every format, none marked, and 'Use the default format' is off with nothing to clear",
            menu.Choices.Count == IpodFormatChoices.Offered.Count && menu.Choices.All(c => !c.IsCurrent)
            && !menu.CanUseDefault && !menu.UseDefaultCommand.CanExecute(null));
        t.Equal("format menu: the last line names the main format", "Use the default format (AAC 256 kbps)", menu.UseDefaultText);
        menu.Choices.Single(c => c.Choice == IpodFormatChoice.Alac).Command.Execute(null);
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity)!;
        t.True("format: the album's own format is saved", saved.Overrides.Count == 1 && saved.Overrides[0].AlbumKey == flac.AlbumKey
            && saved.Overrides[0].ConvertTo == "alac" && saved.ConvertTo == "aac256");
        t.True("format: the album is planned in its own format", page.Plan!.Formats[flac.Id].Action == IpodAction.ToAlac);
        var top = list.Rows.FirstOrDefault();
        t.True("formats window: the album moves to the top with its tag", top is { FormatTag: "ALAC" }
            && top.Target.AlbumKey == flac.AlbumKey && list.Rows.Count(x => x.Target.AlbumKey == flac.AlbumKey) == 1);
        t.True("format summary: '1 album uses its own format' with Show…", page.FormatExceptionsText == "1 album uses its own format"
            && page.HasFormatExceptions && page.FormatExceptionsLinkText == "Show…", page.FormatExceptionsText);

        var again = list.FormatMenuFor([top])!;
        t.True("format menu: the album's format is marked and 'Use the default format' is on",
            again.Choices.Single(c => c.IsCurrent).Choice == IpodFormatChoice.Alac && again.CanUseDefault && again.UseDefaultCommand.CanExecute(null));
        again.UseDefaultCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("format: 'Use the default format' takes it away and the main format comes back",
            r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0 && page.Plan!.Formats[flac.Id].Label == "AAC 256");
        t.True("formats window: the album goes back among the albums without a tag",
            list.Rows.Single(x => x.Target.AlbumKey == flac.AlbumKey) is { FormatTag: null } && list.Rows.All(x => x.FormatTag is null));
        t.True("format summary: with none it offers Choose…", page.FormatExceptionsText == "Albums and playlists can have their own format"
            && !page.HasFormatExceptions && page.FormatExceptionsLinkText == "Choose…");
        page.CloseFormatsList(list);
    }

    /// <summary>The right-click Format menu on picker rows: one, many, mixed, a playlist, and clearing; tags and the summary follow.</summary>
    private static async Task BulkFromPicker(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var trip = r.Library.CreatePlaylist("Road trip");
        r.Library.AddToPlaylist(trip.Id, [r.Songs[1].Id]);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        var spy = new PlanSpy();
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var albums = page.Albums.ToList();
        var road = page.Playlists.Single(p => p.Label == "Road trip");
        t.True("format setup: at least four albums", albums.Count >= 4, albums.Count.ToString());
        if (albums.Count < 4) return;
        var wasTicked = albums[0].IsTicked;
        var status = albums[0].TickStatus;
        albums[0].IsTicked = !wasTicked;
        t.True("picker rows: screen readers hear 'Ticked' / 'Not ticked'", status == (wasTicked ? "Ticked" : "Not ticked")
            && albums[0].TickStatus == (wasTicked ? "Not ticked" : "Ticked"));
        albums[0].IsTicked = wasTicked;
        await page.WhenIdleAsync();

        t.True("format menu: artists and genres can't have a format", page.Artists.All(x => !x.CanHaveFormat) && page.Genres.All(x => !x.CanHaveFormat)
            && page.FormatMenuFor(page.Artists.Take(2)) is null && page.FormatMenuFor(page.Genres) is null);
        t.True("format menu: playlists and albums can, and start without tags", albums.All(x => x.CanHaveFormat && x.FormatTag is null)
            && road.CanHaveFormat && road.FormatTag is null);
        t.True("format summary: with none it says they can have their own format", page.FormatExceptionsText == "Albums and playlists can have their own format"
            && page.FormatExceptionsLinkText == "Choose…");

        var three = albums.Take(3).ToList();
        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        var menu = page.FormatMenuFor(three)!;
        t.True("format menu: for three rows, with the main format named", menu.Targets.Count == 3
            && menu.UseDefaultText == "Use the default format (ALAC – lossless)" && !menu.CanUseDefault);
        menu.Choices.Single(c => c.Choice == IpodFormatChoice.Aac192).Command.Execute(null);
        await page.WhenIdleAsync();
        var overrides = r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides;
        t.True("format bulk: three albums get AAC 192", overrides.Count == 3 && overrides.All(o => o.ConvertTo == "aac192")
            && overrides.Select(o => o.AlbumKey).ToHashSet().SetEquals(three.Select(x => x.Key)), string.Join(", ", overrides.Select(o => o.AlbumKey + "=" + o.ConvertTo)));
        t.True("format bulk: in one save and one re-plan", access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1,
            $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans");
        t.True("format tags: the three rows show 'AAC 192', the others nothing", three.All(x => x.FormatTag == "AAC 192" && x.HasFormatTag)
            && albums.Skip(3).All(x => x.FormatTag is null) && road.FormatTag is null);
        t.True("format summary: '3 albums use their own format' with Show…", page.FormatExceptionsText == "3 albums use their own format"
            && page.HasFormatExceptions && page.FormatExceptionsLinkText == "Show…", page.FormatExceptionsText);
        var first = r.Library.Snapshot().First(s => s.AlbumKey == three[0].Key);
        t.Equal("format: an album from the picker is saved as 'Artist – Album' (as the Formats window names it)",
            IpodPageText.AlbumName(first.EffectiveAlbumArtist, first.Album), overrides.Single(o => o.AlbumKey == three[0].Key).Name);

        (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        var same = page.FormatMenuFor(three)!;
        t.True("format menu: the shared format is marked", same.Choices.Single(c => c.IsCurrent).Choice == IpodFormatChoice.Aac192 && same.CanUseDefault);
        same.Choices.Single(c => c.Choice == IpodFormatChoice.Aac192).Command.Execute(null);
        await page.WhenIdleAsync();
        t.True("format: choosing the format they already have saves and plans nothing", access.SaveChoicesCalls == saves && spy.Calls == plans);

        var mixed = page.FormatMenuFor([three[0], albums[3]])!;
        t.True("format menu: rows with different formats mark none, and can still use the default", mixed.Choices.All(c => !c.IsCurrent) && mixed.CanUseDefault);
        mixed.Choices.Single(c => c.Choice == IpodFormatChoice.Mp3256).Command.Execute(null);
        await page.WhenIdleAsync();
        overrides = r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides;
        t.True("format mixed: one row changes, one is added, the others keep theirs", overrides.Count == 4
            && overrides.Single(o => o.AlbumKey == three[0].Key).ConvertTo == "mp3256" && overrides.Single(o => o.AlbumKey == albums[3].Key).ConvertTo == "mp3256"
            && overrides.Single(o => o.AlbumKey == three[1].Key).ConvertTo == "aac192");
        t.True("format tags: only the changed rows' tags change", three[0].FormatTag == "MP3 256" && albums[3].FormatTag == "MP3 256"
            && three[1].FormatTag == "AAC 192" && three[2].FormatTag == "AAC 192");

        page.FormatMenuFor([road])!.Choices.Single(c => c.Choice == IpodFormatChoice.Alac).Command.Execute(null);
        await page.WhenIdleAsync();
        t.True("format: a playlist row gets its own format and tag", road.FormatTag == "ALAC"
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Any(o => o.PlaylistId == trip.Id && o.ConvertTo == "alac"));
        t.Equal("format summary: albums and a playlist", "4 albums and 1 playlist use their own format", page.FormatExceptionsText);

        // A library change builds the rows again: the new rows carry the tags.
        r.Library.CreatePlaylist("Another list");
        await page.WhenIdleAsync();
        var rebuilt = page.Albums.Single(x => x.Key == three[1].Key);
        t.True("format tags: rows built again keep their tags", !ReferenceEquals(rebuilt, three[1]) && rebuilt.FormatTag == "AAC 192"
            && page.Playlists.Single(p => p.Label == "Road trip").FormatTag == "ALAC" && page.Playlists.Single(p => p.Label == "Another list").FormatTag is null);

        (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        var all = page.Albums.Take(4).Cast<object?>().Append(page.Playlists.Single(p => p.Label == "Road trip")).ToList();
        page.FormatMenuFor(all)!.UseDefaultCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("format: 'Use the default format' on many clears them all in one save and one re-plan",
            r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0 && access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1);
        t.True("format tags: and every tag goes", page.Albums.All(x => x.FormatTag is null) && page.Playlists.All(x => x.FormatTag is null)
            && page.FormatExceptionsText == "Albums and playlists can have their own format");
    }

    /// <summary>
    /// Thousands of targets at once (e.g. Ctrl+A in Albums): set, change, repeats, clear; quick and in one save each.
    /// Then nothing changes during a sync or after the page closes, and an open Formats list closes with its page.
    /// </summary>
    private static async Task ManyTargets(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 4).ToList(), 2, withPlayCounts: false);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        var targets = Enumerable.Range(0, 2000).Select(i => new IpodFormatTarget(null, $"synthetic album {i}", $"Album {i}")).ToList();

        var saves = access.SaveChoicesCalls;
        page.SetFormat(targets, IpodFormatChoice.Aac256);
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides;
        t.True("format many: 2000 albums get AAC 256 in one save", saved.Count == 2000 && saved.All(o => o.ConvertTo == "aac256")
            && access.SaveChoicesCalls == saves + 1 && page.FormatExceptionsText == IpodPageText.FormatExceptions(2000, 0)
            && page.FormatExceptionsText.EndsWith(" albums use their own format"), page.FormatExceptionsText);

        // Half change format, with every target listed twice; the order and the names stay.
        page.SetFormat(targets.Take(1000).Concat(targets.Take(1000)).ToList(), IpodFormatChoice.Mp3192);
        await page.WhenIdleAsync();
        saved = r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides;
        t.True("format many: 1000 of them (each listed twice) change to MP3 192, the rest keep AAC 256", saved.Count == 2000
            && saved.Take(1000).All(o => o.ConvertTo == "mp3192") && saved.Skip(1000).All(o => o.ConvertTo == "aac256")
            && saved.Select(o => o.AlbumKey).SequenceEqual(targets.Select(x => x.AlbumKey)) && saved[5].Name == "Album 5");

        page.SetFormat(targets, null);
        await page.WhenIdleAsync();
        t.True("format many: 'Use the default format' clears all 2000", r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0
            && page.FormatExceptionsText == "Albums and playlists can have their own format");

        var list = page.OpenFormatsList();
        var closedEvents = 0;
        list.Closed += (_, _) => closedEvents++;
        page.Dispose();
        saves = access.SaveChoicesCalls;
        var textBefore = page.FormatExceptionsText;
        page.SetFormat(targets.Take(1).ToList(), IpodFormatChoice.Alac);
        t.True("format: after the page closes nothing changes, and its Formats list closes (once)", access.SaveChoicesCalls == saves
            && page.FormatExceptionsText == textBefore && list.IsClosed && closedEvents == 1 && list.FormatMenuFor([]) is null);
        page.CloseFormatsList(list);
        t.True("format: closing the window afterwards doesn't close it twice", closedEvents == 1);
    }

    /// <summary>A format change made while the picker rows are being built again still ends with the right tags.</summary>
    private static async Task TagsDuringRebuild(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy(), debounce: TimeSpan.FromMilliseconds(300));
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var album = page.Albums[0];
        r.Library.CreatePlaylist("Made while building");   // the rows are built again after the debounce
        await Task.Delay(50);
        page.FormatMenuFor([album])!.Choices.Single(c => c.Choice == IpodFormatChoice.Aac128).Command.Execute(null);
        await page.WhenIdleAsync();
        t.True("format race: rows built from the older list still get the new tag",
            page.Albums.Single(x => x.Key == album.Key).FormatTag == "AAC 128" && page.Playlists.Any(p => p.Label == "Made while building"));
    }

    /// <summary>The summary line's wording (singular, plural, both kinds).</summary>
    private static void SummaryText(Check t)
    {
        t.Equal("format summary text: none", "Albums and playlists can have their own format", IpodPageText.FormatExceptions(0, 0));
        t.Equal("format summary text: one album", "1 album uses its own format", IpodPageText.FormatExceptions(1, 0));
        t.Equal("format summary text: one playlist", "1 playlist uses its own format", IpodPageText.FormatExceptions(0, 1));
        t.Equal("format summary text: both", "2 albums and 1 playlist use their own format", IpodPageText.FormatExceptions(2, 1));
        t.Equal("format summary text: one of each", "1 album and 1 playlist use their own format", IpodPageText.FormatExceptions(1, 1));
        t.Equal("format summary text: playlists only", "3 playlists use their own format", IpodPageText.FormatExceptions(0, 3));
        t.True("format tags: short labels", IpodPageText.FormatTag(IpodFormatChoice.Alac) == "ALAC"
            && IpodPageText.FormatTag(IpodFormatChoice.Aac256) == "AAC 256" && IpodPageText.FormatTag(IpodFormatChoice.Mp3192) == "MP3 192");
        t.True("format text: links", IpodPageText.FormatExceptionsLink(true) == "Show…" && IpodPageText.FormatExceptionsLink(false) == "Choose…");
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
            await page.WhenIdleAsync();
            var alac = Option(page, IpodFormatChoice.Alac).Bytes;
            t.True("format sizes: shrinking MP3s sent as they were changes the AAC 128 size",
                Option(page, IpodFormatChoice.Aac128).Bytes != alac && page.Plan!.Reconvert.Count > 0);
            page.TickOverview(page.Line(IpodPreviewKind.Reconvert)!, false);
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
        var ui = new FakeUi();
        using (var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui))
        {
            await TestPage.LoadAsync(page);
            page.SetFormat([new IpodFormatTarget(playlist.Id, null, playlist.Name)], IpodFormatChoice.Aac128);
            await page.WhenIdleAsync();
            var list = page.OpenFormatsList();
            await page.WhenIdleAsync();
            t.True("formats window: a playlist with its own format is listed first, by name, with its tag",
                list.Rows.FirstOrDefault() is { DisplayName: "Road trip", KindText: "Playlist", FormatTag: "AAC 128", Missing: false });
            page.CloseFormatsList(list);
            page.ShowFormatsCommand.Execute(null);
            t.True("formats window: Show… opens the window (in Entire library mode too)", page.IsEntireLibrary
                && ui.LastIpodFormats?.Title == IpodPageText.FormatsWindowTitle);
        }
        r.Library.DeletePlaylist(playlist.Id);
        using var again = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(again);
        t.Equal("format summary: a playlist no longer in the library still counts", "1 playlist uses its own format", again.FormatExceptionsText);
        var missing = again.OpenFormatsList();
        await again.WhenIdleAsync();
        var row = missing.Rows.FirstOrDefault();
        t.True("formats window: a deleted playlist shows '(not in library)', greyed, first", row is { Missing: true, FormatTag: "AAC 128" }
            && row.DisplayName == "Road trip (not in library)", row?.DisplayName);
        t.True("format: a missing override doesn't stop the plan", again.Plan is not null && again.CanSync);
        missing.FormatMenuFor([row])!.UseDefaultCommand.Execute(null);
        await again.WhenIdleAsync();
        t.True("formats window: 'Use the default format' on a missing one removes it",
            r.Records.Load(IpodSyncRunnerTests.Identity)!.Overrides.Count == 0 && missing.Rows.All(x => !x.Missing)
            && again.FormatExceptionsText == "Albums and playlists can have their own format");
        again.CloseFormatsList(missing);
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
        var ui = new FakeUi { OnIpodOverview = _ => { } };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        t.True("format: ALAC is marked as not fitting and a smaller format is recommended", !Option(page, IpodFormatChoice.Alac).Fits
            && page.FormatOptions.Single(o => o.Recommended).Choice != IpodFormatChoice.Alac && page.CanSync,
            string.Join(" | ", page.FormatOptions.Select(o => o.DisplayText)));
        var better = page.FormatOptions.Single(o => o.Recommended);
        t.True("format: the warning says how far over the 10% it is and what would fit", page.WontFitText is { } w
            && w.StartsWith("Leaves too little room: about ")
            && w.EndsWith($" over the 10% your iPod should keep free. {better.Label} would fit. {IpodPageText.ChooseFormatToFit}"),
            page.WontFitText);
        page.ChoosesOwnFormat = true;
        await page.WhenIdleAsync();
        t.True("choose format: with it on, the warning doesn't say to turn it on", page.WontFitText is { } on
            && on.EndsWith($" {better.Label} would fit."), page.WontFitText);
        t.True("format: the recommended line says so", better.DisplayText.EndsWith(" (Recommended)") && better.Text.EndsWith(" · fits"));

        await page.SyncAsync();
        t.True("format: the overview warns when little room is left, and Cancel syncs nothing", ui.Overviews.Count == 1
            && ui.Overviews[0].Warnings.SequenceEqual([page.WontFitText!]) && ui.Confirms.Count == 0
            && r.Records.Load(IpodSyncRunnerTests.Identity)?.LastSyncedUtc is null);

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
        await page.WhenIdleAsync();
        await page.SyncAsync();
        await page.WhenIdleAsync();
        var record = r.Records.Load(IpodSyncRunnerTests.Identity);
        t.True("format: after a sync the record still has the format settings", record is { LastSyncedUtc: not null, ConvertTo: "aac192" },
            $"{record?.LastSyncedUtc} {record?.ConvertTo} / {page.ResultText}");
        t.True("format: after a sync the page keeps the chosen format", page.ConvertTo == IpodFormatChoice.Aac192);
    }
}
