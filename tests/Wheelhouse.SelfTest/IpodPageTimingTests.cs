using System.Diagnostics;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The iPod page with a big library (3,840 songs, 3,069 lossless): nothing it runs on the "UI thread" (posted
/// actions) may take long, so the page draws at once and the sizes follow when ready.
/// </summary>
public static class IpodPageTimingTests
{
    public const int Songs = 3840;
    public const int Lossless = 3069;

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: big library timing (fake iPod):");
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 0);
        var batch = new List<Track>();
        for (var i = 0; i < Songs; i++)
        {
            var song = r.Scenario.File(1000 + i, i < Lossless ? ".flac" : ".mp3");
            song.Album = $"Album {i / 12}";
            song.Artist = $"Artist {i / 40}";
            song.Title = $"Song {i}";
            if (i < Lossless)
            {
                song.Format = AudioFormat.Flac;
                song.BitsPerSample = 16;
                song.Bitrate = 900;
            }
            batch.Add(song);
        }
        r.Library.AddOrUpdateFromScan(batch);

        var ui = new FakeUi { PostTimes = [] };
        var spy = new PlanSpy();
        using var page = new IpodPageViewModel(r.Root, r.Library, TestAccess.For(r, r.Runner, []), ui, new IpodPageOptions
        {
            Plan = spy.Plan, SaveDelay = TimeSpan.Zero,
        }) { IsActive = true };
        var watch = Stopwatch.StartNew();
        await page.LoadAsync();
        await page.WhenIdleAsync();
        var total = watch.Elapsed.TotalMilliseconds;
        double max, sum;
        lock (ui.PostTimes) (max, sum) = (ui.PostTimes.Max(), ui.PostTimes.Sum());
        Console.WriteLine($"    load to idle {total:0} ms; {ui.PostTimes.Count} UI steps, longest {max:0} ms, all together {sum:0} ms");
        t.True("timing: a big library plans and sizes the formats", page.Plan is not null && page.FormatOptions.All(o => o.Sized)
            && page.SelectedFormat?.Choice == IpodFormatChoice.Alac);
        // Generous limit: the work is all in the background, so even a busy PC stays far below this.
        t.True("timing: no UI step takes longer than 1 s with 3,840 songs", max < 1000, $"{max:0} ms");

        // Choosing another format re-plans in the background too.
        ui.PostTimes.Clear();
        watch.Restart();
        page.SelectedFormat = page.FormatOptions.Single(o => o.Choice == IpodFormatChoice.Aac256);
        await page.WhenIdleAsync();
        lock (ui.PostTimes) max = ui.PostTimes.DefaultIfEmpty().Max();
        Console.WriteLine($"    new format to idle {watch.Elapsed.TotalMilliseconds:0} ms; longest UI step {max:0} ms");
        t.True("timing: changing the format keeps every UI step short", max < 1000 && page.SelectedFormat?.Choice == IpodFormatChoice.Aac256, $"{max:0} ms");
    }
}
