using AstroPhotoChecker.Core.Capture;

namespace AstroPhotoChecker.Astrometry;

/// <summary>
/// 天体の高度・方位・エアマスの計算（ヘッダーに高度が無い撮影ソフト用。N.I.N.A はヘッダーの値を使う）。
/// 精度は 0.1° 程度で、エアマスの補正や記録には十分。
/// </summary>
public static class Sky
{
    /// <summary>地方恒星時（度）。</summary>
    public static double LocalSiderealDeg(DateTime utc, double longitudeDeg)
    {
        double jd = utc.ToOADate() + 2415018.5;
        double d = jd - 2451545.0;
        double gmst = 280.46061837 + 360.98564736629 * d;
        return ((gmst + longitudeDeg) % 360 + 360) % 360;
    }

    /// <summary>高度・方位（度、方位は北 0° から東回り）。</summary>
    public static (double AltDeg, double AzDeg) AltAz(double raDeg, double decDeg, DateTime utc, SiteLocation site)
    {
        double ha = (LocalSiderealDeg(utc, site.LongitudeDeg) - raDeg) * Math.PI / 180;
        double dec = decDeg * Math.PI / 180, lat = site.LatitudeDeg * Math.PI / 180;
        double sinAlt = Math.Sin(dec) * Math.Sin(lat) + Math.Cos(dec) * Math.Cos(lat) * Math.Cos(ha);
        double alt = Math.Asin(Math.Clamp(sinAlt, -1, 1));
        double az = Math.Atan2(-Math.Cos(dec) * Math.Sin(ha), Math.Sin(dec) * Math.Cos(lat) - Math.Cos(dec) * Math.Sin(lat) * Math.Cos(ha));
        return (alt * 180 / Math.PI, (az * 180 / Math.PI + 360) % 360);
    }

    /// <summary>エアマス（Pickering 2002）。高度が 1° 以下なら null。</summary>
    public static double? Airmass(double altDeg)
        => altDeg <= 1 ? null : 1 / Math.Sin((altDeg + 244 / (165 + 47 * Math.Pow(altDeg, 1.1))) * Math.PI / 180);

    /// <summary>赤経（度）を "HHh MMm SS.Ss"、赤緯（度）を "+DD° MM′ SS″" にする。</summary>
    public static string FormatRa(double raDeg)
    {
        double h = (raDeg / 15 % 24 + 24) % 24;
        int hh = (int)h; double m = (h - hh) * 60; int mm = (int)m; double ss = (m - mm) * 60;
        if (ss >= 59.95) { ss = 0; mm++; }
        if (mm >= 60) { mm = 0; hh = (hh + 1) % 24; }
        return $"{hh:00}h {mm:00}m {ss:00.0}s";
    }

    public static string FormatDec(double decDeg)
    {
        var sign = decDeg < 0 ? "-" : "+";
        double a = Math.Abs(decDeg);
        int dd = (int)a; double m = (a - dd) * 60; int mm = (int)m; double ss = (m - mm) * 60;
        if (ss >= 59.5) { ss = 0; mm++; }
        if (mm >= 60) { mm = 0; dd++; }
        return $"{sign}{dd:00}° {mm:00}′ {ss:00}″";
    }
}
