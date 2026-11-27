using OpenCvSharp;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Analysis;

/// <summary>1つの星の計測結果（解析画像の画素単位）。</summary>
public sealed record StarMeasurement
{
    public required double X { get; init; }
    public required double Y { get; init; }
    /// <summary>背景を引いた総フラックス（開口内）。</summary>
    public required double Flux { get; init; }
    /// <summary>背景を引いたピーク値。</summary>
    public required double Peak { get; init; }
    /// <summary>星像の長軸・短軸の FWHM（px）。Moffat フィット（失敗時はモーメント）による。</summary>
    public required double FwhmMajor { get; init; }
    public required double FwhmMinor { get; init; }
    /// <summary>Moffat の β（フィットできなかったときは NaN）。</summary>
    public double Beta { get; init; } = double.NaN;
    /// <summary>Moffat フィットで求めたか。</summary>
    public bool Fitted { get; init; }
    /// <summary>長軸の向き（度、x 軸から反時計回り・y は上向き、-90〜90）。</summary>
    public required double AngleDeg { get; init; }
    /// <summary>半光束半径（px）。</summary>
    public required double Hfr { get; init; }
    public required double Snr { get; init; }

    /// <summary>FWHM（px）＝ √(長軸 × 短軸)。</summary>
    public double Fwhm => Math.Sqrt(FwhmMajor * FwhmMinor);
    /// <summary>離心率 √(1 − b²/a²)。丸い星で 0。</summary>
    public double Eccentricity => FwhmMajor > 0 ? Math.Sqrt(Math.Max(0, 1 - FwhmMinor * FwhmMinor / (FwhmMajor * FwhmMajor))) : 0;
    /// <summary>伸び（長軸 / 短軸）。丸い星で 1。</summary>
    public double Elongation => FwhmMinor > 0 ? FwhmMajor / FwhmMinor : double.NaN;
}

public sealed record StarDetectionOptions
{
    /// <summary>検出の閾値（平滑化した画像のノイズの何倍か）。</summary>
    public double DetectSigma { get; init; } = 5.0;
    /// <summary>計測する星の最大数（明るい順）。</summary>
    public int MaxMeasured { get; init; } = 300;
    /// <summary>この値（白点に対する割合）以上の画素を含む星は飽和として計測から除く。</summary>
    public double SaturationFraction { get; init; } = 0.95;
    /// <summary>画面の端から除外する幅（px）。</summary>
    public int EdgeMargin { get; init; } = 16;
    /// <summary>この σ（px）未満の点はホットピクセル・宇宙線として除く。</summary>
    public double MinSigma { get; init; } = 0.45;
    /// <summary>計測の切り出し半径（px）。星像が大きい・流れているときに備えて広めに取る。</summary>
    public int StampRadius { get; init; } = 14;
}

/// <summary>星の検出と計測（背景を引いた画像に対して）。</summary>
public static class StarDetector
{
    /// <summary>検出した候補の数（計測しなかった暗い星も含む）と、計測した星。</summary>
    /// <summary>検出した候補の数、飽和で除いた数、計測した星、背景を引いた画像（二重像の検出などに使う）。</summary>
    public sealed record Result(int DetectedCount, int SaturatedCount, IReadOnlyList<StarMeasurement> Stars, float[] Residual);

    /// <param name="img">解析用の輝度画像（元の単位）。</param>
    /// <param name="saturationLevel">飽和とみなす値（元の単位）。</param>
    public static Result Detect(float[] img, int width, int height, BackgroundModel bg, double saturationLevel, StarDetectionOptions? options = null)
    {
        var o = options ?? new StarDetectionOptions();
        var residual = new float[img.Length];
        for (int i = 0; i < img.Length; i++) residual[i] = img[i] - bg.Map[i];

        // 検出は平滑化した画像で（ノイズのピークを拾わないため）
        using var res = OpenCvBridge.PlaneToMat(residual, width, height);
        using var smooth = new Mat();
        Cv2.GaussianBlur(res, smooth, new Size(0, 0), 1.0);
        smooth.GetArray(out float[] sm);
        double smNoise = NoiseOf(sm, width, height);
        float thr = (float)(o.DetectSigma * smNoise);

        // 5×5 の局所最大
        using var dil = new Mat();
        Cv2.Dilate(smooth, dil, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5)));
        dil.GetArray(out float[] dl);

        var cands = new List<(int X, int Y, float V)>();
        int m = o.EdgeMargin;
        for (int y = m; y < height - m; y++)
            for (int x = m; x < width - m; x++)
            {
                int i = y * width + x;
                float v = sm[i];
                if (v > thr && v >= dl[i]) cands.Add((x, y, v));
            }

        cands.Sort((a, b) => b.V.CompareTo(a.V));
        var stars = new List<StarMeasurement>();
        int saturated = 0;
        int r = o.StampRadius;
        var taken = new List<(double X, double Y)>();
        foreach (var c in cands)
        {
            if (stars.Count >= o.MaxMeasured) break;
            if (c.X < r || c.Y < r || c.X >= width - r || c.Y >= height - r) continue;
            if (IsSaturated(img, width, c.X, c.Y, 2, saturationLevel * o.SaturationFraction)) { saturated++; continue; }
            var s = Measure(residual, width, height, c.X, c.Y, r, bg.NoiseSigma);
            if (s == null || s.FwhmMinor < o.MinSigma * 2.3548) continue;
            // 同じ星を二重に数えない（流れた星・二重像の副ピーク）
            bool dup = false;
            foreach (var t in taken)
                if (Math.Abs(t.X - s.X) < 1.3 * s.FwhmMajor + 2 && Math.Abs(t.Y - s.Y) < 1.3 * s.FwhmMajor + 2) { dup = true; break; }
            if (dup) continue;
            taken.Add((s.X, s.Y));
            stars.Add(s);
        }
        return new Result(cands.Count, saturated, stars, residual);
    }

    private static double NoiseOf(float[] a, int w, int h)
    {
        int step = Math.Max(1, a.Length / 500_000);
        var s = new List<float>(a.Length / step + 1);
        for (int i = 0; i < a.Length; i += step) s.Add(a[i]);
        return Robust.SigmaClippedMedian(s.ToArray(), 3, 5).Sigma;
    }

    private static bool IsSaturated(float[] img, int w, int cx, int cy, int r, double level)
    {
        for (int y = cy - r; y <= cy + r; y++)
            for (int x = cx - r; x <= cx + r; x++)
                if (img[y * w + x] >= level) return true;
        return false;
    }

    /// <summary>
    /// 適応ガウス重み付きのモーメントで星像の形を測る（重みを星像に合わせて繰り返す）。
    /// ガウス型の星像なら共分散を正しく求められる。
    /// </summary>
    internal static StarMeasurement? Measure(float[] res, int w, int h, int cx0, int cy0, int r, double noise)
    {
        // 切り出し窓の外周で局所背景を補正
        var ring = new List<float>();
        for (int y = cy0 - r; y <= cy0 + r; y++)
            for (int x = cx0 - r; x <= cx0 + r; x++)
            {
                int dx = x - cx0, dy = y - cy0;
                if (dx * dx + dy * dy >= (r - 2) * (r - 2)) ring.Add(res[y * w + x]);
            }
        double local = Robust.SigmaClippedMedian(ring.ToArray(), 3, 3).Median;

        double cx = cx0, cy = cy0;
        double mxx = 2.0, myy = 2.0, mxy = 0;   // 重みの共分散（初期値 σ≈1.4px）
        bool ok = false;
        for (int it = 0; it < 30; it++)
        {
            double det = mxx * myy - mxy * mxy;
            if (det <= 1e-6) return null;
            double ixx = myy / det, iyy = mxx / det, ixy = -mxy / det;
            double sw = 0, sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
            for (int y = cy0 - r; y <= cy0 + r; y++)
                for (int x = cx0 - r; x <= cx0 + r; x++)
                {
                    double v = res[y * w + x] - local;
                    double dx = x - cx, dy = y - cy;
                    double q = ixx * dx * dx + 2 * ixy * dx * dy + iyy * dy * dy;
                    if (q > 16) continue;
                    double wv = Math.Exp(-0.5 * q) * v;
                    sw += wv; sx += wv * dx; sy += wv * dy;
                    sxx += wv * dx * dx; syy += wv * dy * dy; sxy += wv * dx * dy;
                }
            if (sw <= 0) return null;
            double ncx = cx + sx / sw, ncy = cy + sy / sw;
            // 重みと星像が同じ共分散のとき、重み付きモーメントは共分散の半分になる
            double nxx = 2 * (sxx / sw - (sx / sw) * (sx / sw));
            double nyy = 2 * (syy / sw - (sy / sw) * (sy / sw));
            double nxy = 2 * (sxy / sw - (sx / sw) * (sy / sw));
            if (nxx <= 0.05 || nyy <= 0.05 || nxx * nyy - nxy * nxy <= 0) return null;
            if (Math.Abs(ncx - cx0) > r - 3 || Math.Abs(ncy - cy0) > r - 3) return null;
            double change = Math.Abs(nxx - mxx) + Math.Abs(nyy - myy) + Math.Abs(nxy - mxy) + Math.Abs(ncx - cx) + Math.Abs(ncy - cy);
            cx = ncx; cy = ncy; mxx = nxx; myy = nyy; mxy = nxy;
            if (change < 1e-3) { ok = true; break; }
        }
        if (!ok) return null;
        if (mxx > (r / 2.5) * (r / 2.5) || myy > (r / 2.5) * (r / 2.5)) return null;  // 窓に収まらない

        double tr = mxx + myy, dd = Math.Sqrt((mxx - myy) * (mxx - myy) / 4 + mxy * mxy);
        double l1 = tr / 2 + dd, l2 = tr / 2 - dd;
        if (l2 <= 0) return null;
        double thetaImg = 0.5 * Math.Atan2(2 * mxy, mxx - myy);
        double fwhmMaj = 2.3548 * Math.Sqrt(l1), fwhmMin = 2.3548 * Math.Sqrt(l2), beta = double.NaN;
        bool fitted = false;

        // Moffat フィットで FWHM を正確に求める（モーメントは裾を拾って大きめに出るため）
        int fr = Math.Min(r - 1, (int)Math.Ceiling(4 * Math.Sqrt(l1)) + 3);
        var fit = MoffatFitter.FitStar(res, w, h, cx, cy, Math.Sqrt(l1), Math.Sqrt(l2), thetaImg, fr);
        if (fit != null && fit.RelResidual < 0.5 && fit.FwhmMinor > 0.5 && fit.FwhmMajor < 2 * r)
        {
            cx = fit.X; cy = fit.Y;
            fwhmMaj = fit.FwhmMajor; fwhmMin = fit.FwhmMinor; beta = fit.Beta;
            thetaImg = fit.ThetaImageRad;
            fitted = true;
        }
        // 画像は y が下向きなので、上向きの角度に直す
        double angle = -thetaImg * 180 / Math.PI;
        if (angle <= -90) angle += 180;
        if (angle > 90) angle -= 180;

        // 開口測光と半光束半径
        double ap = Math.Min(r - 2, 3.0 * Math.Sqrt(l1) + 2);
        var prof = new List<(double R, double V)>();
        double flux = 0, peak = 0;
        int npix = 0;
        for (int y = cy0 - r; y <= cy0 + r; y++)
            for (int x = cx0 - r; x <= cx0 + r; x++)
            {
                double dx = x - cx, dy = y - cy, rr = Math.Sqrt(dx * dx + dy * dy);
                if (rr > ap) continue;
                double v = res[y * w + x] - local;
                flux += v; npix++;
                if (v > peak) peak = v;
                prof.Add((rr, v));
            }
        if (flux <= 0) return null;
        prof.Sort((a, b) => a.R.CompareTo(b.R));
        double acc = 0, hfr = ap;
        foreach (var (rr, v) in prof)
        {
            acc += v;
            if (acc >= flux / 2) { hfr = rr; break; }
        }

        return new StarMeasurement
        {
            X = cx,
            Y = cy,
            Flux = flux,
            Peak = peak,
            FwhmMajor = fwhmMaj,
            FwhmMinor = fwhmMin,
            Beta = beta,
            Fitted = fitted,
            AngleDeg = angle,
            Hfr = hfr,
            Snr = flux / Math.Max(1e-9, noise * Math.Sqrt(npix)),
        };
    }
}
