using System.Globalization;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>ヘッダー・ファイル名・ファイルの属性から <see cref="CaptureInfo"/> を作る。</summary>
public sealed class CaptureInfoReader
{
    private readonly HeaderMap _map;
    private readonly FileNameTime _fileNameTime;
    private readonly TimeZoneInfo _localZone;

    /// <param name="fileNamePattern">ファイル名の日時のパターン（null なら N.I.N.A の既定）。</param>
    /// <param name="localZone">ファイル名の時刻を UTC に直すときのタイムゾーン（null ならこの PC の設定）。</param>
    /// <summary>機種ごとのセンサー情報の表（null なら RAW の読み込みと同じ表）。</summary>
    public CameraSensors? SensorTable { get; init; }
    private CameraSensors Sensors => SensorTable ?? RawLoader.Sensors;

    public CaptureInfoReader(HeaderMap? map = null, string? fileNamePattern = null, TimeZoneInfo? localZone = null)
    {
        _map = map ?? HeaderMap.BuiltIn;
        _fileNameTime = new FileNameTime(fileNamePattern);
        _localZone = localZone ?? TimeZoneInfo.Local;
    }

    /// <summary>ファイルからヘッダーだけを読んで撮影情報を作る（画素は読まない）。</summary>
    public CaptureInfo ReadFromFile(string path) => Read(path, ImageLoader.ReadHeader(path));

    public CaptureInfo Read(LoadedImage img)
        => Read(img.Path, img.Header) with { Width = img.Image.Width, Height = img.Image.Height };

    public CaptureInfo Read(string path, FitsHeader h)
    {
        var software = _map.DetectSoftware(h);
        var profile = _map.SelectProfile(software);

        string? Str(string item)
        {
            foreach (var k in _map.Candidates(item, profile))
                if (h.GetString(k) is { } s && s.Trim().Length > 0) return s.Trim();
            return null;
        }
        double? Num(string item)
        {
            foreach (var k in _map.Candidates(item, profile))
                if (h.GetDouble(k) is { } v && !double.IsNaN(v)) return v;
            return null;
        }

        // 撮影時刻：DATE-OBS → MJD-OBS → ファイル名 → ファイルの更新日時
        var fnParsed = _fileNameTime.ParseWithPrecision(path);
        DateTime? fileNameTime = fnParsed?.Time;
        DateTime utc;
        TimeSource src;
        if (ParseUtc(DateWithTime(h, Str("DateObsUtc"))) is { } d) { utc = d; src = TimeSource.HeaderDateObs; }
        else if (Num("MjdObs") is { } mjd) { utc = FromMjd(mjd); src = TimeSource.HeaderMjd; }
        else if (fileNameTime is { } fnt) { utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(fnt, DateTimeKind.Unspecified), _localZone); src = TimeSource.FileName; }
        else { utc = File.GetLastWriteTimeUtc(path); src = TimeSource.FileModified; }

        var exposure = Num("ExposureSec");
        var mid = ParseUtc(Str("DateAvgUtc")) ?? (exposure is { } e && src is TimeSource.HeaderDateObs or TimeSource.HeaderMjd ? utc.AddSeconds(e / 2) : null);
        var local = ParseLocal(Str("DateLocal"));

        double? diff = null;
        if (fileNameTime is { } f && src != TimeSource.FileName)
        {
            // ファイル名は現地時刻。ヘッダーに現地時刻があればそれと、無ければ UTC を現地時刻に直して比べる
            var headerLocal = local ?? TimeZoneInfo.ConvertTimeFromUtc(utc, _localZone);
            diff = (f - headerLocal).TotalSeconds;
            // 分までのファイル名（StellaShot）は、その 1 分の間に入っていればずれなしとする
            int prec = fnParsed?.PrecisionSec ?? 1;
            if (prec > 1) diff = diff > 0 ? diff : diff <= -prec ? diff + prec : 0;
        }

        var lat = Num("SiteLatDeg") ?? Angles.ParseDecDeg(Str("SiteLatDeg"));
        var lon = Num("SiteLonDeg") ?? Angles.ParseDecDeg(Str("SiteLonDeg"));
        SiteLocation? site = lat is { } la && lon is { } lo ? new SiteLocation(la, lo, Num("SiteElevM"), "header") : null;

        // N.I.N.A の RA は度の数値。OBJCTRA は "HH MM SS"
        double? mountRa = Num("MountRa") is { } raNum ? raNum : Angles.ParseRaDeg(Str("MountRa"));
        double? mountDec = Num("MountDec") ?? Angles.ParseDecDeg(Str("MountDec"));
        var objRaStr = Str("ObjectRa");
        double? objRa = objRaStr == null ? null : Angles.ParseRaDeg(objRaStr, plainNumberIsHours: false);

        var obj = Str("Object");
        // 日本語の対象名が ASCII に変換できず "????" になっていることがある（参考データで確認）
        if (obj != null && obj.Trim('?', ' ').Length == 0) obj = null;

        // ヘッダーに画素サイズ・センサーの大きさが無ければ、機種ごとの表から補う
        var camera = Str("Camera");
        var sensor = Sensors.Find(camera);

        return new CaptureInfo
        {
            FilePath = path,
            Software = software,
            SoftwareProfile = profile?.Name,
            ImageType = Str("ImageType"),
            ObservationTimeUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc),
            TimeSource = src,
            MidTimeUtc = mid,
            LocalTime = local,
            FileNameTime = fileNameTime,
            FileNameTimeDiffSec = diff,
            ExposureSec = exposure,
            Gain = Num("Gain"),
            Offset = Num("Offset"),
            SensorTempC = Num("SensorTempC"),
            SetTempC = Num("SetTempC"),
            ReadoutMode = Str("ReadoutMode"),
            Filter = Str("Filter"),
            Camera = camera,
            Telescope = Str("Telescope"),
            FocalLengthMm = Num("FocalLengthMm"),
            FocalRatio = Num("FocalRatio"),
            PixelSizeXUm = Num("PixelSizeXUm") ?? (sensor?.PitchUm > 0 ? sensor.PitchUm : null),
            PixelSizeYUm = Num("PixelSizeYUm") ?? Num("PixelSizeXUm") ?? (sensor?.PitchUm > 0 ? sensor.PitchUm : null),
            BinX = (int)(Num("BinX") ?? 1),
            BinY = (int)(Num("BinY") ?? 1),
            BayerPattern = h.GetString("BAYERPAT")?.Trim() is { Length: > 0 } bp ? bp : null,
            ColorCamera = h.GetBool("COLORCAM") == true,
            SensorWidthMm = h.GetDouble("SENSORW") ?? (sensor?.WidthMm > 0 ? sensor.WidthMm : null),
            SensorHeightMm = h.GetDouble("SENSORH") ?? (sensor?.HeightMm > 0 ? sensor.HeightMm : null),
            Object = obj,
            MountRaDeg = mountRa,
            MountDecDeg = mountDec,
            ObjectRaDeg = objRa,
            ObjectDecDeg = Angles.ParseDecDeg(Str("ObjectDec")),
            ObjectRotationDeg = Num("ObjectRotationDeg"),
            AltitudeDeg = Num("AltitudeDeg"),
            AzimuthDeg = Num("AzimuthDeg"),
            Airmass = Num("Airmass"),
            PierSide = Str("PierSide"),
            FocusPosition = Num("FocusPosition"),
            FocusTempC = Num("FocusTempC"),
            HeaderSite = site,
            Width = h.GetInt("NAXIS1"),
            Height = h.GetInt("NAXIS2"),
        };
    }

    /// <summary>
    /// DATE-OBS が日付だけ（"2024-02-02"）のとき、時刻のキー（TIME-OBS・UT）と合わせる（StellaShot の FITS）。
    /// </summary>
    internal static string? DateWithTime(FitsHeader h, string? date)
    {
        if (date == null || date.Trim().Length != 10) return date;
        foreach (var k in new[] { "TIME-OBS", "UT", "UTSTART", "TIME" })
            if (h.GetString(k)?.Trim() is { Length: >= 5 } t && t.Contains(':')) return $"{date.Trim()}T{t}";
        return date;
    }

    internal static DateTime? ParseUtc(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture,
                                 DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
    }

    private static DateTime? ParseLocal(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Unspecified) : null;
    }

    public static DateTime FromMjd(double mjd)
        => new DateTime(1858, 11, 17, 0, 0, 0, DateTimeKind.Utc).AddDays(mjd);
}
