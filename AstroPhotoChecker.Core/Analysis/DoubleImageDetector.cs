namespace AstroPhotoChecker.Core.Analysis;

/// <summary>二重像（露出中に星が跳んだ）の検出結果。長さはセンサーの画素。</summary>
public sealed record DoubleImageResult
{
    public required bool Detected { get; init; }
    /// <summary>2つの像の間隔（センサーの画素）。</summary>
    public required double SeparationPx { get; init; }
    /// <summary>ずれの向き（度、x 軸から反時計回り・y は上向き、-90〜90）。</summary>
    public required double AngleDeg { get; init; }
    /// <summary>暗い方の像の明るさ ÷ 明るい方（0〜1）。小さいほど短い時間だけ跳んでいた。</summary>
    public required double SecondaryRatio { get; init; }
    /// <summary>2つの山の間の谷の深さ（0：谷なし〜1：完全に分かれる）。</summary>
    public required double DipDepth { get; init; }
    /// <summary>重ね合わせに使った星の数。</summary>
    public required int StarsUsed { get; init; }
    /// <summary>重ね合わせた星像（正規化、(2R+1)×(2R+1)、解析画像の画素）。表示用。</summary>
    public float[]? Stack { get; init; }
    /// <summary>モデルの比較：二重像のモデルの残差 ÷ 流れのモデルの残差（小さいほど二重像らしい）。</summary>
    public double ModelRatio { get; init; } = double.NaN;
    /// <summary>モデルの比較で求めた間隔（センサーの画素）と明るさの比。</summary>
    public double ModelSeparationPx { get; init; } = double.NaN;
    public double ModelAmplitudeRatio { get; init; } = double.NaN;
    public int StackRadius { get; init; }

    public static readonly DoubleImageResult None = new()
    {
        Detected = false, SeparationPx = 0, AngleDeg = 0, SecondaryRatio = 0, DipDepth = 0, StarsUsed = 0,
    };
}

/// <summary>
/// 二重像の検出（計画書 §5.1）。明るい星の切り出し画像を重心で揃えて重ね合わせ（ノイズを減らし、
/// 1つ1つの星では分からない副像を浮かび上がらせる）、伸びの向きに沿った明るさの断面を調べる。
/// </summary>
/// <remarks>
/// 画面全体の星を重ねるので、全部の星に共通のずれ（ガイドの跳び）だけが残り、
/// 一部の星だけの本物の二重星は平均で薄まる。
/// 流れ（連続して動いた）は断面が平らに続き、二重像（跳んだ）は断面の途中に谷ができる。
/// </remarks>
public static class DoubleImageDetector
{
    public sealed record Options
    {
        public int MaxStars { get; init; } = 80;
        /// <summary>谷の深さがこれ以上なら二重像。</summary>
        public double MinDipDepth { get; init; } = 0.12;
        /// <summary>暗い方の像の明るさの比がこれ以上（小さすぎる山は雑音）。</summary>
        public double MinSecondaryRatio { get; init; } = 0.12;
        /// <summary>二重像のモデルの残差が、流れのモデルの残差のこの割合より小さければ二重像。</summary>
        public double ModelRatio { get; init; } = 0.9;
        /// <summary>モデルの比較で二重像とする、暗い方の像の明るさの比の下限（淡い裾を二重像と見なさない）。</summary>
        public double MinModelAmplitudeRatio { get; init; } = 0.3;
        /// <summary>モデルの比較で二重像とする最小の間隔（短軸の FWHM の倍数）。</summary>
        public double MinSeparationFactor { get; init; } = 1.2;
    }

    /// <param name="residual">背景を引いた解析画像。</param>
    /// <param name="binFactor">解析画像の 1 画素がセンサーの何画素か。</param>
    public static DoubleImageResult Detect(float[] residual, int w, int h, IReadOnlyList<StarMeasurement> stars, int binFactor, Options? options = null)
    {
        var o = options ?? new Options();
        if (stars.Count < 5) return DoubleImageResult.None;
        double fwhm = Robust.Median(stars.Select(s => s.Fwhm));
        double fwhmMajor = Robust.Median(stars.Select(s => s.FwhmMajor));
        int R = (int)Math.Clamp(Math.Ceiling(2.5 * fwhmMajor + 4), 8, 30);

        // 明るく、まわりに計測した星がない星を使う
        var use = new List<StarMeasurement>();
        foreach (var s in stars.OrderByDescending(s => s.Flux))
        {
            if (use.Count >= o.MaxStars) break;
            if (s.X < R + 2 || s.Y < R + 2 || s.X >= w - R - 2 || s.Y >= h - R - 2) continue;
            bool crowded = stars.Any(t => !ReferenceEquals(t, s) && Math.Abs(t.X - s.X) < R && Math.Abs(t.Y - s.Y) < R && t.Flux > 0.1 * s.Flux);
            if (!crowded) use.Add(s);
        }
        if (use.Count < 5) return DoubleImageResult.None;

        // 星ごとに明るさで正規化した切り出しを、画素ごとの中央値で重ねる
        // （平均だと、近くにある暗い星が混ざって偽の副像になる）
        int n = 2 * R + 1;
        var samples = new float[n * n][];
        for (int k = 0; k < samples.Length; k++) samples[k] = new float[use.Count];
        for (int si = 0; si < use.Count; si++)
        {
            var s = use[si];
            double norm = 1.0 / Math.Max(s.Flux, 1e-9);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                    samples[j * n + i][si] = (float)(Bilinear(residual, w, s.X + i - R, s.Y + j - R) * norm);
        }
        var stack = new double[n * n];
        for (int k = 0; k < stack.Length; k++)
        {
            Array.Sort(samples[k]);
            stack[k] = Robust.MedianSorted(samples[k]);
        }

        // 重ねた星像の向き（明るい部分の2次モーメント）
        double max = stack.Max();
        double sw = 0, sx = 0, sy = 0;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double v = stack[j * n + i];
                if (v < 0.1 * max) continue;
                sw += v; sx += v * i; sy += v * j;
            }
        double cx = sx / sw, cy = sy / sw, mxx = 0, myy = 0, mxy = 0;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double v = stack[j * n + i];
                if (v < 0.1 * max) continue;
                mxx += v * (i - cx) * (i - cx); myy += v * (j - cy) * (j - cy); mxy += v * (i - cx) * (j - cy);
            }
        double theta = 0.5 * Math.Atan2(2 * mxy, mxx - myy);   // 画像座標（y 下向き）
        double ux = Math.Cos(theta), uy = Math.Sin(theta);

        // 向きに沿った断面（幅 ±1 画素で平均）
        const double step = 0.25;
        int m = (int)(R / step);
        var prof = new double[2 * m + 1];
        for (int k = -m; k <= m; k++)
        {
            double t = k * step, acc = 0;
            for (int q = -1; q <= 1; q++)
                acc += BilinearD(stack, n, cx + t * ux - q * uy, cy + t * uy + q * ux);
            prof[k + m] = acc / 3;
        }
        prof = Smooth(prof, 2);

        // (1) 谷：2つの山の間に谷があれば二重像（間隔が星像より大きいとき）
        double fwhmMinor = Robust.Median(stars.Select(s => s.FwhmMinor));
        double minSep = Math.Max(1.2, 0.6 * fwhmMinor) / step;
        var peaks = new List<int>();
        for (int k = 1; k < prof.Length - 1; k++)
            if (prof[k] >= prof[k - 1] && prof[k] > prof[k + 1] && prof[k] > 0.05 * prof.Max()) peaks.Add(k);
        peaks = peaks.OrderByDescending(k => prof[k]).ToList();
        bool dipDetected = false;
        double dipSep = 0, dipRatio = 0, depth = 0;
        if (peaks.Count >= 2)
        {
            int p1 = peaks[0];
            int p2 = peaks.Skip(1).FirstOrDefault(k => Math.Abs(k - p1) >= minSep, -1);
            if (p2 >= 0)
            {
                int a = Math.Min(p1, p2), b = Math.Max(p1, p2);
                double dip = double.MaxValue;
                for (int k = a; k <= b; k++) dip = Math.Min(dip, prof[k]);
                double lower = Math.Min(prof[p1], prof[p2]);
                depth = lower > 0 ? 1 - dip / lower : 0;
                dipRatio = prof[p2] / prof[p1];
                dipSep = (b - a) * step;
                dipDetected = depth >= o.MinDipDepth && dipRatio >= o.MinSecondaryRatio && dipSep >= 0.6 * fwhm;
            }
        }

        // (2) モデルの比較：間隔が星像より小さいと谷ができず「肩」になる（参考データ test1 0002）。
        //     伸びの向きの明るさの分布に「2か所に止まっていた（二重像）」と「線分の上を一様に動いた（流れ）」を当てはめて比べる。
        //     星像そのものの形は、伸びと直角の向きの分布（動きの影響を受けない）を使う。
        var major = Marginal(stack, n, cx, cy, ux, uy, R, step);
        var minor = Marginal(stack, n, cx, cy, -uy, ux, R, step);
        var fit = CompareModels(major, minor, step, R);
        bool fitDetected = fit.DoubleSse < o.ModelRatio * fit.TrailSse
                           && fit.Separation >= o.MinSeparationFactor * fwhmMinor
                           && fit.AmplitudeRatio >= o.MinModelAmplitudeRatio;

        var res = dipDetected ? Result(true, dipSep, theta, dipRatio, depth, use.Count, stack, R, binFactor)
                : fitDetected ? Result(true, fit.Separation, theta, fit.AmplitudeRatio, depth, use.Count, stack, R, binFactor)
                : Result(false, 0, theta, 0, depth, use.Count, stack, R, binFactor);
        return res with
        {
            ModelRatio = fit.TrailSse > 0 ? fit.DoubleSse / fit.TrailSse : double.NaN,
            ModelSeparationPx = fit.Separation * binFactor,
            ModelAmplitudeRatio = fit.AmplitudeRatio,
        };
    }

    private sealed record ModelFit(double DoubleSse, double TrailSse, double Separation, double AmplitudeRatio);

    /// <summary>向き u に沿った分布（直角の向きに足し合わせる）。</summary>
    private static double[] Marginal(double[] stack, int n, double cx, double cy, double ux, double uy, int R, double step)
    {
        int m = (int)(R / step);
        var a = new double[2 * m + 1];
        for (int k = -m; k <= m; k++)
        {
            double t = k * step, acc = 0;
            for (double q = -R; q <= R; q += 0.5)
                acc += BilinearD(stack, n, cx + t * ux - q * uy, cy + t * uy + q * ux);
            a[k + m] = acc;
        }
        return a;
    }

    /// <summary>
    /// 伸びの向きの分布 major を、星像の形 psf を2か所に置いたもの（二重像）と、線分の上に一様に並べたもの（流れ）で
    /// 当てはめ、それぞれの残差の二乗和を返す。位置は格子で探し、明るさは最小二乗で決める。
    /// </summary>
    private static ModelFit CompareModels(double[] major, double[] psf, double step, int R)
    {
        int len = major.Length, c = len / 2;
        double norm = major.Max();
        if (norm <= 0) return new ModelFit(double.MaxValue, double.MaxValue, 0, 0);
        var y = major.Select(v => v / norm).ToArray();
        double pmax = psf.Max();
        var g = psf.Select(v => v / pmax).ToArray();
        double Psf(double t)
        {
            double idx = t / step + c;
            if (idx < 0 || idx >= len - 1) return 0;
            int i = (int)idx;
            double f = idx - i;
            return g[i] * (1 - f) + g[i + 1] * f;
        }
        var shifted = new Dictionary<int, double[]>();
        double[] Shift(int k)
        {
            if (!shifted.TryGetValue(k, out var a))
            {
                a = new double[len];
                for (int i = 0; i < len; i++) a[i] = Psf((i - c - k) * step);
                shifted[k] = a;
            }
            return a;
        }

        int maxOff = (int)(R * 0.6 / step);
        double bestD = double.MaxValue, bestSep = 0, bestRatio = 0;
        double bestT = double.MaxValue;
        for (int k1 = -maxOff; k1 <= maxOff; k1 += 2)
            for (int k2 = k1; k2 <= maxOff; k2 += 2)
            {
                var a = Shift(k1);
                var b = Shift(k2);
                // 二重像：y ≈ A·a + B·b（A, B ≥ 0）
                double aa = 0, bb = 0, ab = 0, ay = 0, by = 0;
                for (int i = 0; i < len; i++) { aa += a[i] * a[i]; bb += b[i] * b[i]; ab += a[i] * b[i]; ay += a[i] * y[i]; by += b[i] * y[i]; }
                double det = aa * bb - ab * ab;
                if (k2 > k1 && det > 1e-9)
                {
                    double A = (ay * bb - by * ab) / det, B = (by * aa - ay * ab) / det;
                    if (A > 0 && B > 0)
                    {
                        double sse = 0;
                        for (int i = 0; i < len; i++) { double r = y[i] - A * a[i] - B * b[i]; sse += r * r; }
                        if (sse < bestD) { bestD = sse; bestSep = (k2 - k1) * step; bestRatio = Math.Min(A, B) / Math.Max(A, B); }
                    }
                }
                // 流れ：y ≈ C·Σ_{k1..k2} psf（線分の上に一様）
                var tr = new double[len];
                for (int k = k1; k <= k2; k++) { var s = Shift(k); for (int i = 0; i < len; i++) tr[i] += s[i]; }
                double tt = 0, ty = 0;
                for (int i = 0; i < len; i++) { tt += tr[i] * tr[i]; ty += tr[i] * y[i]; }
                if (tt > 1e-12)
                {
                    double C = ty / tt, sse = 0;
                    for (int i = 0; i < len; i++) { double r = y[i] - C * tr[i]; sse += r * r; }
                    if (sse < bestT) bestT = sse;
                }
            }
        return new ModelFit(bestD, bestT, bestSep, bestRatio);
    }

    private static DoubleImageResult Result(bool det, double sepAnalysis, double thetaImg, double ratio, double depth, int used, double[] stack, int R, int bin)
    {
        double ang = -thetaImg * 180 / Math.PI;
        if (ang <= -90) ang += 180;
        if (ang > 90) ang -= 180;
        return new DoubleImageResult
        {
            Detected = det,
            SeparationPx = sepAnalysis * bin,
            AngleDeg = ang,
            SecondaryRatio = ratio,
            DipDepth = Math.Max(0, depth),
            StarsUsed = used,
            Stack = stack.Select(v => (float)v).ToArray(),
            StackRadius = R,
        };
    }

    private static double[] Smooth(double[] a, int r)
    {
        var o = new double[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            double s = 0; int c = 0;
            for (int k = -r; k <= r; k++)
            {
                int j = i + k;
                if (j < 0 || j >= a.Length) continue;
                s += a[j]; c++;
            }
            o[i] = s / c;
        }
        return o;
    }

    private static double Bilinear(float[] img, int w, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        int i = y0 * w + x0;
        return (1 - fx) * (1 - fy) * img[i] + fx * (1 - fy) * img[i + 1] + (1 - fx) * fy * img[i + w] + fx * fy * img[i + w + 1];
    }

    private static double BilinearD(double[] img, int n, double x, double y)
    {
        if (x < 0 || y < 0 || x >= n - 1 || y >= n - 1) return 0;
        int x0 = (int)x, y0 = (int)y;
        double fx = x - x0, fy = y - y0;
        int i = y0 * n + x0;
        return (1 - fx) * (1 - fy) * img[i] + fx * (1 - fy) * img[i + 1] + (1 - fx) * fy * img[i + n] + fx * fy * img[i + n + 1];
    }
}
