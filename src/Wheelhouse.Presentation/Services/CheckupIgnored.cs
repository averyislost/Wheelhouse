using System.Text.Json;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.Services;

/// <summary>
/// What the person chose to ignore in the Library Checkup, check by check (checkup-ignored.json beside the settings). A missing or
/// damaged file means nothing is ignored.
/// </summary>
public sealed class CheckupIgnored
{
    public const string FileName = "checkup-ignored.json";
    private readonly string? _file;
    private readonly Dictionary<CheckupKind, HashSet<string>> _keys = [];

    /// <param name="folder">null = remembered for this run only.</param>
    public CheckupIgnored(string? folder)
    {
        _file = folder is null ? null : Path.Combine(folder, FileName);
        try
        {
            if (_file is null || !File.Exists(_file)) return;
            foreach (var (name, keys) in JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_file)) ?? [])
                if (Enum.TryParse<CheckupKind>(name, out var kind) && keys is not null) _keys[kind] = keys.OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>All of it is ignored: a new copy of an ignored duplicate is shown again.</summary>
    public bool Has(CheckupFinding finding)
    {
        lock (_keys) return _keys.TryGetValue(finding.Kind, out var keys) && finding.Keys.All(keys.Contains);
    }

    /// <summary>Ignores the findings, or stops ignoring them. False when that couldn't be saved (it still holds for this run).</summary>
    public bool Set(IEnumerable<CheckupFinding> findings, bool ignored)
    {
        Dictionary<string, List<string>> data;
        lock (_keys)
        {
            foreach (var finding in findings) Change(finding, ignored);
            data = _keys.Where(k => k.Value.Count > 0).ToDictionary(k => k.Key.ToString(), k => k.Value.Order(StringComparer.Ordinal).ToList());
        }
        if (_file is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            AtomicFile.WriteTemp(temp, stream => JsonSerializer.Serialize(stream, data));
            AtomicFile.Swap(temp, _file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Change(CheckupFinding finding, bool ignored)
    {
        if (!_keys.TryGetValue(finding.Kind, out var keys)) _keys[finding.Kind] = keys = new HashSet<string>(StringComparer.Ordinal);
        if (ignored) keys.UnionWith(finding.Keys);
        else keys.ExceptWith(finding.Keys);
    }
}
