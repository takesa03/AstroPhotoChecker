using System.Diagnostics;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Analysis;

/// <summary>
/// 1フレームの解析結果（ストレッチ前のリニアデータで計測）。
/// 長さの単位は「センサーの画素」（スーパーピクセルで解析したときは 2 倍して戻す）。
/// </summary>
public sealed record FrameAnalysis
{
    public required string FilePath { get; init; }
    public required CaptureInfo Capture { get; init; }

    /// <summary>解析画像の 1 画素がセンサーの何画素分か（カラーのスーパーピクセルなら 2）。</summary>
    public required int BinFactor { get; init; }
    public required int AnalysisWidth { get; init; }
    public required int AnalysisHeight { get; init; }

    /// <summary>背景の中央値（白点に対する割合 0〜1）。</summary>
    public required double Background { get; init; }
    /// <summary>ノイズ（白点に対する割合）。</summary>
    public required double Noise { get; init; }
    public required double BackgroundGradient { get; init; }
    public required double BackgroundGradientAngleDeg { get; init; }

    /// <summary>検出した星の数（閾値を超えた局所最大）。</summary>
    public required int StarCount { get; init; }
    public required int MeasuredCount { get; init; }
    public required int SaturatedCount { get; init; }

    /// <summary>計測した星の中央値。長さはセンサーの画素。</summary>
    public required double FwhmPx { get; init; }
    /// <summary>短径の FWHM の中央値（センサーの画素）。流れの影響を受けにくい（ピント・シーイングの目安）。</summary>
    public double FwhmMinorPx { get; init; } = double.NaN;
    public required double HfrPx { get; init; }
    public required double Eccentricity { get; init; }
    public required double Elongation { get; init; }
    /// <summary>伸びの向きのそろい方（0：ばらばら 〜 1：完全にそろう）。伸びの大きな星ほど重くする。</summary>
    public required double AngleConsistency { get; init; }
    /// <summary>伸びの平均の向き（度、x 軸から反時計回り・y は上向き）。</summary>
    public required double MeanAngleDeg { get; init; }
    /// <summary>
    /// 明るい星（上位 <see cref="FrameAnalyzer.TopStarsForFlux"/> 個）の総フラックスの中央値（白点に対する割合 × 画素）。
    /// 全星の中央値だと、雲で暗い星が消えたときに逆に上がって見えるため、明るい星だけで比べる。
    /// </summary>
    public required double MedianFlux { get; init; }
    public required double MedianSnr { get; init; }

    /// <summary>画素スケール（"/px）が分かれば FWHM の角度。</summary>
    public double? FwhmArcsec => Capture.NominalPixelScaleArcsec is { } s ? FwhmPx * s : null;

    public required IReadOnlyList<StarMeasurement> Stars { get; init; }
    /// <summary>二重像（ガイドの跳び）の検出結果。</summary>
    public DoubleImageResult DoubleImage { get; init; } = DoubleImageResult.None;
    /// <summary>線状の写り込み（人工衛星・飛行機・流星）。</summary>
    public IReadOnlyList<LineFeature> Lines { get; init; } = [];
    public required long ElapsedMs { get; init; }
}

/// <summary>フレームの解析（背景 → 星の検出 → 計測 → まとめ）。</summary>
public sealed class FrameAnalyzer
{
    /// <summary>星の明るさの比較に使う、明るい星の数。</summary>
    public const int TopStarsForFlux = 30;

    private readonly StarDetectionOptions _starOptions;
    private readonly CaptureInfoReader _captureReader;

    public FrameAnalyzer(StarDetectionOptions? starOptions = null, CaptureInfoReader? captureReader = null)
    {
        _starOptions = starOptions ?? new StarDetectionOptions();
        _captureReader = captureReader ?? new CaptureInfoReader();
    }

    public FrameAnalysis Analyze(string path) => Analyze(ImageLoader.Load(path));

    public FrameAnalysis Analyze(LoadedImage loaded)
    {
        var sw = Stopwatch.StartNew();
        var capture = _captureReader.Read(loaded);
        var img = loaded.Image;
        int bin = img.IsBayer ? 2 : img.PixelBinning;
        var lum = Debayer.Luminance(img, out int w, out int h);

        var bg = BackgroundModel.Estimate(lum, w, h);
        var det = StarDetector.Detect(lum, w, h, bg, img.WhiteLevel, _starOptions);
        var stars = det.Stars;
        double white = img.WhiteLevel;

        double Med(Func<StarMeasurement, double> f) => stars.Count == 0 ? double.NaN : Robust.Median(stars.Select(f));

        // 向きのそろい方：2 倍角の単位ベクトルの平均の長さ（伸びの大きさで重み付け）
        double cs = 0, sn = 0, wsum = 0;
        foreach (var s in stars)
        {
            double wgt = Math.Max(0, s.Elongation - 1);
            double a = 2 * s.AngleDeg * Math.PI / 180;
            cs += wgt * Math.Cos(a); sn += wgt * Math.Sin(a); wsum += wgt;
        }
        double consistency = wsum > 0 ? Math.Sqrt(cs * cs + sn * sn) / wsum : 0;
        double meanAngle = 0.5 * Math.Atan2(sn, cs) * 180 / Math.PI;

        return new FrameAnalysis
        {
            FilePath = loaded.Path,
            Capture = capture,
            BinFactor = bin,
            AnalysisWidth = w,
            AnalysisHeight = h,
            Background = bg.Median / white,
            Noise = bg.NoiseSigma / white,
            BackgroundGradient = bg.Gradient,
            BackgroundGradientAngleDeg = bg.GradientAngleDeg,
            StarCount = det.DetectedCount,
            MeasuredCount = stars.Count,
            SaturatedCount = det.SaturatedCount,
            FwhmPx = Med(s => s.Fwhm) * bin,
            FwhmMinorPx = Med(s => s.FwhmMinor) * bin,
            HfrPx = Med(s => s.Hfr) * bin,
            Eccentricity = Med(s => s.Eccentricity),
            Elongation = Med(s => s.Elongation),
            AngleConsistency = consistency,
            MeanAngleDeg = meanAngle,
            MedianFlux = stars.Count == 0 ? double.NaN
                : Robust.Median(stars.OrderByDescending(s => s.Flux).Take(TopStarsForFlux).Select(s => s.Flux)) / white,
            MedianSnr = Med(s => s.Snr),
            Stars = stars,
            DoubleImage = DoubleImageDetector.Detect(det.Residual, w, h, stars, bin),
            Lines = LineDetector.Detect(det.Residual, w, h, bg.NoiseSigma, stars, bin),
            ElapsedMs = sw.ElapsedMilliseconds,
        };
    }
}
