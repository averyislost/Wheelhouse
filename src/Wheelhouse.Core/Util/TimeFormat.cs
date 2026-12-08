using System.Globalization;

namespace Wheelhouse.Core.Util;

public static class TimeFormat
{
    /// <summary>"3:07", "1:02:45".</summary>
    public static string Clock(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>Total playing time for status bars: "42:25", "3.4 hours", "2.1 days".</summary>
    public static string Total(TimeSpan t)
    {
        if (t.TotalHours < 1) return Clock(t);
        if (t.TotalHours < 24) return t.TotalHours.ToString("0.#", CultureInfo.CurrentCulture) + " hours";
        return t.TotalDays.ToString("0.#", CultureInfo.CurrentCulture) + " days";
    }

    public static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes} bytes" : v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[u];
    }

    public static string Count(int n, string singular, string plural) =>
        n.ToString("N0", CultureInfo.CurrentCulture) + " " + (n == 1 ? singular : plural);
}
