using System.Globalization;

namespace NovaCommander.Services;

public static class Format
{
    // numbers and dates follow Windows regional settings
    private static CultureInfo Sk => CultureInfo.CurrentCulture;
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string Size(long bytes)
    {
        if (bytes < 0) return string.Empty;
        if (bytes < 1024) return bytes.ToString("N0", Sk) + " B";
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return v.ToString(v >= 100 ? "N0" : v >= 10 ? "N1" : "N2", Sk) + " " + Units[u];
    }

    public static string Number(long n) => n.ToString("N0", Sk);

    public static string Speed(double bytesPerSec) => bytesPerSec <= 0 ? "" : Size((long)bytesPerSec) + "/s";

    public static string Eta(TimeSpan t)
    {
        if (t <= TimeSpan.Zero || t.TotalDays > 2) return "";
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:D2}m" :
               t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:D2}s" : $"{t.Seconds}s";
    }

    public static string Items(long n) => n == 1 ? "1 item" : $"{Number(n)} items";

    /// <summary>Short date and time in the regional format</summary>
    public static string Date(DateTime d) => d.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Date and time with seconds in the regional format</summary>
    public static string DateLong(DateTime d) => d.ToString("G", CultureInfo.CurrentCulture);

    /// <summary>Parses sizes like 500, 10K, 1.5M, 2G</summary>
    public static long? ParseSize(string s)
    {
        s = s.Trim().Replace(" ", "").ToUpperInvariant().Replace(',', '.');
        double mult = 1;
        if (s.EndsWith("B")) s = s[..^1];
        if (s.EndsWith("K")) { mult = 1024; s = s[..^1]; }
        else if (s.EndsWith("M")) { mult = 1024 * 1024; s = s[..^1]; }
        else if (s.EndsWith("G")) { mult = 1024d * 1024 * 1024; s = s[..^1]; }
        return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? (long)(v * mult) : null;
    }
}
