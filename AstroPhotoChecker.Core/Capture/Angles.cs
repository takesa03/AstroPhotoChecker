using System.Globalization;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>赤経・赤緯の文字列の読み取り。</summary>
public static class Angles
{
    /// <summary>
    /// 赤経を度で返す。数値だけなら度（N.I.N.A の RA）、"HH MM SS" や "HH:MM:SS" なら時角とみなす。
    /// </summary>
    public static double? ParseRaDeg(string? s, bool plainNumberIsHours = false)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = Split(s);
        if (parts.Length == 1)
            return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (plainNumberIsHours ? v * 15 : v) : null;
        var hours = Sexagesimal(parts);
        return hours * 15;
    }

    /// <summary>赤緯（度）。数値、または "±DD MM SS"。</summary>
    public static double? ParseDecDeg(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = Split(s);
        if (parts.Length == 1)
            return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        return Sexagesimal(parts);
    }

    private static string[] Split(string s)
        => s.Trim().Split([' ', ':', 'h', 'm', 's', 'd', '°', '\'', '"'], StringSplitOptions.RemoveEmptyEntries);

    private static double? Sexagesimal(string[] parts)
    {
        bool neg = parts[0].StartsWith('-');
        double sum = 0, div = 1;
        foreach (var p in parts.Take(3))
        {
            if (!double.TryParse(p.TrimStart('+', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            sum += v / div;
            div *= 60;
        }
        return neg ? -sum : sum;
    }
}
