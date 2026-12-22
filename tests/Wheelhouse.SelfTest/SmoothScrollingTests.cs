using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>View ▸ Smooth Scrolling: the saved setting and <see cref="WheelGlide"/>. No UI; settings go to a temp folder.</summary>
public static class SmoothScrollingTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

    public static void Run(Check t)
    {
        Console.WriteLine("smooth scrolling:");
        Setting(t);
        Ending(t);
        Screens(t);

        t.True("one notch down goes 96 pixels", WheelGlide.StepFor(-120, 3, 600) == 96);
        t.True("one notch up goes back as far", WheelGlide.StepFor(120, 3, 600) == -96);
        t.True("a touchpad's small turn goes a small way", WheelGlide.StepFor(-30, 3, 600) == 24);
        t.True("Windows set to a page at a time", WheelGlide.StepFor(-120, -1, 600) == 540);
        t.True("never more than a page in a small list", WheelGlide.StepFor(-120, 3, 60) == 54);

        var g = new WheelGlide();
        g.Turn(96, 0, 1000);
        var (last, frames, forward) = Finish(g, 0, 1000);
        t.True("glides to exactly one step", last == 96 && forward);
        t.True("takes several frames, under a second", frames is > 5 and < 60);

        g.Turn(96, 0, 1000);
        var part = g.Next(Frame, 0, 1000)!.Value;
        g.Turn(96, part, 1000);
        t.True("quick turns add up", g.Target == 192);
        g.Turn(-96, part, 1000);
        t.True("turning back starts from here", g.Target == Math.Max(0, part - 96));

        g.Stop();
        g.Turn(96, 950, 1000);
        t.True("stops at the bottom", Finish(g, 950, 1000).Last == 1000);
        g.Turn(96, 1000, 1000);
        t.True("nothing to do at the bottom", !g.IsMoving && g.Next(Frame, 1000, 1000) is null);

        g.Turn(96, 0, 1000);
        g.Next(Frame, 0, 1000);
        t.True("a jump elsewhere ends the glide", g.Next(Frame, 700, 1000) is null && !g.IsMoving);
        g.Turn(96, 500, 1000);
        t.True("the list got shorter: ends at its new bottom", Finish(g, 500, 520).Last == 520);
    }

    /// <summary>The end of a glide: even steps that never pause, and no drift in an area that rounds its position.</summary>
    private static void Ending(Check t)
    {
        foreach (var pixel in new[] { 1, 0.8, 2 / 3.0 })
        {
            var g = new WheelGlide();
            g.Turn(96, 0, 1000);
            var steps = new List<double>();
            var (at, whole) = (0.0, true);
            while (steps.Count < 1000 && g.Next(Frame, at, 1000, pixel) is { } next)
            {
                if (g.IsMoving) whole &= Math.Abs(next / pixel - Math.Round(next / pixel)) < 1e-6;
                next = Math.Round(next);   // as a list does
                steps.Add(next - at);
                at = next;
            }
            t.True($"pixel {pixel:0.##}: whole pixels all the way", whole);
            t.True($"pixel {pixel:0.##}: a list that rounds still ends exactly one step on", at == 96);
            t.True($"pixel {pixel:0.##}: no frame stands still before the end", steps.SkipLast(1).All(s => s >= 1));
            t.True($"pixel {pixel:0.##}: never speeds up by more than a pixel", steps.Zip(steps.Skip(1)).All(p => p.Second <= p.First + 1));
        }
    }

    /// <summary>On screens of 60 to 360 Hz: at 60 each step is no longer than the one before.</summary>
    private static void Screens(Check t)
    {
        foreach (var hz in new[] { 60, 144, 360 })
        {
            var g = new WheelGlide();
            g.Turn(96, 0, 1000);
            var steps = new List<double>();
            var at = 0.0;
            while (steps.Count < 1000 && g.Next(TimeSpan.FromSeconds(1.0 / hz), at, 1000) is { } next)
            {
                steps.Add(next - at);
                at = next;
            }
            var time = steps.Count * 1000 / hz;
            t.True($"{hz} Hz: one notch arrives in 0.2 to 0.45 s ({time} ms)", at == 96 && time is >= 200 and <= 450);
            if (hz == 60) t.True("60 Hz: steps only get shorter: " + string.Join(' ', steps), steps.Zip(steps.Skip(1)).All(p => p.Second <= p.First));
            else t.True($"{hz} Hz: the last fifteenth of a second goes one pixel at a time", steps.TakeLast(hz / 15).All(s => s is 0 or 1));
        }
    }

    private static (double Last, int Frames, bool Forward) Finish(WheelGlide g, double from, double max)
    {
        var (at, frames, forward) = (from, 0, true);
        while (frames < 1000 && g.Next(Frame, at, max) is { } next)
        {
            forward &= next >= at;
            at = next;
            frames++;
        }
        return (at, frames, forward);
    }

    private static void Setting(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-smooth-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var store = new SettingsStore(folder);
            var library = new MusicLibrary(null);
            var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), store.Load(), store);
            var told = false;
            vm.PropertyChanged += (_, e) => told |= e.PropertyName == nameof(MainViewModel.SmoothScrolling);
            t.True("on at first", vm.SmoothScrolling);
            vm.ToggleSmoothScrollingCommand.Execute(null);
            t.True("the menu item turns it off and says so", !vm.SmoothScrolling && told);
            vm.Dispose();
            t.True("remembered for the next start", !new SettingsStore(folder).Load().SmoothScrolling);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }
}
