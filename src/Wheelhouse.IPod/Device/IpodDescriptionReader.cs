// When to ask follows iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod) src/storage/platform/windows.py
// and src/iOpenPod/app/services/device_coordinator.py at a03fa8d44f1d90c7281723aa54321c08608937fe.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// Asks a plugged-in iPod for its description. Only a removable drive's root is ever asked (never C:, a folder, a backup
/// or a test iPod). Answers are kept in memory per iPod (drive + the iPod's id) for this run, so plugging in, the page
/// and each sync ask only once; a failure is kept for <see cref="FailureLifetime"/> only (an iPod still spinning up is
/// asked again later). Without an id nothing is kept (another iPod may get the same drive letter). Nothing is written
/// to disk or the iPod, and nothing is logged.
/// </summary>
public sealed class IpodDescriptionReader : IIpodDescriptionSource
{
    public static IpodDescriptionReader Shared { get; } = new();

    /// <summary>How long a failed read is remembered before the iPod is asked again.</summary>
    public static readonly TimeSpan FailureLifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, (byte[]? Answer, TimeSpan At)> _answers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, IScsiInquiry?> _open;
    private readonly Func<string, DriveType> _driveType;
    private readonly Func<TimeSpan> _clock;

    /// <param name="open">Opens a drive letter for INQUIRY; tests pass a fake. Null = <see cref="WindowsScsiInquiry.Open"/>.</param>
    /// <param name="driveType">The drive type of a root; tests pass a fake. Null = <see cref="DriveInfo.DriveType"/>.</param>
    /// <param name="clock">Time since some fixed start, for expiring failures; tests pass a fake. Null = a stopwatch.</param>
    public IpodDescriptionReader(Func<string, IScsiInquiry?>? open = null, Func<string, DriveType>? driveType = null,
        Func<TimeSpan>? clock = null)
    {
        _open = open ?? (letter => OperatingSystem.IsWindows() ? WindowsScsiInquiry.Open(letter) : null);
        _driveType = driveType ?? (root => new DriveInfo(root).DriveType);
        if (clock is null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            clock = () => watch.Elapsed;
        }
        _clock = clock;
    }

    /// <summary>The drive letter to ask for a root like "E:\" on a removable drive; null for anything else.</summary>
    public static string? DriveLetterToAsk(string root, DriveType type)
    {
        if (type != DriveType.Removable) return null;
        var trimmed = root.TrimEnd('\\', '/');
        return trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' ? char.ToUpperInvariant(trimmed[0]).ToString() : null;
    }

    public byte[]? Read(string ipodRoot) => Read(ipodRoot, cacheKey: null);

    /// <param name="cacheKey">Which iPod this is (e.g. its GUID). The answer is kept for this run, a failure for
    /// <see cref="FailureLifetime"/>. Null = nothing is kept (the drive letter alone could be another iPod next time).</param>
    public byte[]? Read(string ipodRoot, string? cacheKey)
    {
        string? letter;
        try { letter = DriveLetterToAsk(ipodRoot, _driveType(ipodRoot)); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
        if (letter is null) return null;
        var key = cacheKey is null ? null : letter + "|" + cacheKey;
        if (key is not null && _answers.TryGetValue(key, out var known)
            && (known.Answer is not null || _clock() - known.At < FailureLifetime))
            return known.Answer;
        byte[]? answer;
        IScsiInquiry? inquiry = null;
        try
        {
            inquiry = _open(letter);
            answer = inquiry is null ? null : IpodDescription.Collect(inquiry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException) { answer = null; }
        finally { (inquiry as IDisposable)?.Dispose(); }
        if (key is not null) _answers[key] = (answer, _clock());
        return answer;
    }
}
