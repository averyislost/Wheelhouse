using Wheelhouse.Core.Models;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

internal sealed class FakePlayer : IAudioPlayer
{
    public event EventHandler<TrackStartedEventArgs>? TrackStarted;
    public event EventHandler<long>? QueueEnded;
    public event EventHandler<PlaybackErrorEventArgs>? Error;

    public PlayerState State { get; private set; }
    public long CurrentTrackId { get; private set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(200);
    public float Volume { get; set; }
    public long NextId { get; private set; }
    public List<long> Played { get; } = new();

    /// <summary>The gain each song was started, loaded or queued with, by song id.</summary>
    public Dictionary<long, float> Gains { get; } = new();

    /// <summary>Songs opened paused with <see cref="Load"/>, with the position.</summary>
    public List<(long Id, TimeSpan Position)> Loaded { get; } = new();

    /// <summary>Ids <see cref="Load"/> refuses (as if the file couldn't be opened).</summary>
    public HashSet<long> Unloadable { get; } = new();

    /// <summary>The fade length of the last <see cref="Pause(int)"/>; -1 when Pause() was used.</summary>
    public int LastPauseFadeMs { get; private set; } = -1;

    /// <summary>How many times <see cref="Play"/> was called, whatever happened.</summary>
    public int PlayCalls { get; private set; }

    public void Play(string path, long trackId, float gain = 1f)
    {
        PlayCalls++;
        EqualizerAtHandOver.Add((trackId, Equalizer.Songs.ContainsKey(trackId)));
        if (DeviceFails)
        {
            // As NAudioPlayer: nothing plays, the player stops and reports a device error.
            CurrentTrackId = 0;
            Position = TimeSpan.Zero;
            State = PlayerState.Stopped;
            Error?.Invoke(this, new PlaybackErrorEventArgs(trackId, "Couldn't open the audio device: test", deviceFailed: true));
            return;
        }
        var prev = CurrentTrackId;
        CurrentTrackId = trackId;
        Position = TimeSpan.Zero;
        State = PlayerState.Playing;
        Played.Add(trackId);
        Gains[trackId] = gain;
        TrackStarted?.Invoke(this, new TrackStartedEventArgs(trackId, prev, false));
    }

    /// <summary>While true, <see cref="Load"/> fails as if the audio device couldn't be opened.</summary>
    public bool DeviceFails { get; set; }

    /// <summary>How many times <see cref="Load"/> was called, whatever it answered.</summary>
    public int LoadCalls { get; private set; }

    public LoadResult Load(string path, long trackId, TimeSpan position, float gain = 1f)
    {
        LoadCalls++;
        if (Unloadable.Contains(trackId)) return LoadResult.FileFailed;
        if (DeviceFails)
        {
            CurrentTrackId = 0;
            Position = TimeSpan.Zero;
            State = PlayerState.Stopped;
            return LoadResult.DeviceFailed;
        }
        CurrentTrackId = trackId;
        Position = position;
        State = PlayerState.Paused;
        NextId = 0;
        Gains[trackId] = gain;
        Loaded.Add((trackId, position));
        return LoadResult.Ok;
    }

    public bool NextContinuous { get; private set; }
    public PlaybackOptions Options { get; set; } = new();
    public string? OutputDeviceId { get; set; }
    public IReadOnlyList<AudioDevice> GetOutputDevices() => new[] { new AudioDevice("dev-1", "Speakers") };

    public void SetNext(string? path, long trackId, bool continuous = false, float gain = 1f)
    {
        NextId = path is null ? 0 : trackId;
        NextContinuous = continuous;
        if (path is null) return;
        Gains[trackId] = gain;
        EqualizerAtHandOver.Add((trackId, Equalizer.Songs.ContainsKey(trackId)));
    }

    /// <summary>Simulates the current song reaching its end.</summary>
    public void Finish()
    {
        var prev = CurrentTrackId;
        if (NextId != 0)
        {
            CurrentTrackId = NextId;
            NextId = 0;
            Position = TimeSpan.Zero;
            Played.Add(CurrentTrackId);
            TrackStarted?.Invoke(this, new TrackStartedEventArgs(CurrentTrackId, prev, true));
        }
        else
        {
            State = PlayerState.Stopped;
            QueueEnded?.Invoke(this, prev);
        }
    }

    /// <summary>As NAudioPlayer when the current song ends and the CD song got ready after it fails at once: by the time the
    /// news arrives the player has no song any more.</summary>
    public void FinishIntoFailure()
    {
        var (prev, failed) = (CurrentTrackId, NextId);
        (CurrentTrackId, NextId) = (0, 0);
        TrackStarted?.Invoke(this, new TrackStartedEventArgs(failed, prev, true));
        State = PlayerState.Stopped;
        Error?.Invoke(this, new PlaybackErrorEventArgs(failed, "test"));
    }

    public void RaiseError(long id) => Error?.Invoke(this, new PlaybackErrorEventArgs(id, "test"));

    /// <summary>A device failure reported while the player keeps going (e.g. a failed device switch that fell back to
    /// the old output): nothing is stopped.</summary>
    public void RaiseDeviceError(long id) => Error?.Invoke(this, new PlaybackErrorEventArgs(id, "The audio device stopped: test", deviceFailed: true));

    /// <summary>As NAudioPlayer when the output device drops out (or a device switch fails) under a loaded song: it
    /// notes the song and spot, closes everything, stops and reports a device failure with them.</summary>
    public void DropDevice()
    {
        var (id, at) = (CurrentTrackId, Position);
        CurrentTrackId = 0;
        Position = TimeSpan.Zero;
        NextId = 0;
        State = PlayerState.Stopped;
        Error?.Invoke(this, new PlaybackErrorEventArgs(id, "The audio device stopped: test", deviceFailed: true, position: at));
    }
    public void Pause()
    {
        State = PlayerState.Paused;
        LastPauseFadeMs = -1;
    }

    public void Pause(int fadeMs)
    {
        State = PlayerState.Paused;
        LastPauseFadeMs = fadeMs;
    }
    public void Resume() => State = PlayerState.Playing;
    public void Stop() => State = PlayerState.Stopped;
    public void Seek(TimeSpan position) => Position = position;
    public void GetSpectrum(float[] bands) => Array.Clear(bands);

    /// <summary>The last plan the view model sent.</summary>
    public EqualizerPlan Equalizer { get; private set; } = EqualizerPlan.Off;

    /// <summary>Each song started or queued, and whether its own setting was in the plan at that moment.</summary>
    public List<(long Id, bool Planned)> EqualizerAtHandOver { get; } = new();

    public void SetEqualizer(EqualizerPlan plan) => Equalizer = plan;
    public void Dispose() { }
}

internal sealed class FakeUi : IUiServices
{
    /// <summary>Every photo credit shown.</summary>
    /// <summary>Runs when the Choose Artist Photo window would show; its answer is "Use This Photo" (true) or Cancel.</summary>
    public Func<ArtistPhotoViewModel, bool>? OnArtistPhotos { get; set; }
    public bool ShowArtistPhotos(ArtistPhotoViewModel viewModel) => OnArtistPhotos?.Invoke(viewModel) ?? false;
    /// <summary>The picture file chosen (null = cancelled), and what it holds (null = not a picture).</summary>
    public string? PictureAnswer { get; set; }
    public byte[]? PictureBytes { get; set; }
    public string? PickPicture(string title) => PictureAnswer;
    public byte[]? ReadPicture(string path, int shortSide = 600) => PictureBytes;
    public List<(string Title, string Message, string Page)> PhotoCredits { get; } = [];
    public void ShowPhotoCredit(string title, string message, string page) => PhotoCredits.Add((title, message, page));
    public Func<GetInfoViewModel, bool>? OnGetInfo { get; set; }
    public string? PromptAnswer { get; set; }
    public List<string> Errors { get; } = new();
    private int _posts;
    /// <summary>How many times Post was called.</summary>
    public int Posts => Volatile.Read(ref _posts);
    /// <summary>What the person does in the Sync Overview; null = presses Sync now if it is on, else Cancel.</summary>
    public Action<IpodOverviewViewModel>? OnIpodOverview { get; set; }
    /// <summary>Every Sync Overview shown.</summary>
    public List<IpodOverviewViewModel> Overviews { get; } = new();
    /// <summary>Runs when the Review dialog would show; its answer is "Done" (true) or "Cancel" (false).</summary>
    public Func<IpodReviewViewModel, bool>? OnIpodReview { get; set; }

    /// <summary>While true, Post queues the action instead of running it (run them with <see cref="RunQueuedPosts"/>).</summary>
    public bool QueuePosts { get; set; }
    private readonly Queue<Action> _queued = new();

    public void Post(Action action)
    {
        Interlocked.Increment(ref _posts);
        lock (_queued)
        {
            if (QueuePosts)
            {
                _queued.Enqueue(action);
                return;
            }
        }
        if (PostTimes is null)
        {
            action();
            return;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        action();
        lock (PostTimes) PostTimes.Add(watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>When set, how long each posted ("UI thread") action took, in ms.</summary>
    public List<double>? PostTimes { get; set; }

    /// <summary>Stops queueing and runs everything queued, in order.</summary>
    public void RunQueuedPosts()
    {
        List<Action> actions;
        lock (_queued)
        {
            QueuePosts = false;
            actions = [.. _queued];
            _queued.Clear();
        }
        foreach (var action in actions) action();
    }

    public void ShowIpodOverview(IpodOverviewViewModel viewModel)
    {
        Overviews.Add(viewModel);
        if (OnIpodOverview is { } act) act(viewModel);
        else if (viewModel.SyncNowCommand.CanExecute(null)) viewModel.SyncNowCommand.Execute(null);
    }

    /// <summary>Every Import or Remove window shown; <see cref="ConfirmAnswer"/> says whether Import now / Remove now is pressed.</summary>
    public List<IpodContentsActionViewModel> ContentsActions { get; } = new();
    public void ShowIpodContentsAction(IpodContentsActionViewModel viewModel)
    {
        lock (ContentsActions) ContentsActions.Add(viewModel);
        if (ConfirmAnswer && viewModel.ConfirmCommand.CanExecute(null)) viewModel.ConfirmCommand.Execute(null);
    }

    public bool ShowIpodReview(IpodReviewViewModel viewModel) => OnIpodReview?.Invoke(viewModel) ?? false;
    /// <summary>The Formats window last "shown" (it closes again at once).</summary>
    public IpodFormatsListViewModel? LastIpodFormats { get; private set; }
    public void ShowIpodFormats(IpodFormatsListViewModel viewModel) => LastIpodFormats = viewModel;
    public string? PickFolder(string title) => PickFolderAnswer;
    public bool ShowGetInfo(GetInfoViewModel viewModel) => OnGetInfo?.Invoke(viewModel) ?? false;
    public PlaybackSettingsViewModel? LastPlaybackSettings { get; private set; }
    public void ShowPlaybackSettings(PlaybackSettingsViewModel viewModel) => LastPlaybackSettings = viewModel;
    /// <summary>The Equalizer window last "shown".</summary>
    public EqualizerViewModel? ShownEqualizer { get; private set; }
    public void ShowEqualizer(EqualizerViewModel viewModel) => ShownEqualizer = viewModel;
    public Func<SmartPlaylistEditorViewModel, bool>? OnSmartEditor { get; set; }
    public bool ShowSmartPlaylistEditor(SmartPlaylistEditorViewModel viewModel) => OnSmartEditor?.Invoke(viewModel) ?? false;
    public List<(string Title, string Message, string Initial)> Prompts { get; } = new();
    public string? Prompt(string title, string message, string initialText)
    {
        Prompts.Add((title, message, initialText));
        return PromptAnswer;
    }
    /// <summary>The Music Folders window last "shown".</summary>
    public MusicFoldersViewModel? LastMusicFolders { get; private set; }
    public void ShowMusicFolders(MusicFoldersViewModel viewModel) => LastMusicFolders = viewModel;
    /// <summary>What the person does in the Library Checkup window (it closes again at once).</summary>
    public Action<LibraryCheckupViewModel>? OnLibraryCheckup { get; set; }
    public void ShowLibraryCheckup(LibraryCheckupViewModel viewModel) => OnLibraryCheckup?.Invoke(viewModel);
    /// <summary>What PickFolder answers (null = cancelled).</summary>
    public string? PickFolderAnswer { get; set; }
    /// <summary>What Confirm answers.</summary>
    public bool ConfirmAnswer { get; set; } = true;
    /// <summary>Every Confirm question asked: title and message.</summary>
    public List<(string Title, string Message)> Confirms { get; } = new();
    public bool Confirm(string title, string message)
    {
        lock (Confirms) Confirms.Add((title, message));
        return ConfirmAnswer;
    }
    /// <summary>Every plain message shown.</summary>
    public List<(string Title, string Message)> Messages { get; } = new();
    public void ShowError(string title, string message)
    {
        lock (Messages) Messages.Add((title, message));
        lock (Errors) Errors.Add(title + ": " + message);
    }
    public List<string> Revealed { get; } = new();
    public void RevealInExplorer(string path) => Revealed.Add(path);
    /// <summary>Every "already in the folder" question, and its answer.</summary>
    public List<Wheelhouse.Presentation.Cd.ExistingSongsQuestion> ExistingSongs { get; } = new();
    public Func<Wheelhouse.Presentation.Cd.ExistingSongsAnswer> OnExistingSongs { get; set; } = () => Wheelhouse.Presentation.Cd.ExistingSongsAnswer.Import;
    public Wheelhouse.Presentation.Cd.ExistingSongsAnswer AskAboutExistingSongs(Wheelhouse.Presentation.Cd.ExistingSongsQuestion question)
    {
        ExistingSongs.Add(question);
        return OnExistingSongs();
    }
    /// <summary>Runs when the Look Up Cover window would show; its answer is "Use This Cover" (true) or Cancel.</summary>
    public Func<CoverLookupViewModel, bool>? OnCoverLookup { get; set; }
    public bool ShowCoverLookup(CoverLookupViewModel viewModel) => OnCoverLookup?.Invoke(viewModel) ?? false;
    /// <summary>Runs when the Add Podcast window would show.</summary>
    public Action<Wheelhouse.Presentation.ViewModels.Podcasts.AddPodcastViewModel>? OnAddPodcast { get; set; }
    public void ShowAddPodcast(Wheelhouse.Presentation.ViewModels.Podcasts.AddPodcastViewModel viewModel) => OnAddPodcast?.Invoke(viewModel);
    /// <summary>What the three-way Remove from Library question answers.</summary>
    public RemoveChoice RemoveChoiceAnswer { get; set; } = RemoveChoice.Cancel;
    /// <summary>Every three-way question asked: title and message.</summary>
    public List<(string Title, string Message)> RemoveChoices { get; } = new();
    /// <summary>Whether each three-way question made Cancel the default button.</summary>
    public List<bool> RemoveChoiceCancelDefault { get; } = new();
    public RemoveChoice AskRemoveFromLibrary(string title, string message, bool cancelIsDefault)
    {
        lock (RemoveChoices)
        {
            RemoveChoices.Add((title, message));
            RemoveChoiceCancelDefault.Add(cancelIsDefault);
        }
        return RemoveChoiceAnswer;
    }
    /// <summary>Every message-with-list shown: title, message, list header and lines.</summary>
    public List<(string Title, string Message, string Header, IReadOnlyList<string> Items)> ListMessages { get; } = new();
    public void ShowMessageWithList(string title, string message, string listHeader, IReadOnlyList<string> items)
    {
        lock (ListMessages) ListMessages.Add((title, message, listHeader, items));
    }
}

internal static class ViewModelTests
{
    public static void PlaybackSettingsTests(Check t)
    {
        // Playback settings
        Track T(string album, int disc, int no) => new() { Album = album, AlbumArtist = "X", Artist = "X", DiscNumber = disc, TrackNumber = no };
        t.True("album continuation: next track number, same disc", MainViewModel.IsAlbumContinuation(T("A", 1, 3), T("A", 1, 4)));
        t.True("album continuation: not across albums / gaps / discs",
            !MainViewModel.IsAlbumContinuation(T("A", 1, 3), T("B", 1, 4)) && !MainViewModel.IsAlbumContinuation(T("A", 1, 3), T("A", 1, 5)) &&
            !MainViewModel.IsAlbumContinuation(T("A", 1, 3), T("A", 2, 4)));
        t.Equal("format readout: lossless", "24-bit · 96 kHz", MainViewModel.FormatDetail(new Track { Format = AudioFormat.Flac, BitsPerSample = 24, SampleRate = 96000 }));
        t.Equal("format readout: 44.1 kHz", "16-bit · 44.1 kHz", MainViewModel.FormatDetail(new Track { Format = AudioFormat.Alac, BitsPerSample = 16, SampleRate = 44100 }));
        t.Equal("format readout: lossy", "256 kbps", MainViewModel.FormatDetail(new Track { Format = AudioFormat.Aac, Bitrate = 256, SampleRate = 44100 }));
        var ps = new AppSettings();
        var fp = new FakePlayer();
        var pvm = new PlaybackSettingsViewModel(ps, fp);
        t.Equal("settings: device list has System default first", "System default", pvm.Devices[0].Name);
        pvm.GapMs = -2000;
        pvm.FadeOutMs = 1500;
        t.Equal("settings: options applied to player live", new PlaybackOptions(150, 0, 1500, -2000), fp.Options);
        t.Equal("settings: gap label", "2 s crossfade", pvm.GapText);
        pvm.SmoothTransport = false;
        t.Equal("settings: smooth off → 0 ms", 0, fp.Options.SmoothTransportMs);
        pvm.SelectedDevice = pvm.Devices[1];
        t.Equal("settings: device applied", "dev-1", fp.OutputDeviceId);
        pvm.ResetCommand.Execute(null);
        t.Equal("settings: reset restores defaults (device kept)", (new PlaybackOptions(), "dev-1"), (fp.Options, fp.OutputDeviceId));
    }

    public static async Task SmartEditorTestsAsync(Check t, string work)
    {
        var lib = new MusicLibrary(new LibraryStore(Path.Combine(work, "smartdata")), TimeSpan.FromMilliseconds(50));
        Track Song(int i, string artist, int stars, int plays, int year) => new()
        {
            Path = Path.Combine(work, $"song{i}.flac"), Title = $"Song {i}", Artist = artist, Album = "A", Year = year,
            Rating = stars * 20, PlayCount = plays, DurationMs = 200_000 + i * 1000, DateAddedUtc = DateTime.UtcNow.AddDays(-i),
        };
        lib.AddOrUpdateFromScan(new[]
        {
            Song(1, "Pink Floyd", 5, 10, 1973), Song(2, "Pink Floyd", 3, 2, 1975), Song(3, "Radiohead", 4, 7, 1997),
            Song(4, "Radiohead", 0, 0, 2000), Song(5, "Massive Attack", 5, 1, 1998),
        });
        var ui = new FakeUi();

        // New playlist: default rule, count updates live.
        var ed = new SmartPlaylistEditorViewModel(lib, ui, "Floyd", null, isNew: true);
        ed.Rules[0].Text = "floyd";
        await ed.WaitForCountAsync();
        t.Equal("smart editor: live count", "Currently matches 2 songs", ed.MatchText);

        // Changing the field switches conditions and value box.
        var row = ed.Rules[0];
        row.Field = SmartRuleRowViewModel.FieldChoices.First(f => f.Value == SmartField.Rating);
        t.True("smart editor: rating shows stars and number conditions", row.ShowsStars && !row.ShowsTextBox && row.Operator.Value == SmartOperator.AtLeast);
        row.Stars = SmartRuleRowViewModel.StarChoices[4];
        await ed.WaitForCountAsync();
        t.Equal("smart editor: rating ≥ 4 matches 3", "Currently matches 3 songs", ed.MatchText);

        // Add a second rule, match any vs all.
        ed.AddRuleCommand.Execute(row);
        var year = ed.Rules[1];
        year.Field = SmartRuleRowViewModel.FieldChoices.First(f => f.Value == SmartField.Year);
        year.Operator = year.Operators.First(o => o.Value == SmartOperator.AtLeast);
        year.Text = "1997";
        await ed.WaitForCountAsync();
        t.Equal("smart editor: all (rating ≥ 4 and year ≥ 1997)", "Currently matches 2 songs", ed.MatchText);
        ed.Match = SmartPlaylistEditorViewModel.MatchChoices[1];
        await ed.WaitForCountAsync();
        t.Equal("smart editor: any", "Currently matches 4 songs", ed.MatchText);

        // Invalid number blocks saving.
        year.Text = "nineteen";
        t.True("smart editor: bad number can't be saved", !year.IsValid && !ed.CanSave);
        year.Text = "1997";

        // Limit.
        ed.LimitEnabled = true;
        ed.LimitText = "1";
        ed.LimitOrder = SmartPlaylistEditorViewModel.LimitOrderChoices.First(c => c.Value == SmartLimitOrder.MostPlayed);
        await ed.WaitForCountAsync();
        t.Equal("smart editor: limit 1", "Currently matches 1 song", ed.MatchText);

        // Minutes are stored as seconds and read back.
        var dur = new SmartRuleRowViewModel(new SmartRule(SmartField.Duration, SmartOperator.AtLeast, "330"));
        t.Equal("smart editor: 330 s shows as 5.5 minutes", 5.5.ToString("0.##"), dur.Text);
        dur.Text = "4";
        t.Equal("smart editor: 4 minutes saved as 240 s", "240", dur.ToRule().Value);

        // Saved rules round-trip through a new editor.
        var rules = ed.ToRules();
        var again = new SmartPlaylistEditorViewModel(lib, ui, "Floyd", rules, isNew: false);
        t.True("smart editor: rules round-trip", again.Rules.Count == 2 && !again.Match.Value && again.LimitEnabled && again.LimitText == "1"
            && again.Rules[0].Stars.Value == 4 && again.Rules[1].Text == "1997" && again.SaveLabel == "Save");

        // Autocomplete: case-insensitive, starts-with first, then word-start, then contains.
        var genres = new[] { "Rock", "Alternative", "Alt-Country", "Indie Alternative", "Salt Rock", "Pop" };
        var sug = SmartRuleRowViewModel.Suggest(genres, "alt");
        t.True("autocomplete: 'alt' suggests Alternative first group", sug.Count == 4 && sug[0] == "Alt-Country" && sug[1] == "Alternative"
            && sug[2] == "Indie Alternative" && sug[3] == "Salt Rock");
        t.True("autocomplete: not case-sensitive", SmartRuleRowViewModel.Suggest(genres, "ALT").SequenceEqual(sug));
        t.Equal("autocomplete: nothing when already complete", 0, SmartRuleRowViewModel.Suggest(genres, "pop").Count);
        t.Equal("autocomplete: nothing for empty text", 0, SmartRuleRowViewModel.Suggest(genres, "").Count);
        var ac = new SmartRuleRowViewModel(null, _ => genres);
        ac.Text = "alt";
        t.True("autocomplete: row shows choices", ac.ShowSuggestions && ac.Suggestions.Count == 4);
        ac.MoveSuggestion(1); // top choice starts highlighted, so one ↓ = 2nd
        ac.AcceptSuggestion();
        t.Equal("autocomplete: picking a choice fills the box", "Alternative|False", ac.Text + "|" + ac.ShowSuggestions);

        // Remove keeps at least one rule.
        again.RemoveRuleCommand.Execute(again.Rules[1]);
        again.RemoveRuleCommand.Execute(again.Rules[0]);
        t.Equal("smart editor: last rule can't be removed", 1, again.Rules.Count);
        lib.Dispose();
    }

    public static async Task RunAsync(Check t, string musicFolder, string work)
    {
        QueueTests(t);

        PlaybackSettingsTests(t);
        await SmartEditorTestsAsync(t, work);

        t.Equal("listen: finished = play", ListenOutcome.Play, ListenCounter.Classify(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(200), true));
        t.Equal("listen: half way = play", ListenOutcome.Play, ListenCounter.Classify(TimeSpan.FromSeconds(101), TimeSpan.FromSeconds(200), false));
        t.Equal("listen: 10 s then next = skip", ListenOutcome.Skip, ListenCounter.Classify(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(200), false));
        t.Equal("listen: 1 s flick = nothing", ListenOutcome.None, ListenCounter.Classify(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(200), false));

        var library = new MusicLibrary(new LibraryStore(Path.Combine(work, "vmdata")), TimeSpan.FromMilliseconds(50));
        var scanner = new LibraryScanner(library);
        var editor = new TagEditor(library);
        var player = new FakePlayer();
        var ui = new FakeUi();
        var settingsStore = new SettingsStore(Path.Combine(work, "vmdata"));
        var vm = new MainViewModel(library, scanner, editor, player, ui, settingsStore.Load(), settingsStore);

        t.True("vm: empty library flagged", vm.IsLibraryEmpty);
        await vm.ImportAsync(new[] { musicFolder });
        await WaitFor(() => vm.Albums.Count > 0);
        t.True("vm: import fills library", !vm.IsLibraryEmpty && library.Count > 0);
        t.True("vm: cover flow is default", vm.ShowCoverFlow);
        t.True("vm: albums built", vm.Albums.Any(a => a.Title == "Wish You Were Here"));

        await vm.WhenRefreshed;
        vm.Activity = null;
        var wywh = vm.Albums.ToList().FindIndex(a => a.Title == "Wish You Were Here");
        vm.CoverFlowIndex = wywh;
        t.Equal("vm: center album lists its songs", 3, vm.Tracks.Count);
        t.Equal("vm: in album order", "Welcome to the Machine", vm.Tracks[0].Title);
        t.True("vm: status mentions album", vm.StatusText.StartsWith("Wish You Were Here"), vm.StatusText);

        // Search narrows Cover Flow
        vm.SearchText = "beatles";
        await WaitFor(() => vm.Albums.Count == 1);
        t.Equal("vm: search narrows albums", "Abbey Road", vm.Albums.Single().Title);
        vm.SearchText = "";
        await WaitFor(() => vm.Albums.Count > 1);
        await vm.WhenRefreshed;

        // Browser mode
        vm.ShowBrowserCommand.Execute(null);
        await WaitFor(() => vm.GenreColumn.Count > 0);
        t.True("vm: browser mode on", vm.ShowBrowser && !vm.ShowCoverFlow);
        t.True("vm: genre column has All", vm.GenreColumn[0].Value is null && vm.GenreColumn[0].Label.StartsWith("All"));
        vm.SelectedGenre = vm.GenreColumn.First(g => g.Value == "Rock");
        await WaitFor(() => vm.Tracks.Count == 5);
        t.Equal("vm: genre filter", 5, vm.Tracks.Count);
        vm.SelectedArtist = vm.ArtistColumn.First(a => a.Value == "Pink Floyd");
        await WaitFor(() => vm.Tracks.Count == 3);
        t.Equal("vm: artist filter", 3, vm.Tracks.Count);
        vm.SortBy(Wheelhouse.Core.Library.TrackSortColumn.Title);
        await WaitFor(() => vm.Tracks[0].Title == "Have a Cigar");
        t.Equal("vm: sort by name", "Have a Cigar", vm.Tracks[0].Title);

        // Playback: play the album, let it run gaplessly, count plays
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        vm.CoverFlowIndex = vm.Albums.ToList().FindIndex(a => a.Title == "Wish You Were Here");
        vm.PlayAlbumCommand.Execute(vm.CenterAlbum);
        var first = vm.Tracks[0].Track;
        t.Equal("vm: album plays from track 1", first.Id, player.CurrentTrackId);
        t.Equal("vm: now playing title", "Welcome to the Machine", vm.NowTitle);
        t.True("vm: next song pre-loaded for gapless", player.NextId == vm.Tracks[1].Id);
        t.Equal("vm: Up Next shows the rest of the album", 2, vm.UpNext.Count);
        t.True("vm: now-playing row marked", vm.Tracks[0].IsNowPlaying);

        player.Finish();
        t.Equal("vm: gapless hand-over moves to track 2", vm.Tracks[1].Id, player.CurrentTrackId);
        t.Equal("vm: finished song counted as a play", 1, library.Get(first.Id)!.PlayCount);
        t.Equal("vm: Up Next shrinks", 1, vm.UpNext.Count);

        player.Position = TimeSpan.FromSeconds(8);
        var second = vm.Tracks[1].Track;
        vm.NextCommand.Execute(null);
        t.Equal("vm: Next after 8 s counts a skip", 1, library.Get(second.Id)!.SkipCount);
        t.Equal("vm: Next plays track 3", vm.Tracks[2].Id, player.CurrentTrackId);

        // Queue a song to play next
        var beatles = library.Snapshot().First(x => x.Artist == "The Beatles");
        vm.SelectedRows = new List<object> { new TrackRowViewModel(beatles) };
        vm.PlayNextCommand.Execute(null);
        t.Equal("vm: Play Next puts song first in Up Next", beatles.Id, vm.UpNext.FirstOrDefault()?.Id ?? 0);
        t.True("vm: and pre-loads it", player.NextId == beatles.Id);
        player.Finish();
        t.Equal("vm: queued song plays next", beatles.Id, player.CurrentTrackId);
        player.Finish();
        t.True("vm: end of queue stops", !vm.HasNowPlaying && !vm.IsPlaying);

        // Repeat one
        vm.Repeat = RepeatMode.One;
        vm.PlayAlbumCommand.Execute(vm.CenterAlbum);
        t.Equal("vm: repeat one pre-loads the same song", player.CurrentTrackId, player.NextId);
        vm.Repeat = RepeatMode.Off;
        t.True("vm: repeat off pre-loads the next song", player.NextId != player.CurrentTrackId);
        vm.StopPlayback();

        // Get Info batch edit through the dialog
        vm.CoverFlowIndex = vm.Albums.ToList().FindIndex(a => a.Title == "Abbey Road");
        vm.SelectedRows = vm.Tracks.Cast<object>().ToList();
        t.True("vm: Get Info enabled with a selection", vm.GetInfoCommand.CanExecute(null));
        GetInfoViewModel? shown = null;
        ui.OnGetInfo = info =>
        {
            shown = info;
            info.Genre.Value = "British Rock";
            info.SetStarsCommand.Execute(4);
            return true;
        };
        vm.GetInfoCommand.Execute(null);
        await WaitFor(() => vm.UndoCommand.CanExecute(null)); // the save has finished once it can be undone
        t.True("vm: Get Info title disabled for many songs", shown is not null && !shown.Title.IsEnabled);
        t.True("vm: mixed titles shown as Mixed", shown is not null && shown.Title.IsMixed && shown.Title.Placeholder == "Mixed");
        t.True("vm: untouched mixed field not applied", shown is not null && shown.BuildEdit().Title is null);
        t.True("vm: genre saved to files", library.Snapshot().Where(x => x.Album == "Abbey Road").All(x => TagReader.Read(x.Path).Genre == "British Rock"));
        t.True("vm: rating saved", library.Snapshot().Where(x => x.Album == "Abbey Road").All(x => x.Stars == 4));
        t.True("vm: undo available", vm.UndoCommand.CanExecute(null));
        vm.UndoCommand.Execute(null);
        await WaitFor(() => !vm.UndoCommand.CanExecute(null) && vm.Activity is null);
        t.True("vm: undo restored genre in files", library.Snapshot().Where(x => x.Album == "Abbey Road").All(x => TagReader.Read(x.Path).Genre == "Rock"));
        t.True("vm: no error dialogs", ui.Errors.Count == 0, string.Join(" | ", ui.Errors));

        // Playlists
        ui.PromptAnswer = "Road Trip";
        vm.NewPlaylistFromSelectionCommand.Execute(null);
        await WaitFor(() => vm.SelectedSource?.Name == "Road Trip" && vm.Tracks.Count == 2);
        t.Equal("vm: new playlist from selection", 2, vm.Tracks.Count);
        t.True("vm: playlist listed in sidebar", vm.Playlists.Any(p => p.Name == "Road Trip" && !p.IsSmart));
        t.True("vm: cover flow hidden for playlists", !vm.ShowCoverFlow && !vm.ShowBrowser);
        vm.SelectedSource = vm.Playlists.First(p => p.Name == "Top Rated");
        await WaitFor(() => vm.SourceTitle == "Top Rated");
        vm.DeletePlaylistCommand.Execute(vm.Playlists.First(p => p.Name == "Road Trip"));
        t.True("vm: playlist deleted", vm.Playlists.All(p => p.Name != "Road Trip"));

        // Settings persisted
        vm.Volume = 0.42;
        vm.IsDarkTheme = true;
        vm.Dispose();
        var reloaded = settingsStore.Load();
        t.True("vm: settings saved (volume, theme, view)", Math.Abs(reloaded.Volume - 0.42) < 0.001 && reloaded.Theme == AppTheme.Dark && reloaded.ViewMode == LibraryViewMode.CoverFlow);
        library.Dispose();
    }

    private static void QueueTests(Check t)
    {
        var q = new PlaybackQueue(new Random(3));
        q.Start(new long[] { 1, 2, 3, 4, 5 }, 1, "Album");
        t.Equal("queue: starts at chosen song", 2L, q.Current);
        t.Equal("queue: peek next", 3L, q.PeekNext());
        q.PlayNext(new long[] { 9 });
        t.Equal("queue: Play Next jumps the line", 9L, q.PeekNext());
        t.Equal("queue: move to queued song", 9L, q.MoveNext());
        t.Equal("queue: then back to the album", 3L, q.MoveNext());
        t.Equal("queue: previous returns to queued song", 9L, q.MovePrevious());
        q.Start(new long[] { 1, 2, 3 }, 2, "Album");
        t.Equal("queue: end of list", 0L, q.PeekNext());
        q.Repeat = RepeatMode.All;
        t.Equal("queue: repeat all wraps", 1L, q.PeekNext());
        q.Repeat = RepeatMode.One;
        t.Equal("queue: repeat one repeats", 3L, q.MoveNext());
        t.Equal("queue: Next button still advances on repeat one", 1L, q.MoveNext(userInitiated: true));
        q.Repeat = RepeatMode.Off;

        var ids = Enumerable.Range(1, 50).Select(i => (long)i).ToList();
        q.Start(ids, 10, "Library");
        q.Shuffle = true;
        t.Equal("shuffle: current song stays", 11L, q.Current);
        var upcoming = q.Upcoming(100).Select(x => x.id).ToList();
        t.True("shuffle: every other song once", upcoming.Count == 49 && upcoming.Distinct().Count() == 49 && !upcoming.Contains(11));
        t.True("shuffle: actually shuffled", !upcoming.SequenceEqual(upcoming.OrderBy(x => x)));
        q.Shuffle = false;
        t.Equal("shuffle off: back to list order", 12L, q.PeekNext());

        q.Start(new long[] { 1, 2, 3, 4 }, 0, "A");
        q.MoveUpcoming(2, 0); // 4 to the front
        t.Equal("reorder Up Next", "4,2,3", string.Join(",", q.Upcoming().Select(x => x.id)));
        q.RemoveUpcomingAt(1);
        t.Equal("remove from Up Next", "4,3", string.Join(",", q.Upcoming().Select(x => x.id)));
        q.ClearUpcoming();
        t.Equal("clear Up Next", 0L, q.PeekNext());
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }
}
