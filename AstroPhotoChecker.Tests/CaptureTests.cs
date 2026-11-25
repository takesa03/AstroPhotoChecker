using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Session;

namespace AstroPhotoChecker.Tests;

public class CaptureTests
{
    private static readonly TimeZoneInfo Jst = TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");

    /// <summary>参考データ（N.I.N.A 3.2）と同じ項目のヘッダー。観測地はダミー。</summary>
    private static FitsHeader NinaHeader(string dateObs = "2026-07-10T13:59:29.3825247", string? filter = null)
    {
        var h = new FitsHeader();
        void S(string k, string v) => h.Add(new HeaderCard(k, v, null, true));
        void N(string k, string v) => h.Add(new HeaderCard(k, v, null, false));
        N("NAXIS1", "6224"); N("NAXIS2", "4168");
        S("IMAGETYP", "LIGHT"); N("EXPOSURE", "180.0"); N("EXPTIME", "180.0");
        S("DATE-LOC", "2026-07-10T22:59:29.3825247"); S("DATE-OBS", dateObs);
        N("MJD-OBS", "61231.5829789583"); S("DATE-AVG", "2026-07-10T14:00:59.4593864");
        N("XBINNING", "1"); N("YBINNING", "1"); N("GAIN", "1000"); N("OFFSET", "100");
        N("XPIXSZ", "3.76"); N("YPIXSZ", "3.76"); S("INSTRUME", "SC571CC");
        N("SET-TEMP", "-10.0"); N("CCD-TEMP", "-9.7"); S("READOUTM", "High Conversion Gain");
        S("BAYERPAT", "RGGB"); S("TELESCOP", "KASAI GS200RC"); N("FOCALLEN", "1218.0"); N("FOCRATIO", "6.0");
        N("RA", "274.689276186537"); N("DEC", "-13.8068144442115"); N("CENTALT", "41.052099147");
        N("CENTAZ", "180.89111943"); N("AIRMASS", "1.52072416043157"); S("PIERSIDE", "East");
        N("SITELAT", "10.0"); N("SITELONG", "20.0"); N("SITEELEV", "0");
        S("OBJECT", "????"); S("OBJCTRA", "18 18 49"); S("OBJCTDEC", "-13 48 24"); N("OBJCTROT", "91.1");
        if (filter != null) S("FILTER", filter);
        S("SWCREATE", "N.I.N.A. 3.2.0.9001 (x64)");
        return h;
    }

    private const string NinaName = @"C:\x\2026-07-10_22-59-29_SC571CC_Gain1000_180.00s__-9.70dC_0002.fits";

    [Fact]
    public void Nina_HeaderValues()
    {
        var info = new CaptureInfoReader(localZone: Jst).Read(NinaName, NinaHeader());
        Assert.Equal("N.I.N.A", info.SoftwareProfile);
        Assert.Equal(TimeSource.HeaderDateObs, info.TimeSource);
        Assert.Equal(new DateTime(2026, 7, 10, 13, 59, 29, DateTimeKind.Utc), info.ObservationTimeUtc.AddTicks(-(info.ObservationTimeUtc.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Equal(180, info.ExposureSec);
        Assert.Equal(1000, info.Gain);
        Assert.Equal(-9.7, info.SensorTempC);
        Assert.Equal("SC571CC", info.Camera);
        Assert.Equal(1218, info.FocalLengthMm);
        Assert.Equal(0.6367, info.NominalPixelScaleArcsec!.Value, 3);
        Assert.Equal(274.689276186537, info.MountRaDeg!.Value, 9);
        Assert.Equal((18 + 18 / 60.0 + 49 / 3600.0) * 15, info.ObjectRaDeg!.Value, 6);
        Assert.Equal(-(13 + 48 / 60.0 + 24 / 3600.0), info.ObjectDecDeg!.Value, 6);
        Assert.Equal("East", info.PierSide);
        Assert.Null(info.Object);                   // '????' は失われた名前として扱う
        Assert.Equal("OSC", info.FilterGroup);      // カラーセンサーでフィルター無し
        Assert.NotNull(info.HeaderSite);
        Assert.Equal(new DateTime(2026, 7, 10, 22, 59, 29), info.FileNameTime);
        Assert.InRange(info.FileNameTimeDiffSec!.Value, -1, 1);
    }

    [Fact]
    public void TimeFallback_Mjd_FileName_Mtime()
    {
        var h = NinaHeader();
        var noDate = new FitsHeader();
        foreach (var c in h.Cards.Where(c => c.Key != "DATE-OBS")) noDate.Add(c);
        var r = new CaptureInfoReader(localZone: Jst);
        var mjd = r.Read(NinaName, noDate);
        Assert.Equal(TimeSource.HeaderMjd, mjd.TimeSource);
        Assert.InRange((mjd.ObservationTimeUtc - new DateTime(2026, 7, 10, 13, 59, 29, DateTimeKind.Utc)).TotalSeconds, -1, 1);

        var byName = r.Read(NinaName, new FitsHeader());
        Assert.Equal(TimeSource.FileName, byName.TimeSource);
        Assert.Equal(new DateTime(2026, 7, 10, 13, 59, 29, DateTimeKind.Utc), byName.ObservationTimeUtc);

        using var dir = new TempDir();
        var noName = dir.File("light_001.fits");
        File.WriteAllText(noName, "x");
        Assert.Equal(TimeSource.FileModified, r.Read(noName, new FitsHeader()).TimeSource);
    }

    [Fact]
    public void FileNameTime_CustomPattern()
    {
        var f = new FileNameTime(@"(?<y>\d{4})(?<M>\d{2})(?<d>\d{2})-(?<h>\d{2})(?<m>\d{2})(?<s>\d{2})");
        Assert.Equal(new DateTime(2026, 11, 1, 1, 48, 34), f.Parse("M31_20261101-014834_L.fits"));
        Assert.Null(f.Parse("no_time.fits"));
    }

    [Fact]
    public void SiteSettings_Resolve()
    {
        var info = new CaptureInfoReader().Read(NinaName, NinaHeader());
        var s = new SiteSettings { LatitudeDeg = 1, LongitudeDeg = 2 };
        Assert.Equal("settings", SiteSettings.Resolve(s, info)!.Source);
        s.PreferHeaderSite = true;
        Assert.Equal("header", SiteSettings.Resolve(s, info)!.Source);
        Assert.Equal("header", SiteSettings.Resolve(null, info)!.Source);
    }

    [Fact]
    public void HeaderMap_UserOverride()
    {
        using var dir = new TempDir();
        var path = dir.File("header_map.json");
        File.WriteAllText(path, """
            { "default": { "Filter": [ "FILT" ] },
              "profiles": [ { "name": "MyCap", "match": [ "MyCap" ], "keys": { "ExposureSec": [ "EXPMS" ] } } ] }
            """);
        var map = HeaderMap.LoadWithOverride(path);
        var h = new FitsHeader();
        h.Add(new HeaderCard("SWCREATE", "MyCap 1.0", null, true));
        h.Add(new HeaderCard("FILT", "OIII", null, true));
        h.Add(new HeaderCard("EXPMS", "60", null, false));
        h.Add(new HeaderCard("DATE-OBS", "2026-01-01T00:00:00", null, true));
        var info = new CaptureInfoReader(map).Read("a.fits", h);
        Assert.Equal("MyCap", info.SoftwareProfile);
        Assert.Equal("OIII", info.Filter);
        Assert.Equal(60, info.ExposureSec);
    }

    private static (CaptureInfo, string?) Frame(string name, DateTime utc, double exp = 180, string? filter = null)
        => (new CaptureInfo { FilePath = name, ObservationTimeUtc = utc, TimeSource = TimeSource.HeaderDateObs, ExposureSec = exp, Filter = filter, ImageType = "LIGHT" }, null);

    [Fact]
    public void Catalog_SortsByTime_NotSequenceNumber_AndSplitsOnGaps()
    {
        var t = new DateTime(2026, 10, 7, 13, 54, 10, DateTimeKind.Utc);
        var cat = FrameCatalog.Build(
        [
            // NGC7293 と同じく、シーケンスのやり直しで _0000 が2つある
            Frame("2026-10-07_23-45-00_X_0000.fits", t.AddMinutes(51)),
            Frame("2026-10-07_22-54-10_X_0000.fits", t),
            Frame("2026-10-07_22-57-10_X_0001.fits", t.AddSeconds(180)),
            Frame("2026-10-07_23-48-00_X_0001.fits", t.AddMinutes(54)),
        ]);
        Assert.Equal(["2026-10-07_22-54-10_X_0000.fits", "2026-10-07_22-57-10_X_0001.fits",
                      "2026-10-07_23-45-00_X_0000.fits", "2026-10-07_23-48-00_X_0001.fits"],
                     cat.Frames.Select(f => f.Path));
        Assert.Equal(2, cat.Segments.Count);
        Assert.Equal([0, 0, 1, 1], cat.Frames.Select(f => f.Segment));
        Assert.Equal(0, cat.Frames[1].GapBeforeSec!.Value, 3);
    }

    [Fact]
    public void Catalog_Test1Like_GapStartsNewSegment()
    {
        // test1：0000 の終了から 0001 の開始まで約7分空いている
        var t = new DateTime(2026, 7, 10, 13, 46, 35, DateTimeKind.Utc);
        var cat = FrameCatalog.Build([Frame("0", t), Frame("1", t.AddSeconds(594)), Frame("2", t.AddSeconds(774))]);
        Assert.Equal([0, 1, 1], cat.Frames.Select(f => f.Segment));
    }

    [Fact]
    public void Catalog_GroupsByFilter()
    {
        var t = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        var cat = FrameCatalog.Build(
        [
            Frame("a", t, 300, "Ha"), Frame("b", t.AddSeconds(300), 300, "OIII"),
            Frame("c", t.AddSeconds(600), 300, "Ha"),
            (new CaptureInfo { FilePath = "dark", ObservationTimeUtc = t.AddSeconds(900), TimeSource = TimeSource.HeaderDateObs, ImageType = "DARK" }, null),
        ]);
        var g = cat.ByFilterGroup();
        Assert.Equal(2, g["Ha"].Count);
        Assert.Single(g["OIII"]);
        Assert.False(cat.Frames.Single(f => f.Path == "dark").IsLight);
    }
}
