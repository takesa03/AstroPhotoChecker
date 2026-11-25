using OpenCvSharp;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Analysis;

/// <summary>
/// 背景（空の明るさ）とノイズの推定。画面をタイルに分け、タイルごとに σ クリップした中央値を求め、
/// 3×3 の中央値フィルターで外れたタイル（明るい星・星雲）をならしてから、なめらかに補間する。
/// </summary>
public sealed class BackgroundModel
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>画素ごとの背景（入力と同じ単位）。</summary>
    public required float[] Map { get; init; }
    /// <summary>背景の中央値。</summary>
    public required double Median { get; init; }
    /// <summary>背景を引いたあとのノイズ（1σ）。</summary>
    public required double NoiseSigma { get; init; }
    /// <summary>背景の勾配：タイルの背景の（95%点 − 5%点）/ 中央値。</summary>
    public required double Gradient { get; init; }
    /// <summary>勾配の向き（明るい側、度。x 軸から反時計回り・y は上向き）。</summary>
    public required double GradientAngleDeg { get; init; }

    public static BackgroundModel Estimate(float[] img, int width, int height, int tileSize = 64, double clipSigma = 3.0)
    {
        int tx = Math.Max(1, width / tileSize), ty = Math.Max(1, height / tileSize);
        var tileBg = new float[tx * ty];
        var tileSigma = new float[tx * ty];

        Parallel.For(0, tx * ty, t =>
        {
            int ix = t % tx, iy = t / tx;
            int x0 = ix * width / tx, x1 = (ix + 1) * width / tx;
            int y0 = iy * height / ty, y1 = (iy + 1) * height / ty;
            // 大きなタイルは間引く
            int step = Math.Max(1, (int)Math.Sqrt((double)(x1 - x0) * (y1 - y0) / 4096));
            var vals = new List<float>(4096);
            for (int y = y0; y < y1; y += step)
                for (int x = x0; x < x1; x += step)
                {
                    float v = img[y * width + x];
                    if (!float.IsNaN(v)) vals.Add(v);
                }
            var (m, s) = Robust.SigmaClippedMedian(vals.ToArray(), clipSigma, 5);
            tileBg[t] = (float)m;
            tileSigma[t] = (float)s;
        });

        // 勾配（平面）を当てはめて引いてから、外れたタイル（明るい星・星雲）を中央値でならす。
        // 平面を引かずにならすと、画面の端で勾配が内側に引っ張られてずれる
        var plane = FitPlane(tileBg, tx, ty);
        var resid = new float[tileBg.Length];
        for (int iy = 0; iy < ty; iy++)
            for (int ix = 0; ix < tx; ix++)
                resid[iy * tx + ix] = tileBg[iy * tx + ix] - (float)PlaneAt(plane, ix, iy);
        var residSmooth = MedianFilter3(resid, tx, ty);
        var smooth = new float[tileBg.Length];
        for (int i = 0; i < smooth.Length; i++) smooth[i] = residSmooth[i] + (float)PlaneAt(plane, i % tx, i / tx);

        // 画素ごとの背景：平面（端まで正しく伸びる）＋ 残りを双三次で補間
        using var small = OpenCvBridge.PlaneToMat(residSmooth, tx, ty);
        using var big = new Mat();
        Cv2.Resize(small, big, new Size(width, height), 0, 0, InterpolationFlags.Cubic);
        big.GetArray(out float[] map);
        double tw = (double)width / tx, th = (double)height / ty;
        Parallel.For(0, height, y =>
        {
            double fy = (y + 0.5) / th - 0.5;
            for (int x = 0; x < width; x++)
                map[y * width + x] += (float)PlaneAt(plane, (x + 0.5) / tw - 0.5, fy);
        });

        var sortedBg = (float[])smooth.Clone();
        Array.Sort(sortedBg);
        double median = Robust.MedianSorted(sortedBg);
        double p05 = sortedBg[(int)(0.05 * (sortedBg.Length - 1))], p95 = sortedBg[(int)(0.95 * (sortedBg.Length - 1))];

        // 勾配の向き：タイルの背景に平面を当てはめる
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxv = 0, syv = 0, n = 0, sv = 0;
        for (int iy = 0; iy < ty; iy++)
            for (int ix = 0; ix < tx; ix++)
            {
                double x = ix - (tx - 1) / 2.0, y = (ty - 1) / 2.0 - iy, v = smooth[iy * tx + ix];
                sx += x; sy += y; sxx += x * x; syy += y * y; sxv += x * v; syv += y * v; sv += v; n++;
            }
        double gx = sxx > 0 ? sxv / sxx : 0, gy = syy > 0 ? syv / syy : 0;

        return new BackgroundModel
        {
            Width = width,
            Height = height,
            Map = map,
            Median = median,
            NoiseSigma = ResidualNoise(img, map),
            Gradient = median > 0 ? (p95 - p05) / median : 0,
            GradientAngleDeg = Math.Atan2(gy, gx) * 180 / Math.PI,
        };
    }

    /// <summary>背景を引いた画像のノイズ（間引いて σ クリップ）。タイル内の勾配を含まない。</summary>
    private static double ResidualNoise(float[] img, float[] map)
    {
        int step = Math.Max(1, img.Length / 500_000);
        var s = new List<float>(img.Length / step + 1);
        for (int i = 0; i < img.Length; i += step)
            if (!float.IsNaN(img[i])) s.Add(img[i] - map[i]);
        return Robust.SigmaClippedMedian(s.ToArray(), 3, 5).Sigma;
    }

    /// <summary>タイルの背景に平面 a + b·x + c·y を当てはめる（外れたタイルを1回除いて当てはめ直す）。</summary>
    private static double[] FitPlane(float[] v, int w, int h)
    {
        var use = Enumerable.Repeat(true, v.Length).ToArray();
        double[] p = [Robust.Median(v.Select(x => (double)x)), 0, 0];
        for (int round = 0; round < 2; round++)
        {
            double s1 = 0, sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sv = 0, sxv = 0, syv = 0;
            for (int i = 0; i < v.Length; i++)
            {
                if (!use[i]) continue;
                double x = i % w, y = i / w, z = v[i];
                s1++; sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y; sv += z; sxv += x * z; syv += y * z;
            }
            var M = new double[3, 3] { { s1, sx, sy }, { sx, sxx, sxy }, { sy, sxy, syy } };
            var sol = Solve3(M, [sv, sxv, syv]);
            if (sol == null) break;
            p = sol;
            var dev = v.Select((z, i) => Math.Abs(z - PlaneAt(p, i % w, i / w))).ToArray();
            double mad = Robust.Median(dev);
            if (mad <= 0) break;
            for (int i = 0; i < v.Length; i++) use[i] = dev[i] <= 4 * 1.4826 * mad;
        }
        return p;
    }

    private static double PlaneAt(double[] p, double x, double y) => p[0] + p[1] * x + p[2] * y;

    private static double[]? Solve3(double[,] m, double[] b)
    {
        double det(double[,] a) =>
            a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0]) + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        double d = det(m);
        if (Math.Abs(d) < 1e-12) return null;
        var r = new double[3];
        for (int c = 0; c < 3; c++)
        {
            var t = (double[,])m.Clone();
            for (int k = 0; k < 3; k++) t[k, c] = b[k];
            r[c] = det(t) / d;
        }
        return r;
    }

    private static float[] MedianFilter3(float[] a, int w, int h)
    {
        var o = new float[a.Length];
        Span<float> buf = stackalloc float[9];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int k = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                        buf[k++] = a[yy * w + xx];
                    }
                var s = buf[..k];
                s.Sort();
                o[y * w + x] = k % 2 == 1 ? s[k / 2] : (s[k / 2 - 1] + s[k / 2]) / 2;
            }
        return o;
    }
}

/// <summary>ロバストな統計。</summary>
public static class Robust
{
    public static double MedianSorted(ReadOnlySpan<float> s)
        => s.Length == 0 ? 0 : s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2.0;

    public static double Median(IEnumerable<double> values)
    {
        var a = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
        if (a.Length == 0) return double.NaN;
        return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }

    /// <summary>σ クリップした中央値と σ（MAD×1.4826）。</summary>
    public static (double Median, double Sigma) SigmaClippedMedian(float[] v, double kappa, int iterations)
    {
        if (v.Length == 0) return (0, 0);
        Array.Sort(v);
        int lo = 0, hi = v.Length;   // [lo, hi)
        double med = 0, sigma = 0;
        for (int it = 0; it < iterations; it++)
        {
            var span = v.AsSpan(lo, hi - lo);
            med = MedianSorted(span);
            var dev = new float[span.Length];
            for (int i = 0; i < span.Length; i++) dev[i] = Math.Abs(span[i] - (float)med);
            Array.Sort(dev);
            sigma = 1.4826 * MedianSorted(dev);
            if (sigma <= 0) break;
            int nlo = lo, nhi = hi;
            while (nlo < nhi && v[nlo] < med - kappa * sigma) nlo++;
            while (nhi > nlo && v[nhi - 1] > med + kappa * sigma) nhi--;
            if (nlo == lo && nhi == hi) break;
            lo = nlo; hi = nhi;
        }
        return (med, sigma);
    }
}
