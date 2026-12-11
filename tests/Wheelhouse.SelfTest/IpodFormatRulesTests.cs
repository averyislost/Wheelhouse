using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The format setting: record fields, overrides (<see cref="IpodFormatRules"/>), sizes and the recommendation.</summary>
public static class IpodFormatRulesTests
{
    private const long GB = 1L << 30;

    public static void Run(Check t)
    {
        Console.WriteLine("iPod format setting:");
        RecordFields(t);
        Rules(t);
        Advisor(t);
    }

    private static Track Flac(long id, string artist = "Band", string album = "Other", long size = 30_000_000) => new()
    {
        Id = id, Path = $@"C:\music\{id}.flac", Format = AudioFormat.Flac, BitsPerSample = 16, SampleRate = 44100, Channels = 2,
        FileSize = size, DurationMs = 240_000, Title = $"Song {id}", Artist = artist, Album = album,
    };

    private static void RecordFields(Check t)
    {
        var dir = Path.Combine(Path.GetTempPath(), "wheelhouse-format-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new IpodDeviceRecordStore(dir);
            const string identity = "guid:00000000000000aa";
            File.WriteAllText(store.PathFor(identity), """{ "Version": 1, "Mode": "Selected", "EjectWhenDone": true }""");
            var old = store.Load(identity)!;
            t.True("record: an older record without format settings loads with the defaults",
                old.ConvertTo == "alac" && !old.ShrinkLossy && old.Overrides.Count == 0 && old.Mode == IpodSyncMode.Selected);

            old.ConvertTo = "aac256";
            old.ShrinkLossy = true;
            old.Overrides = [new IpodFormatOverride { PlaylistId = 7, ConvertTo = "mp3320" }, new IpodFormatOverride { AlbumKey = "a\u001fb", ConvertTo = "alac" }];
            store.Save(identity, old);
            var back = store.Load(identity)!;
            t.True("record: format settings round-trip", back.ConvertTo == "aac256" && back.ShrinkLossy && back.Overrides.Count == 2
                && back.Overrides[0] is { PlaylistId: 7, AlbumKey: null, ConvertTo: "mp3320" }
                && back.Overrides[1] is { PlaylistId: null, AlbumKey: "a\u001fb", ConvertTo: "alac" });
            var settings = IpodFormatSettings.From(back);
            var copy = new IpodDeviceRecord();
            settings.ApplyTo(copy);
            t.True("record: settings copy across without sharing the overrides", copy.ConvertTo == "aac256" && copy.ShrinkLossy
                && copy.Overrides.Count == 2 && !ReferenceEquals(copy.Overrides[0], back.Overrides[0]));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static void Rules(Check t)
    {
        var inAlbum = Flac(1, "Band", "Loud");
        var other = Flac(2);
        var both = Flac(3, "Band", "Mixed");
        var none = new Dictionary<long, IReadOnlyList<long>>();

        var album = new IpodFormatOverride { AlbumKey = inAlbum.AlbumKey, ConvertTo = "aac128" };
        var rules = new IpodFormatRules(IpodFormatChoice.Alac, false, [album], none);
        t.True("rules: an album override (AAC 128) changes that album's FLAC", rules.PlanFor(inAlbum) is { Action: IpodAction.ToAac, TargetBitrate: 128 });
        t.Equal("rules: other songs keep the main choice (ALAC)", IpodAction.ToAlac, rules.PlanFor(other).Action);

        var members = new Dictionary<long, IReadOnlyList<long>> { [10] = [3] };
        var mixed = new IpodFormatRules(IpodFormatChoice.Alac, false,
            [new IpodFormatOverride { PlaylistId = 10, ConvertTo = "mp3320" }, new IpodFormatOverride { AlbumKey = both.AlbumKey, ConvertTo = "aac256" }], members);
        t.Equal("rules: a song in two overrides takes the better one (MP3 320 beats AAC 256)", IpodFormatChoice.Mp3320, mixed.ChoiceFor(both));

        var up = new IpodFormatRules(IpodFormatChoice.Aac256, false, [new IpodFormatOverride { AlbumKey = inAlbum.AlbumKey, ConvertTo = "alac" }], none);
        t.True("rules: an ALAC override beats a lower main choice", up.ChoiceFor(inAlbum) == IpodFormatChoice.Alac && up.ChoiceFor(other) == IpodFormatChoice.Aac256);

        var missing = new IpodFormatRules(IpodFormatChoice.Aac192, false, [new IpodFormatOverride { PlaylistId = 99, ConvertTo = "alac" }], members);
        t.Equal("rules: an override for a playlist that isn't there is ignored", IpodFormatChoice.Aac192, missing.ChoiceFor(both));
        var gone = new IpodFormatRules(IpodFormatChoice.Aac192, false, [new IpodFormatOverride { AlbumKey = "nobody\u001fnothing", ConvertTo = "alac" }], none);
        t.Equal("rules: an album override matching no song is ignored", IpodFormatChoice.Aac192, gone.ChoiceFor(other));

        var moved = rules.WithMain(IpodFormatChoice.Aac192);
        t.True("rules: WithMain keeps the overrides", moved.ChoiceFor(inAlbum) == IpodFormatChoice.Aac128 && moved.ChoiceFor(other) == IpodFormatChoice.Aac192
            && moved.Main == IpodFormatChoice.Aac192 && rules.Main == IpodFormatChoice.Alac);

        var mp3 = new Track { Id = 4, Path = @"C:\music\4.mp3", Format = AudioFormat.Mp3, Bitrate = 320, DurationMs = 200_000, FileSize = 8_000_000 };
        var shrink = new IpodFormatRules(IpodFormatChoice.Aac128, true, [], none);
        t.True("rules: Shrink passes through (MP3 320 → AAC 128)", shrink.PlanFor(mp3) is { Action: IpodAction.ToAac, TargetBitrate: 128 }
            && shrink.WithMain(IpodFormatChoice.Aac256).ShrinkLossy);
        t.Equal("rules: without Shrink the MP3 is copied", IpodAction.Copy, new IpodFormatRules(IpodFormatChoice.Aac128, false, [], none).PlanFor(mp3).Action);
    }

    /// <summary>One FLAC song whose ALAC estimate is <paramref name="alacBytes"/> and whose AAC 320 estimate is <paramref name="aac320Bytes"/>.</summary>
    private static Track Sized(long alacBytes, long aac320Bytes)
    {
        var song = Flac(50, size: (long)Math.Round(alacBytes / 1.05));
        song.DurationMs = (long)Math.Round(aac320Bytes / (320 * 1000 / 8 * 1.01) * 1000);
        return song;
    }

    private static void Advisor(Check t)
    {
        var none = new Dictionary<long, IReadOnlyList<long>>();
        var rules = new IpodFormatRules(IpodFormatChoice.Alac, false, [], none);

        var a = IpodFormatAdvisor.Options([Sized(80 * GB, 40 * GB)], rules, 100 * GB, 5 * GB);
        t.True("advisor: one option per choice, in the drop-down order", a.Select(o => o.Choice).SequenceEqual(IpodFormatChoices.Offered));
        t.True("advisor: ALAC at 80 GB fits and is recommended", a[0] is { Choice: IpodFormatChoice.Alac, Fits: true, Recommended: true }
            && a.Count(o => o.Recommended) == 1);
        t.InRange("advisor: the size is the sum of the estimates", a[0].Bytes, 80 * GB - 2, 80 * GB + 2);
        t.Equal("advisor: option text", "ALAC – lossless · about 80 GB · fits", a[0].Text);
        t.Equal("advisor: the recommended option says so", "ALAC – lossless · about 80 GB · fits (Recommended)", a[0].DisplayText);

        var b = IpodFormatAdvisor.Options([Sized(95 * GB, 40 * GB)], rules, 100 * GB, 5 * GB);
        t.True("advisor: ALAC at 95 GB doesn't fit; AAC 320 at 40 GB is recommended",
            !b[0].Fits && b.Single(o => o.Recommended).Choice == IpodFormatChoice.Aac320);
        t.Equal("advisor: won't-fit text names the size and a choice that fits",
            "Leaves too little room: about 10 GB over the 10% your iPod should keep free. AAC 320 kbps would fit.",
            IpodFormatAdvisor.WontFitText(b, IpodFormatChoice.Alac));
        t.Equal("advisor: no won't-fit text for a choice that fits", null, IpodFormatAdvisor.WontFitText(b, IpodFormatChoice.Aac256));
        t.True("advisor: a won't-fit option's text says so", b[0].Text.EndsWith("· won't fit"), b[0].Text);

        var c = IpodFormatAdvisor.Options([Sized(95 * GB, 40 * GB)], rules, 10 * GB, 5 * GB);
        t.True("advisor: when nothing fits, AAC 128 is recommended", c.All(o => !o.Fits) && c.Single(o => o.Recommended).Choice == IpodFormatChoice.Aac128);
        t.True("advisor: and the won't-fit text asks for fewer songs", IpodFormatAdvisor.WontFitText(c, IpodFormatChoice.Alac) is { } text
            && text.StartsWith("Leaves too little room: about ") && text.EndsWith("No format leaves enough room, so choose fewer songs."));

        t.Equal("advisor: no same-size note when the formats differ in size", null, IpodFormatAdvisor.SameSizeText(b));
        var same = b.Select(o => o with { Bytes = 50 * GB }).ToList();
        t.Equal("advisor: equal sizes everywhere explain that songs on the iPod keep their format",
            IpodFormatAdvisor.SameSizeNote, IpodFormatAdvisor.SameSizeText(same));
        t.Equal("advisor: no same-size note before sizes are known", null, IpodFormatAdvisor.SameSizeText(IpodFormatAdvisor.Unsized()));

        t.True("advisor: MP3 choices are never recommended", new[] { a, b, c }.All(list => list.All(o => !(o.Recommended && IpodFormatChoices.IsMp3(o.Choice)))));

        var empty = IpodFormatAdvisor.Options(Array.Empty<Track>(), rules, 0, 0);
        t.True("advisor: no songs and no capacity known: everything 'fits' at 0 bytes, ALAC recommended",
            empty.All(o => o.Bytes == 0 && o.Fits) && empty[0].Recommended);

        // Songs already on the iPod count at their iPod size unless the choice would send them again.
        var song = Sized(80 * GB, 40 * GB);
        long Size(IpodFormatSong s, IpodFormatChoice choice) => IpodFormatAdvisor.Options([s], rules, 1000 * GB, 0).Single(o => o.Choice == choice).Bytes;
        var older = new IpodFormatSong(song, 70 * GB);
        t.True("advisor: an older link (format not remembered) keeps its iPod size under any choice",
            Size(older, IpodFormatChoice.Alac) == 70 * GB && Size(older, IpodFormatChoice.Aac256) == 70 * GB);
        var sentAlac = new IpodFormatSong(song, 70 * GB, "alac");
        t.True("advisor: a song sent as ALAC keeps its size under ALAC and is estimated under AAC",
            Size(sentAlac, IpodFormatChoice.Alac) == 70 * GB && Size(sentAlac, IpodFormatChoice.Aac320) is > 39 * GB and < 41 * GB);
        var unticked = new IpodFormatSong(song, 70 * GB, "aac256", ReconvertUnticked: true);
        t.True("advisor: an unticked re-convert keeps its iPod size", Size(unticked, IpodFormatChoice.Alac) == 70 * GB);
        var newAudio = new IpodFormatSong(song, 70 * GB, NewAudio: true);
        t.InRange("advisor: a song getting new audio is estimated", Size(newAudio, IpodFormatChoice.Alac), 80 * GB - 2, 80 * GB + 2);
    }
}
