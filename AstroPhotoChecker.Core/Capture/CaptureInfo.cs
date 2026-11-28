namespace AstroPhotoChecker.Core.Capture;

/// <summary>撮影時刻をどこから得たか。</summary>
public enum TimeSource
{
    HeaderDateObs,
    HeaderMjd,
    FileName,
    FileModified,
}

/// <summary>観測地（緯度・経度は個人情報として扱う。画面・ログへの表示は既定で伏せる）。</summary>
public sealed record SiteLocation(double LatitudeDeg, double LongitudeDeg, double? ElevationM, string Source);

/// <summary>1フレームの撮影情報。ヘッダー・ファイル名・ファイルの属性から集める。</summary>
public sealed record CaptureInfo
{
    public required string FilePath { get; init; }
    public string? Software { get; init; }
    public string? SoftwareProfile { get; init; }

    public string? ImageType { get; init; }

    /// <summary>露出開始の時刻（UTC）。</summary>
    public required DateTime ObservationTimeUtc { get; init; }
    public required TimeSource TimeSource { get; init; }
    /// <summary>露出の中間時刻（UTC）。無ければ開始＋露出時間の半分。</summary>
    public DateTime? MidTimeUtc { get; init; }
    /// <summary>ヘッダーの現地時刻（DATE-LOC）。</summary>
    public DateTime? LocalTime { get; init; }
    /// <summary>ファイル名から読んだ日時（現地時刻とみなす）。</summary>
    public DateTime? FileNameTime { get; init; }
    /// <summary>ヘッダーとファイル名の時刻の差（秒）。比べられないときは null。</summary>
    public double? FileNameTimeDiffSec { get; init; }

    public double? ExposureSec { get; init; }
    public double? Gain { get; init; }
    public double? Offset { get; init; }
    public double? SensorTempC { get; init; }
    public double? SetTempC { get; init; }
    public string? ReadoutMode { get; init; }
    public string? Filter { get; init; }
    public string? Camera { get; init; }
    public string? Telescope { get; init; }
    public double? FocalLengthMm { get; init; }
    public double? FocalRatio { get; init; }
    public double? PixelSizeXUm { get; init; }
    public double? PixelSizeYUm { get; init; }
    public int BinX { get; init; } = 1;
    public int BinY { get; init; } = 1;
    public string? BayerPattern { get; init; }

    public string? Object { get; init; }
    /// <summary>架台の向き（度）。</summary>
    public double? MountRaDeg { get; init; }
    public double? MountDecDeg { get; init; }
    /// <summary>対象の座標（度）。</summary>
    public double? ObjectRaDeg { get; init; }
    public double? ObjectDecDeg { get; init; }
    public double? ObjectRotationDeg { get; init; }
    public double? AltitudeDeg { get; init; }
    public double? AzimuthDeg { get; init; }
    public double? Airmass { get; init; }
    public string? PierSide { get; init; }

    public double? FocusPosition { get; init; }
    public double? FocusTempC { get; init; }

    /// <summary>ヘッダーに書かれた観測地（個人情報）。</summary>
    public SiteLocation? HeaderSite { get; init; }

    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>センサーの大きさ（mm）。StellaShot の情報などから。</summary>
    public double? SensorWidthMm { get; init; }
    public double? SensorHeightMm { get; init; }

    /// <summary>画角（高さ、度）。画素サイズ × 画素数、またはセンサーの高さ ÷ 焦点距離から。</summary>
    public double? FieldHeightDeg
        => FocalLengthMm is not > 0 ? null
           : EffectivePixelSizeUm is { } p && Height is > 0 ? Optics.FieldOfViewDeg(Height.Value, p, FocalLengthMm.Value)
           : SensorHeightMm is > 0 ? 2 * Math.Atan(SensorHeightMm.Value / 2 / FocalLengthMm.Value) * 180 / Math.PI
           : null;

    /// <summary>カラーカメラか（ベイヤー配列の記載、または RAW などで COLORCAM = T）。</summary>
    public bool ColorCamera { get; init; }

    public bool IsColorSensor => !string.IsNullOrEmpty(BayerPattern) || ColorCamera;

    /// <summary>実効の画素サイズ（ビニング込み、µm）。</summary>
    public double? EffectivePixelSizeUm => PixelSizeXUm is { } p ? p * BinX : null;

    /// <summary>ヘッダーの公称値から計算した画素スケール（"/px）。</summary>
    public double? NominalPixelScaleArcsec
        => EffectivePixelSizeUm is { } p && FocalLengthMm is > 0 ? Optics.PixelScaleArcsec(p, FocalLengthMm.Value) : null;

    /// <summary>
    /// 基準・統計を分けるグループの名前。フィルターがあればフィルター名、
    /// 無ければカラーセンサーは "OSC"、モノクロは "NoFilter"。
    /// </summary>
    public string FilterGroup
        => !string.IsNullOrWhiteSpace(Filter) ? Filter.Trim() : IsColorSensor ? "OSC" : "NoFilter";
}

/// <summary>光学系の簡単な計算。</summary>
public static class Optics
{
    /// <summary>画素スケール ["/px] = 206.265 × 画素サイズ[µm] / 焦点距離[mm]。</summary>
    public static double PixelScaleArcsec(double pixelSizeUm, double focalLengthMm)
        => 206.264806 * pixelSizeUm / focalLengthMm;

    /// <summary>焦点距離 [mm] = 206.265 × 画素サイズ[µm] / 画素スケール["/px]。</summary>
    public static double FocalLengthMm(double pixelSizeUm, double pixelScaleArcsec)
        => 206.264806 * pixelSizeUm / pixelScaleArcsec;

    /// <summary>画角（度）。</summary>
    public static double FieldOfViewDeg(int pixels, double pixelSizeUm, double focalLengthMm)
        => 2 * Math.Atan(pixels * pixelSizeUm / 1000.0 / 2 / focalLengthMm) * 180 / Math.PI;
}
