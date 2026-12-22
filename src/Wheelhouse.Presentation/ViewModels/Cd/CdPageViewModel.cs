using System.Globalization;
using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>A row of the Format drop-down.</summary>
public sealed record CdFormatOption(RipFormat Format, string Label);

/// <summary>A row of the Accuracy drop-down.</summary>
public sealed record CdAccuracyOption(RipAccuracy Accuracy, string Label, string Description);

/// <summary>A row of the Folders drop-down.</summary>
public sealed record CdFolderLayoutOption(RipFolderLayout Layout, string Label, string Description);

/// <summary>
/// The page of an audio CD: its names and cover (from the CD itself or looked up online, editable), which songs to import,
/// the import settings, and the import with its progress and each song's result. Everything public runs on the UI thread;
/// the look-ups, the drive and the import run in the background and report back through <c>IUiServices.Post</c>.
/// <para>The names on the CD (CD-Text) come first. When they are complete MusicBrainz only adds what a CD doesn't have
/// (cover, year, genre, ids); otherwise its names are used, and the CD's are what is left when it has none.</para>
/// <para>The drive is only open while it is needed (CD-Text, an import, Eject) and closed right after. One import at a time: the
/// page doesn't start another, and the sidebar never has two pages for one drive.</para>
/// </summary>
public sealed class CdPageViewModel : ObservableObject, IDisposable
{
    public const string DefaultName = "Audio CD";
    public const string UnknownAlbum = "Unknown Album";
    public const string UnknownArtist = "Unknown Artist";
    public const string LookingUp = "Looking up the names…";
    public const string GettingCover = "Getting the cover…";
    public const string OfflineNote = "No names could be read from the CD itself, and MusicBrainz didn't answer (it may be busy). Try again, or type them in.";
    public const string CdNote = "The names come from the CD itself.";
    public const string CdPartNote = "Some of the names come from the CD itself. You can type in the rest.";
    public const string CdOfflineNote = " MusicBrainz, which has the cover and year, didn't answer (it may be busy).";
    public const string CdOnlyNote = " MusicBrainz has no cover or year for this album.";
    public const string CdOfferNote = "This CD has names on it. Choose them to use them instead of yours.";
    public const string OtherNamesNote = "These names come from MusicBrainz, not from the CD.";
    public const string NotFoundNote = "MusicBrainz doesn't know this CD. You can type the names in.";
    public const string SeveralNote = "Several releases match this CD. Check that the right one is chosen.";
    public const string DiscOut = "The CD was taken out.";
    public const string Crashed = "Something went wrong, so the import stopped. Songs already imported stay in your library.";

    public static IReadOnlyList<CdFormatOption> AllFormats { get; } =
    [
        new(new RipFormat(RipCodec.Flac), "FLAC (lossless)"),
        new(new RipFormat(RipCodec.Alac), "ALAC (lossless)"),
        .. RipFormat.Bitrates.Select(b => new CdFormatOption(new RipFormat(RipCodec.Aac, b), $"AAC {b} kbps")),
        .. RipFormat.Bitrates.Select(b => new CdFormatOption(new RipFormat(RipCodec.Mp3, b), $"MP3 {b} kbps")),
    ];

    public static IReadOnlyList<CdAccuracyOption> AllAccuracies { get; } =
    [
        new(RipAccuracy.CarefulChecked, "Careful + checked", "Reads everything twice and checks each song with the CUETools Database"),
        new(RipAccuracy.FastChecked, "Fast + checked", "Reads once and checks each song with the CUETools Database"),
        new(RipAccuracy.Fast, "Fast only", "Reads once, without checking"),
    ];

    public static IReadOnlyList<CdFolderLayoutOption> AllFolderLayouts { get; } =
    [
        new(RipFolderLayout.ArtistAlbum, @"Artist \ Album", "A folder for the artist, with a folder for each album in it"),
        new(RipFolderLayout.ArtistDashAlbum, "Artist - Album", "One folder for each album, named after the artist and the album"),
        new(RipFolderLayout.ArtistYearAlbum, @"Artist \ Year - Album", "A folder for the artist, with the year in front of each album's name (if the year is filled in)"),
        new(RipFolderLayout.Album, "Album", "One folder for each album. Different albums with the same name share a folder; songs already there are never overwritten."),
    ];

    private readonly CdImportServices _services;
    private readonly IUiServices _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _pending = [];
    /// <summary>Posted work runs under this, so nothing is applied to a disposed page.</summary>
    private readonly object _applyGate = new();
    private bool _disposed;

    private CancellationTokenSource? _lookupCts;
    private int _lookupVersion;
    private bool _isLookingUp;
    private bool _isGettingCover;
    private string? _lookupNote;
    private bool _canLookUpAgain;
    /// <summary>The page itself is filling in names (not the person typing).</summary>
    private bool _filling;
    /// <summary>The person typed something: a look-up that answers later doesn't write over it.</summary>
    private bool _edited;
    /// <summary>The names on the CD, once they have been read (they aren't read again).</summary>
    private ReleaseChoice? _cdNames;
    /// <summary>The CD's own names are in use and MusicBrainz is still being asked for the cover and year.</summary>
    private bool _askingForDetails;

    private string _albumArtist = "";
    private string _album = "";
    private string _yearText = "";
    private string _genre = "";
    private bool _compilation;
    private byte[]? _cover;
    /// <summary>The person chose the cover ("Look Up Cover…"): it stays, whichever release is chosen.</summary>
    private bool _coverChosen;
    private IReadOnlyList<ReleaseChoice> _releases = [];
    private ReleaseChoice? _selectedRelease;

    private bool _isDiscOut;
    private bool _isEjecting;
    private string? _ejectProblem;
    private CancellationTokenSource? _importCts;
    private bool _isImporting;
    private string? _importFolder;
    private bool _isStopping;
    private bool _isFinishing;
    private int _lastSong;
    private string _progressStep = "";
    private string? _progressSong;
    private double _progressValue;
    private bool _progressIsIndeterminate;
    private string? _resultText;
    private bool _resultIsProblem;

    public CdPageViewModel(CdSeen cd, CdImportServices services)
    {
        (Drive, Toc) = (cd.Drive, cd.Toc);
        _services = services;
        _ui = services.Ui;
        Songs = cd.Toc.AudioTracks.Select(t => new CdSongRowViewModel(t.Number, cd.Toc.LengthSectors(t.Number))).ToList();
        foreach (var song in Songs) song.PropertyChanged += OnSongChanged;
        var sectors = cd.Toc.AudioTracks.Sum(t => (long)cd.Toc.LengthSectors(t.Number));
        var minutes = Math.Max(1, (int)Math.Round(sectors / 75.0 / 60));
        DetailLine = $"{Count(Songs.Count, "song")}, {Count(minutes, "minute")} · Drive {cd.Drive.TrimEnd('\\')}";
        ImportCommand = new RelayCommand(Import, () => CanImport);
        StopCommand = new RelayCommand(Stop, () => IsImporting && !IsStopping);
        EjectCommand = new RelayCommand(Eject, () => CanEject);
        ChangeFolderCommand = new RelayCommand(ChangeFolder, () => IsEditable);
        LookUpAgainCommand = new RelayCommand(() => _ = LoadAsync(), () => CanLookUpAgain && IsEditable);
        LookUpCoverCommand = new RelayCommand(LookUpCover, () => CanLookUpCover);
    }

    /// <summary>For the CD's player page.</summary>
    internal CdImportServices Services => _services;

    /// <summary>The drive's root, "D:\".</summary>
    public string Drive { get; }
    public CdToc Toc { get; }
    public IReadOnlyList<CdSongRowViewModel> Songs { get; }
    /// <summary>"12 songs, 48 minutes · Drive D:"</summary>
    public string DetailLine { get; }

    public RelayCommand ImportCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand EjectCommand { get; }
    public RelayCommand ChangeFolderCommand { get; }
    public RelayCommand LookUpAgainCommand { get; }
    public RelayCommand LookUpCoverCommand { get; }

    /// <summary>The person ejected the CD from the page, or the import did.</summary>
    public event EventHandler? Ejected;

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    // ---------- Background jobs ----------

    /// <summary>Runs <paramref name="apply"/> on the UI thread, unless the page has been closed by then.</summary>
    private void Post(Action apply) => _ui.Post(() =>
    {
        lock (_applyGate) if (!_disposed) apply();
    });

    /// <summary>As <see cref="Post"/>; completes once it ran.</summary>
    private Task PostAsync(Action apply)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try { lock (_applyGate) if (!_disposed) apply(); }
            finally { done.TrySetResult(); }
        });
        return done.Task;
    }

    private Task Track(Task task)
    {
        lock (_pending)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
        return task;
    }

    /// <summary>Waits until no background job is running (jobs started by finished jobs included).</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                tasks = [.. _pending];
            }
            if (tasks.Length == 0) return;
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (Exception) { /* a failed job has nothing left to wait for */ }
        }
    }

    private void Report(string what, Exception e)
    {
        try { _services.OnError?.Invoke(what, e); }
        catch (Exception) { /* logging must not break the page */ }
    }

    // ---------- Names and cover ----------

    /// <summary>The names are being looked up.</summary>
    public bool IsLookingUp { get => _isLookingUp; private set { if (Set(ref _isLookingUp, value)) ImportMayHaveChanged(); OnPropertyChanged(nameof(Name)); } }
    public bool IsGettingCover { get => _isGettingCover; private set { if (Set(ref _isGettingCover, value)) ImportMayHaveChanged(); } }

    /// <summary>What the look-up came to, when there is something to say.</summary>
    public string? LookupNote { get => _lookupNote; private set => Set(ref _lookupNote, value); }

    /// <summary>The last look-up got no answer.</summary>
    public bool CanLookUpAgain { get => _canLookUpAgain; private set { if (Set(ref _canLookUpAgain, value)) LookUpAgainCommand.RaiseCanExecuteChanged(); } }

    /// <summary>The sidebar's name for this CD: the album, or "Audio CD" while that isn't known.</summary>
    public string Name => IsLookingUp || string.IsNullOrWhiteSpace(Album) || Album == UnknownAlbum ? DefaultName : Album.Trim();

    public string AlbumArtist
    {
        get => _albumArtist;
        set
        {
            var before = _albumArtist;
            if (!Edit(ref _albumArtist, value ?? "", nameof(AlbumArtist))) return;
            // Songs that had the album's artist follow it, so that on an unknown CD the artist is typed only once.
            if (_filling) return;
            foreach (var song in Songs) if (song.Artist == before) song.Artist = _albumArtist;
        }
    }

    public string Album
    {
        get => _album;
        set { if (Edit(ref _album, value ?? "", nameof(Album))) OnPropertyChanged(nameof(Name)); }
    }

    /// <summary>The year as typed; anything that isn't a year is imported as "no year".</summary>
    public string YearText { get => _yearText; set => Edit(ref _yearText, value ?? "", nameof(YearText)); }
    public string Genre { get => _genre; set => Edit(ref _genre, value ?? "", nameof(Genre)); }
    public bool Compilation { get => _compilation; set => Edit(ref _compilation, value, nameof(Compilation)); }

    internal int Year => int.TryParse(YearText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y is >= 1000 and <= 9999 ? y : 0;

    private bool Edit<T>(ref T field, T value, string name)
    {
        if (!Set(ref field, value, name)) return false;
        if (_filling) return true;
        _edited = true;
        OnPropertyChanged(nameof(ExamplePath));
        return true;
    }

    private void OnSongChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CdSongRowViewModel.IsTicked))
        {
            OnPropertyChanged(nameof(AllTicked));
            OnPropertyChanged(nameof(ExamplePath));
            ImportMayHaveChanged();
        }
        else if (!_filling && e.PropertyName is nameof(CdSongRowViewModel.Title) or nameof(CdSongRowViewModel.Artist))
        {
            _edited = true;
            OnPropertyChanged(nameof(ExamplePath));
        }
    }

    /// <summary>The front cover (JPEG or PNG), or null.</summary>
    public byte[]? Cover { get => _cover; private set => Set(ref _cover, value); }

    /// <summary>The releases that match the CD.</summary>
    public IReadOnlyList<ReleaseChoice> Releases
    {
        get => _releases;
        private set { if (Set(ref _releases, value)) OnPropertyChanged(nameof(ShowReleases)); }
    }

    /// <summary>"Choose release…" shows: several match, or one does but the names typed meanwhile were kept.</summary>
    public bool ShowReleases => Releases.Count > 1 || (Releases.Count == 1 && SelectedRelease is null);

    /// <summary>Picking a release fills in its names (over anything typed) and gets its cover.</summary>
    public ReleaseChoice? SelectedRelease
    {
        get => _selectedRelease;
        set
        {
            if (value is null || !IsEditable || ReferenceEquals(value, _selectedRelease)) return;
            _selectedRelease = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowReleases));
            if (value.FromCd) LookupNote = NoteFor(value);
            else if (Releases.Any(r => r.FromCd)) LookupNote = OtherNamesNote;
            else if (!ShowReleases) LookupNote = null;   // "Choose it…" has been done
            Fill(value);
            _edited = false;
            GetCoverOf(value);
        }
    }

    /// <summary>What to say about the CD's own names.</summary>
    private string NoteFor(ReleaseChoice names) => (CdNames.IsComplete(names) ? CdNote : CdPartNote)
        + (_askingForDetails || names.ReleaseId.Length > 0 ? "" : CanLookUpAgain ? CdOfflineNote : CdOnlyNote);

    /// <summary>Right-click on the cover: look for covers by artist and album, and choose one.</summary>
    public bool CanLookUpCover => IsEditable && !IsLookingUp && !IsGettingCover;

    private void LookUpCover()
    {
        if (!CanLookUpCover) return;
        var question = new CoverQuestion(AlbumArtist == UnknownArtist ? "" : AlbumArtist.Trim(), Album == UnknownAlbum ? "" : Album.Trim(),
            // Only while the page still shows that album.
            SelectedRelease is { } release && release.Album == Album ? release.ReleaseGroupId : null);
        using var lookup = new CoverLookupViewModel(_services.CoverSearch, _ui, question, Report);
        _ = lookup.SearchAsync();
        if (!_ui.ShowCoverLookup(lookup) || lookup.Selected is not { } chosen || !IsEditable) return;
        _coverChosen = true;
        Cover = chosen.Picture;
    }

    private void GetCoverOf(ReleaseChoice release)
    {
        if (_askingForDetails) return;   // the answer brings it; asking now would cancel that
        if (_coverChosen)
        {
            IsGettingCover = false;
            return;
        }
        if (release.ReleaseId.Length > 0)
        {
            _ = GetCoverAsync(release);
            return;
        }
        NewLookup(out _);   // gives up another release's
        Cover = null;
        IsGettingCover = false;
    }

    /// <summary>Gets the names (from the CD, else looked up) and the cover in the background. Called when the CD appears,
    /// and by "Try again".</summary>
    public Task LoadAsync()
    {
        var ct = NewLookup(out var version);
        var names = _cdNames;
        // "Try again" with the CD's names in use is only about the cover and year; those names stay.
        _askingForDetails = names is not null && CdNames.IsComplete(names);
        IsGettingCover = _askingForDetails;
        IsLookingUp = !_askingForDetails;
        (LookupNote, CanLookUpAgain) = (null, false);
        // Without names the boxes say so, and can be typed over while the look-up runs.
        if (!_edited && SelectedRelease is null) Fill(null);
        return Track(Task.Run(async () =>
        {
            if (names is null && CdNames.From(ReadCdText(), Toc) is { } read)
            {
                names = read;
                await PostAsync(() => { if (version == _lookupVersion) ApplyCdNames(read); }).ConfigureAwait(false);
            }
            ReleaseLookupResult result;
            try { result = await _services.Releases.LookupAsync(Toc, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception e)   // anything unforeseen must not leave the page "looking up" forever
            {
                Report("Looking up a CD's names failed", e);
                result = ReleaseLookupResult.Unavailable;
            }
            await PostAsync(() =>
            {
                if (version != _lookupVersion) return;
                if (names is not null && (CdNames.IsComplete(names) || result.Releases.Count == 0)) ApplyDetails(names, result);
                else ApplyLookup(result);
            }).ConfigureAwait(false);
        }));
    }

    /// <summary>The names on the CD, or null: none, or the drive can't read them (or anything else just now; an import says
    /// what is wrong with a drive).</summary>
    private CdText? ReadCdText()
    {
        ICdDrive? drive = null;
        try
        {
            drive = _services.OpenDrive(Drive);
            return drive.ReadToc().IsSameDisc(Toc) ? drive.ReadCdText() : null;
        }
        catch (Exception e) when (e is CdReadException or ArgumentException) { return null; }
        catch (Exception e)
        {
            Report("Reading the names on a CD failed", e);
            return null;
        }
        finally { Close(drive); }
    }

    /// <summary>The CD has names on it. Complete ones are used at once; others only when MusicBrainz has none.</summary>
    private void ApplyCdNames(ReleaseChoice names)
    {
        _cdNames = names;
        if (!CdNames.IsComplete(names)) return;
        _askingForDetails = true;
        IsGettingCover = true;   // before IsLookingUp: Import waits for both
        Releases = [names];
        if (_edited) LookupNote = CdOfferNote;
        else SelectedRelease = names;
        IsLookingUp = false;
    }

    /// <summary>MusicBrainz's answer when the CD's own names are used: the cover, year, genre and ids, if it has the album.</summary>
    private void ApplyDetails(ReleaseChoice names, ReleaseLookupResult result)
    {
        _askingForDetails = false;
        CanLookUpAgain = result.Releases.Count == 0 && result.Offline;
        var choice = CdNames.Match(names, result.Releases) is { } match ? CdNames.WithDetails(names, match) : names;
        if (SelectedRelease is { FromCd: true })
        {
            // Already in the boxes, and perhaps edited since: only what was missing is added.
            // Nothing is chosen while the list changes: a WPF drop-down that had its choice before its list shows a blank.
            _selectedRelease = null;
            OnPropertyChanged(nameof(SelectedRelease));
            Releases = [choice, .. result.Releases];
            _selectedRelease = choice;
            OnPropertyChanged(nameof(SelectedRelease));
            OnPropertyChanged(nameof(ShowReleases));
            FillDetails(choice);
            LookupNote = NoteFor(choice);
            GetCoverOf(choice);
        }
        else
        {
            Releases = [choice, .. result.Releases];
            if (_edited)
            {
                LookupNote = CdOfferNote;
                IsGettingCover = false;
            }
            else SelectedRelease = choice;
        }
        IsLookingUp = false;
    }

    private void FillDetails(ReleaseChoice release)
    {
        _filling = true;
        try
        {
            if (string.IsNullOrWhiteSpace(YearText) && release.Year > 0) YearText = release.Year.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(Genre)) Genre = release.Genre;
            if (!_edited) Compilation = release.Compilation;
        }
        finally { _filling = false; }
        OnPropertyChanged(nameof(ExamplePath));
    }

    private CancellationToken NewLookup(out int version)
    {
        _lookupCts?.Cancel();
        _lookupCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        version = ++_lookupVersion;
        return _lookupCts.Token;
    }

    private void ApplyLookup(ReleaseLookupResult result)
    {
        Releases = result.Releases;
        if (result.Releases.Count > 0 && !_edited) SelectedRelease = result.Releases[0];
        LookupNote = result.Releases.Count > 1 || ShowReleases ? SeveralNoteFor(result.Releases.Count)
            : result.Releases.Count == 1 ? null
            : result.Offline ? OfflineNote : NotFoundNote;
        CanLookUpAgain = result.Releases.Count == 0 && result.Offline;
        IsLookingUp = false;
    }

    private static string SeveralNoteFor(int count) => count > 1 ? SeveralNote : "A release matches this CD. Choose it to use its names instead of yours.";

    /// <summary>Fills the header and the songs from a release (null = the names of an unknown CD).</summary>
    private void Fill(ReleaseChoice? release)
    {
        _filling = true;
        try
        {
            Album = release?.Album is { Length: > 0 } album ? album : UnknownAlbum;
            AlbumArtist = release?.AlbumArtist is { Length: > 0 } albumArtist ? albumArtist : UnknownArtist;
            YearText = release is { Year: > 0 } ? release.Year.ToString(CultureInfo.InvariantCulture) : "";
            Genre = release?.Genre ?? "";
            Compilation = release?.Compilation ?? false;
            foreach (var song in Songs)
            {
                var track = release?.TrackFor(song.Number);
                song.Title = track?.Title is { Length: > 0 } title ? title : song.DefaultTitle;
                song.Artist = track?.Artist is { Length: > 0 } artist ? artist : AlbumArtist;
            }
        }
        finally { _filling = false; }
        OnPropertyChanged(nameof(ExamplePath));
    }

    private Task GetCoverAsync(ReleaseChoice release)
    {
        var ct = NewLookup(out var version);
        Cover = null;
        IsGettingCover = true;
        return Track(Task.Run(async () =>
        {
            byte[]? cover = null;
            try { cover = await _services.Covers.FrontCoverAsync(release.ReleaseId, ct, release.ReleaseGroupId).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Report("Getting a CD's cover failed", e); }
            await PostAsync(() =>
            {
                if (version != _lookupVersion) return;
                Cover = cover;
                IsGettingCover = false;
            }).ConfigureAwait(false);
        }));
    }

    // ---------- Songs and settings ----------

    /// <summary>The tick box in the list's heading: all, none, or (null) some.</summary>
    public bool? AllTicked
    {
        get => Songs.All(s => s.IsTicked) ? true : Songs.Any(s => s.IsTicked) ? null : false;
        set
        {
            if (!IsEditable) return;
            foreach (var song in Songs) song.IsTicked = value ?? true;
        }
    }

    public IReadOnlyList<CdFormatOption> Formats => AllFormats;
    public CdFormatOption? SelectedFormat
    {
        get => AllFormats.First(o => o.Format == RipSettings.Format(_services.Settings));
        set
        {
            if (value is null || value == SelectedFormat) return;
            RipSettings.SetFormat(_services.Settings, value.Format);
            Saved(nameof(SelectedFormat));
        }
    }

    public IReadOnlyList<CdAccuracyOption> Accuracies => AllAccuracies;
    public CdAccuracyOption? SelectedAccuracy
    {
        get => AllAccuracies.First(o => o.Accuracy == RipSettings.Accuracy(_services.Settings));
        set
        {
            if (value is null || value == SelectedAccuracy) return;
            _services.Settings.RipAccuracy = value.Accuracy;
            Saved(nameof(SelectedAccuracy));
        }
    }

    public bool EjectWhenDone
    {
        get => RipSettings.EjectWhenDone(_services.Settings);
        set
        {
            if (value == EjectWhenDone) return;
            _services.Settings.RipEjectWhenDone = value;
            Saved(nameof(EjectWhenDone));
        }
    }

    public bool AddToIpod
    {
        get => RipSettings.AddToIpod(_services.Settings);
        set
        {
            if (value == AddToIpod) return;
            _services.Settings.RipAddToIpod = value;
            Saved(nameof(AddToIpod));
        }
    }

    /// <summary>Where the songs go, or null when no folder is known yet. During an import, the folder it uses, even if the
    /// watched folders change meanwhile.</summary>
    public string? Folder => IsImporting ? _importFolder : RipSettings.Folder(_services.Settings, _services.WatchFolders());
    public string FolderText => Folder ?? "no folder chosen yet";

    public IReadOnlyList<CdFolderLayoutOption> FolderLayouts => AllFolderLayouts;
    public CdFolderLayoutOption? SelectedFolderLayout
    {
        get => AllFolderLayouts.First(o => o.Layout == RipSettings.FolderLayout(_services.Settings));
        set
        {
            if (value is null || value == SelectedFolderLayout) return;
            _services.Settings.RipFolderLayout = value.Layout;
            Saved(nameof(SelectedFolderLayout));
        }
    }

    /// <summary>Where the first song that would be imported goes, inside <see cref="Folder"/>, for example
    /// <c>Artist - Album\01 Title.flac</c>; named exactly as the import does it. Null when the folder is too deep for it
    /// (the import says so). Never looks at the disk, so an existing file's " (2)" isn't in it.</summary>
    public string? ExamplePath
    {
        get
        {
            if ((Songs.FirstOrDefault(s => s.IsTicked) ?? Songs.FirstOrDefault()) is not { } row) return null;
            var info = CdRipper.FileInfoFor(new RipSong(row.Number, row.Title, row.Artist), AlbumArtist, Album, Year, Compilation,
                SelectedRelease?.DiscNumber ?? 0, SelectedRelease?.DiscCount ?? 0);
            return RipNaming.PathInside(Folder ?? "", info, RipSettings.Format(_services.Settings), RipSettings.FolderLayout(_services.Settings));
        }
    }

    private void ChangeFolder()
    {
        if ((_services.PickFolder ?? _ui.PickFolder)("Choose the folder to import CDs into") is not { Length: > 0 } folder) return;
        _services.Settings.RipFolder = folder;
        Saved(nameof(Folder));
    }

    private void Saved(string name)
    {
        _services.SaveSettings();
        OnPropertyChanged(name);
        if (name == nameof(Folder)) OnPropertyChanged(nameof(FolderText));
        if (name is nameof(Folder) or nameof(SelectedFolderLayout) or nameof(SelectedFormat)) OnPropertyChanged(nameof(ExamplePath));
        ImportMayHaveChanged();
    }

    /// <summary>Something else may have changed the settings: the page comes into view (another CD's page did), or the
    /// watched folders changed while it is open.</summary>
    internal void RefreshSettings()
    {
        foreach (var name in new[] { nameof(SelectedFormat), nameof(SelectedAccuracy), nameof(EjectWhenDone), nameof(AddToIpod), nameof(Folder), nameof(FolderText),
            nameof(SelectedFolderLayout), nameof(ExamplePath) })
            OnPropertyChanged(name);
        ImportMayHaveChanged();
    }

    // ---------- Import ----------

    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (!Set(ref _isImporting, value)) return;
            OnPropertyChanged(nameof(IsEditable));
            ImportMayHaveChanged();
            StopCommand.RaiseCanExecuteChanged();
            ChangeFolderCommand.RaiseCanExecuteChanged();
            LookUpAgainCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The names, ticks and settings can be changed (not while an import uses them).</summary>
    public bool IsEditable => !IsImporting;

    /// <summary>Stop was pressed; songs already read may still be finishing.</summary>
    public bool IsStopping { get => _isStopping; private set { if (Set(ref _isStopping, value)) StopCommand.RaiseCanExecuteChanged(); } }

    /// <summary>Nothing more is being read, but songs that were read are still being converted ("Finishing…").</summary>
    public bool IsFinishing { get => _isFinishing; private set => Set(ref _isFinishing, value); }

    public string ProgressStep { get => _progressStep; private set => Set(ref _progressStep, value); }
    public string? ProgressSong { get => _progressSong; private set => Set(ref _progressSong, value); }
    /// <summary>The whole import's progress (0 → 1), over all the ticked songs.</summary>
    public double ProgressValue { get => _progressValue; private set => Set(ref _progressValue, value); }
    public bool ProgressIsIndeterminate { get => _progressIsIndeterminate; private set => Set(ref _progressIsIndeterminate, value); }

    /// <summary>What the last import (or Eject) came to; null when there is nothing to say.</summary>
    public string? ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public bool ResultIsProblem { get => _resultIsProblem; private set => Set(ref _resultIsProblem, value); }

    /// <summary>An import ran: the Status column says how each song went.</summary>
    public bool HasResults { get; private set; }

    /// <summary>The CD is no longer in the drive; the page is only still there to show how the songs went.</summary>
    public bool IsDiscOut { get => _isDiscOut; internal set { if (Set(ref _isDiscOut, value)) ImportMayHaveChanged(); } }

    /// <summary>Why Import can't be used now, or null. Shown as its tooltip; see also <see cref="ImportProblem"/>.</summary>
    public string? ImportOffReason =>
        !_services.Ripper.CanConvert ? CdRipper.ConverterMissing
        : IsImporting ? "The CD is being imported."
        : IsDiscOut ? DiscOut
        : IsEjecting ? "The CD is being ejected."
        : IsLookingUp ? LookingUp
        : IsGettingCover ? GettingCover
        : !Songs.Any(s => s.IsTicked) ? "No songs are ticked."
        : Folder is null ? "Choose a folder to import into."
        : null;

    /// <summary>A reason that the person should read without hovering: no converter, or no folder to import into.</summary>
    public string? ImportProblem => !_services.Ripper.CanConvert ? CdRipper.ConverterMissing
        : Folder is null ? "Choose a folder to import into with Change…" : null;

    public bool CanImport => ImportOffReason is null;

    private void ImportMayHaveChanged()
    {
        OnPropertyChanged(nameof(ImportOffReason));
        OnPropertyChanged(nameof(ImportProblem));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanEject));
        ImportCommand.RaiseCanExecuteChanged();
        EjectCommand.RaiseCanExecuteChanged();
        LookUpCoverCommand.RaiseCanExecuteChanged();   // it waits for the same look-ups
    }

    private void Import()
    {
        if (!CanImport) return;
        var s = _services.Settings;
        // A copy: the drive says what it is in the background, while this page or another may save a new offset.
        var offsets = new AppSettings { DriveOffsets = s.DriveOffsets is { } map ? new(map) : null };
        var discId = DiscIds.MusicBrainz(Toc);
        // Everything is taken now, as the page shows it.
        var (songs, albumArtist, album, year, genre, compilation, cover, release) =
            (Songs.Where(x => x.IsTicked).Select(x => new RipSong(x.Number, x.Title, x.Artist)).ToList(), AlbumArtist, Album, Year, Genre, Compilation, Cover, SelectedRelease);
        var (format, accuracy, folder, layout, eject, addToIpod) = (RipSettings.Format(s), RipSettings.Accuracy(s), Folder!, RipSettings.FolderLayout(s), EjectWhenDone, AddToIpod);
        IReadOnlyDictionary<int, string>? overwrite = null;
        RipRequest Request(ICdDrive drive) => new(drive, Toc, songs, albumArtist, album, year, genre, compilation, release?.DiscNumber ?? 0, release?.DiscCount ?? 0,
            cover, release, format, accuracy, folder, eject, addToIpod, RipSettings.OffsetFor(offsets, drive.Identity),
            // On a background thread; the settings belong to the UI thread. Also when the page is closing meanwhile.
            (driveKey, offset) => _ui.Post(() =>
            {
                RipSettings.OffsetFound(s, driveKey, offset, discId);
                _services.SaveSettings();
            }), layout, overwrite);

        (IsStopping, IsFinishing) = (false, false);
        (ProgressStep, ProgressSong, ProgressValue, ProgressIsIndeterminate) = ("Looking in the folder…", null, 0, true);
        _importCts = new CancellationTokenSource();
        var ct = _importCts.Token;
        _importFolder = folder;
        IsImporting = true;
        var toFind = songs.Select(x => new SongToFind(x.Number,
            CdRipper.FileInfoFor(x, albumArtist, album, year, compilation, release?.DiscNumber ?? 0, release?.DiscCount ?? 0),
            Toc.LengthSectors(x.Number) * 1000L / 75)).ToList();
        Track(Task.Run(async () =>
        {
            IReadOnlyList<ExistingSong> found = [];
            try { found = ExistingSongs.Find(folder, toFind, format, layout, ct); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Report("Looking for songs already in the folder failed", e); }   // nothing is overwritten without asking
            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Not through Post: the question may stay open for long, and nothing should wait for it.
            _ui.Post(() =>
            {
                try { Start(found); }
                finally { answered.TrySetResult(); }
            });
            await answered.Task.ConfigureAwait(false);
        }));

        void Start(IReadOnlyList<ExistingSong> found)
        {
            if (_disposed) return;
            if (!ct.IsCancellationRequested && ExistingSongs.Ask(found, songs.Count, format) is { } question)
            {
                var answer = _ui.AskAboutExistingSongs(question);
                if (_disposed) return;
                if (answer == ExistingSongsAnswer.Cancel)
                {
                    NotStarted();
                    return;
                }
                overwrite = ExistingSongs.ToOverwrite(found);
                if (answer == ExistingSongsAnswer.OnlyTheOthers)
                {
                    songs.RemoveAll(x => overwrite.ContainsKey(x.Number));
                    foreach (var song in Songs) if (overwrite.ContainsKey(song.Number)) song.IsTicked = false;
                    overwrite = null;
                }
            }
            if (ct.IsCancellationRequested)   // Stop, before anything was read
            {
                NotStarted();
                return;
            }
            _lastSong = songs[^1].Number;
            foreach (var song in Songs) song.Reset();
            (ResultText, ResultIsProblem, EjectProblem) = (null, false, null);
            ProgressStep = "Opening the CD…";
            DriveNeeded?.Invoke(this, EventArgs.Empty);
            Track(Task.Run(() => RunImportAsync(Request, ct)));
        }
    }

    /// <summary>The import was called off before it began: the page is as it was.</summary>
    private void NotStarted()
    {
        (IsStopping, IsFinishing, ProgressSong, ProgressIsIndeterminate) = (false, false, null, false);
        _importCts?.Dispose();
        _importCts = null;
        IsImporting = false;
        RefreshSettings();
    }

    private async Task RunImportAsync(Func<ICdDrive, RipRequest> request, CancellationToken ct)
    {
        RipResult? result = null;
        string? driveKey = null;
        ICdDrive? drive = null;
        var hold = _services.Playback.Hold(Drive, out var free);
        try
        {
            await free.WaitAsync(ct).ConfigureAwait(false);   // Stop needn't wait for a drive that is slow to let go
            drive = _services.OpenDrive(Drive);
            driveKey = drive.Identity.Key;
            result = await _services.Ripper.RunAsync(request(drive), new Updates(this), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (drive is null) { result = new RipResult([], true, null); }
        // It couldn't be opened: what Windows said ("access denied" isn't "not connected").
        catch (Exception e) when (drive is null && e is CdReadException or ArgumentException) { result = RipResult.Refuse(Sentence(e.Message)); }
        catch (Exception e) { Report("Importing a CD failed", e); }   // the songs already imported stay
        finally
        {
            Close(drive);
            hold.Dispose();
        }
        await PostAsync(() => EndImport(result, driveKey)).ConfigureAwait(false);
    }

    private void Close(ICdDrive? drive)
    {
        try { (drive as IDisposable)?.Dispose(); }
        catch (Exception e) { Report("Closing the CD drive failed", e); }
    }

    private static string Sentence(string text) => text.TrimEnd('.', ' ') + ".";

    /// <summary>The importer reports on its own threads.</summary>
    private sealed class Updates(CdPageViewModel page) : IProgress<RipUpdate>
    {
        public void Report(RipUpdate value) => page.Post(() => page.Apply(value));
    }

    private void Apply(RipUpdate update)
    {
        if (!IsImporting) return;
        Songs.FirstOrDefault(s => s.Number == update.Track)?.Apply(update);
        ProgressIsIndeterminate = false;
        ProgressValue = update.Fraction;
        // The last song has been read: what is left is converting, which can take a while if songs waited for the offset.
        if (update.Track == _lastSong && (update.Step != RipSteps.Reading || update.SongFraction >= 1)) Finishing();
        else if (update.Step == RipSteps.Reading && !IsFinishing)
        {
            var ticked = Songs.Where(s => s.IsTicked).ToList();
            var song = ticked.FirstOrDefault(s => s.Number == update.Track);
            ProgressStep = $"Reading song {(song is null ? 1 : ticked.IndexOf(song) + 1)} of {ticked.Count}";
            ProgressSong = song?.Title;
        }
    }

    private void Finishing()
    {
        IsFinishing = true;
        ProgressStep = "Finishing…";
        ProgressSong = "Songs that were already read are still being converted.";
    }

    private void Stop()
    {
        if (!IsImporting || IsStopping) return;
        IsStopping = true;
        Finishing();
        _importCts?.Cancel();
    }

    private void EndImport(RipResult? result, string? driveKey)
    {
        // In the result too, in case a report didn't make it.
        if (result is not null) foreach (var r in result.Tracks) Songs.FirstOrDefault(s => s.Number == r.Number)?.Finish(r);
        HasResults = true;
        foreach (var song in Songs) song.NotImported();
        var asked = Songs.Count(s => s.IsTicked);
        // An imported song loses its tick, so that Import after a Stop carries on instead of importing it twice.
        var imported = result?.Tracks.Where(r => r.LibraryId is not null).Select(r => r.Number).ToHashSet() ?? [];
        foreach (var song in Songs) if (imported.Contains(song.Number)) song.IsTicked = false;

        if (result is { SavedOffsetFits: true } && driveKey is not null && _services.Settings.DriveOffsetDoubts?.ContainsKey(driveKey) == true)
        {
            RipSettings.OffsetConfirmed(_services.Settings, driveKey);
            _services.SaveSettings();
        }
        (ResultText, ResultIsProblem) = result is null ? (Crashed, true) : Describe(result, asked);
        (IsStopping, IsFinishing, ProgressSong, ProgressIsIndeterminate) = (false, false, null, false);
        _importCts?.Dispose();
        _importCts = null;
        IsImporting = false;
        RefreshSettings();   // the watched folders may have changed during the import
        if (result is { Ejected: true }) Ejected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The line under the header after an import.</summary>
    internal static (string Text, bool IsProblem) Describe(RipResult result, int asked)
    {
        if (result.Refused) return (result.Message ?? "Nothing was imported.", true);
        var imported = result.Tracks.Count(r => r.LibraryId is not null);
        var failed = result.Tracks.Count(r => r.LibraryId is null);
        var doubtful = result.Tracks.Count(r => r.LibraryId is not null && r.Status.Kind == RipStatusKind.CouldNotReadCleanly);
        var parts = new List<string>();
        if (result.Message is not null) parts.Add(result.Message);
        else if (result.Stopped) parts.Add("Stopped.");
        parts.Add(imported == asked ? $"{Count(imported, "song")} imported." : $"{imported} of {Count(asked, "song")} imported.");
        if (failed > 0) parts.Add($"{Count(failed, "song")} couldn't be imported (see Status).");
        if (doubtful > 0) parts.Add($"{Count(doubtful, "song")} couldn't be read cleanly (see Status).");
        if (result.FoundOffset is { } offset) parts.Add($"This disc showed the CD drive's read offset: {offset.ToString("+0;-0;0", CultureInfo.InvariantCulture)}.");
        if (result.IpodsUpdated > 0) parts.Add($"The album goes to your {(result.IpodsUpdated == 1 ? "iPod" : "iPods")} on the next sync.");
        if (result.Ejected) parts.Add("You can take the CD out.");
        return (string.Join(" ", parts), result.Message is not null || failed > 0);
    }

    // ---------- Eject ----------

    public bool IsEjecting { get => _isEjecting; private set { if (Set(ref _isEjecting, value)) ImportMayHaveChanged(); } }

    /// <summary>Why the last Eject failed; null otherwise. Also in <see cref="ResultText"/>.</summary>
    public string? EjectProblem { get => _ejectProblem; private set => Set(ref _ejectProblem, value); }

    /// <summary>The drive is about to be used for an import or Eject: playback must let go of the CD.</summary>
    internal event EventHandler? DriveNeeded;

    public bool CanEject => !IsImporting && !IsEjecting && !IsDiscOut;

    private void Eject()
    {
        if (!CanEject) return;
        IsEjecting = true;
        EjectProblem = null;
        DriveNeeded?.Invoke(this, EventArgs.Empty);
        if (!HasResults) (ResultText, ResultIsProblem) = (null, false);
        Track(Task.Run(async () =>
        {
            string? problem = null;
            ICdDrive? drive = null;
            var hold = _services.Playback.Hold(Drive, out var free);
            try
            {
                await free.ConfigureAwait(false);
                drive = _services.OpenDrive(Drive);
                drive.Eject();
            }
            catch (Exception e) when (e is CdReadException or ArgumentException) { problem = Sentence(e.Message); }
            catch (Exception e)
            {
                Report("Ejecting a CD failed", e);
                problem = "The CD couldn't be ejected.";
            }
            finally
            {
                Close(drive);
                hold.Dispose();
            }
            await PostAsync(() =>
            {
                IsEjecting = false;
                if (problem is not null) (ResultText, ResultIsProblem, EjectProblem) = (problem, true, problem);
                else Ejected?.Invoke(this, EventArgs.Empty);
            }).ConfigureAwait(false);
        }));
    }

    /// <summary>The CD has gone. An import still running stops by itself (closing the app asks and waits first).</summary>
    public void Dispose()
    {
        lock (_applyGate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _cts.Cancel();
        _importCts?.Cancel();
        foreach (var song in Songs) song.PropertyChanged -= OnSongChanged;
    }
}
