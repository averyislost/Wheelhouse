using System.Text.Json;
using System.Text.Json.Serialization;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.Services;

public enum AppTheme
{
    Light,
    Dark,
}

public enum LibraryViewMode
{
    CoverFlow,
    Browser,
}

public enum RepeatMode
{
    Off,
    All,
    One,
}

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Light;
    public double Volume { get; set; } = 0.8;
    public LibraryViewMode ViewMode { get; set; } = LibraryViewMode.CoverFlow;
    public bool ShowUpNext { get; set; } = true;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; } = RepeatMode.Off;
    public TrackSortColumn SortColumn { get; set; } = TrackSortColumn.None;
    public bool SortAscending { get; set; } = true;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 840;
    public bool WindowMaximized { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}

public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Bad settings are not worth failing over; start fresh.
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not critical.
        }
    }
}
