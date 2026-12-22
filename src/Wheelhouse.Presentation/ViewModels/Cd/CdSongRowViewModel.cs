using Wheelhouse.Cd;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Mvvm;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>How a song's Status is coloured.</summary>
public enum CdRowTone
{
    Plain,
    /// <summary>The CUETools Database confirms the copy.</summary>
    Good,
    /// <summary>Imported, but it couldn't be read cleanly.</summary>
    Warning,
    /// <summary>It couldn't be imported.</summary>
    Bad,
}

/// <summary>One song of the CD page's list: the tick, its number, its (editable) name and artist, its length, and the
/// Status / progress column.</summary>
public sealed class CdSongRowViewModel : ObservableObject
{
    private bool _isTicked = true;
    private string _title;
    private string _artist = "";
    private string _statusText = "";
    private CdRowTone _tone;
    private bool _isReading;
    private double _progress;
    private bool _isFinished;

    public CdSongRowViewModel(int number, int sectors)
    {
        Number = number;
        _title = DefaultTitle;
        var seconds = (int)Math.Round(sectors * (double)CdAudio.SamplesPerSector / 44100);
        Time = $"{seconds / 60}:{seconds % 60:00}";
    }

    public int Number { get; }
    public string Time { get; }

    /// <summary>The name when the look-up has none (the same as the importer gives a blank one).</summary>
    internal string DefaultTitle => $"Track {Number:00}";

    /// <summary>Import this song.</summary>
    public bool IsTicked { get => _isTicked; set => Set(ref _isTicked, value); }
    public string Title { get => _title; set => Set(ref _title, value ?? ""); }
    public string Artist { get => _artist; set => Set(ref _artist, value ?? ""); }

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public CdRowTone Tone { get => _tone; private set => Set(ref _tone, value); }
    /// <summary>The song is being read: the progress bar shows <see cref="Progress"/>.</summary>
    public bool IsReading { get => _isReading; private set => Set(ref _isReading, value); }
    /// <summary>How much of the song has been read (0 → 1).</summary>
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    /// <summary>An import starts: the old status goes. A ticked song says that it waits its turn.</summary>
    internal void Reset()
    {
        _isFinished = false;
        Show(IsTicked ? "Waiting…" : "", CdRowTone.Plain);
    }

    /// <summary>Takes in a progress report. A song that has its final result keeps it.</summary>
    internal void Apply(RipUpdate update)
    {
        if (_isFinished) return;
        if (update.Finished is { } result)
        {
            // Waiting = read, but the drive's offset isn't known yet; its real result comes in a later report.
            if (update.Step == RipSteps.Waiting) Show(result.Status.Text, CdRowTone.Plain);
            else Finish(result);
        }
        else if (update.Step == RipSteps.Reading && update.SongFraction < 1)
        {
            Progress = update.SongFraction;
            IsReading = true;
            StatusText = $"Reading… {update.SongFraction * 100:0}%";
            Tone = CdRowTone.Plain;
        }
        // Reading the next songs overtakes converting, so "read" isn't "converting" yet.
        else if (update.Step == RipSteps.Reading) Show("Read", CdRowTone.Plain);
        else if (update.Step == RipSteps.Converting) Show("Converting…", CdRowTone.Plain);
    }

    internal void Finish(RipTrackResult result)
    {
        _isFinished = true;
        Show(result.Status.Text, result.Status.Kind switch
        {
            RipStatusKind.Accurate => CdRowTone.Good,
            RipStatusKind.CouldNotReadCleanly => CdRowTone.Warning,
            RipStatusKind.Failed => CdRowTone.Bad,
            _ => CdRowTone.Plain,
        });
    }

    /// <summary>The import ended before this song had its turn (or while it was being worked on).</summary>
    internal void NotImported()
    {
        if (!_isFinished) Show(IsTicked ? "Not imported" : "", CdRowTone.Plain);
    }

    private void Show(string text, CdRowTone tone)
    {
        IsReading = false;
        Progress = 0;
        StatusText = text;
        Tone = tone;
    }
}
