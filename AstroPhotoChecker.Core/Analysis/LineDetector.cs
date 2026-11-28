using OpenCvSharp;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Analysis;

public enum LineKind
{
    /// <summary>種類が分からない線。</summary>
    Unknown,
    /// <summary>人工衛星：細く、明るさが一様で、画面を横切る。</summary>
    Satellite,
    /// <summary>飛行機：明るさが周期的に点滅する、または平行な線が並ぶ。</summary>
    Airplane,
    /// <summary>流星：画面の途中で始まって終わり、明るさが途中で大きく変わる。</summary>
    Meteor,
}

/// <summary>検出した線（座標は解析画像の画素、長さ・幅はセンサーの画素）。</summary>
public sealed record LineFeature
{
    public required double X0 { get; init; }
    public required double Y0 { get; init; }
    public required double X1 { get; init; }
    public required double Y1 { get; init; }
    public required double LengthPx { get; init; }
    public required double WidthPx { get; init; }
    /// <summary>向き（度、x 軸から反時計回り・y は上向き、-90〜90）。</summary>
    public required double AngleDeg { get; init; }
    /// <summary>線の明るさ（背景を引いた値の中央値 ÷ 背景のノイズ）。</summary>
    public required double Snr { get; init; }
    /// <summary>線に沿った明るさのばらつき（変動係数）。</summary>
    public required double Variation { get; init; }
    /// <summary>点滅の周期（センサーの画素、無ければ 0）と、その強さ（自己相関、0〜1）。</summary>
    public required double BlinkPeriodPx { get; init; }
    public required double BlinkStrength { get; init; }
    /// <summary>両端とも画面の端に届いているか（画面を横切っているか）。</summary>
    public required bool CrossesFrame { get; init; }
    /// <summary>平行な線が近くにあるか（飛行機の翼の灯火）。</summary>
    public bool HasParallel { get; init; }
    public required LineKind Kind { get; init; }

    public string KindText => Kind switch
    {
        LineKind.Satellite => "人工衛星",
        LineKind.Airplane => "飛行機",
        LineKind.Meteor => "流星",
        _ => "線状の写り込み",
    };
}

/// <summary>
/// 人工衛星・飛行機・流星の線の検出（計画書 §5.1）。
/// </summary>
/// <remarks>
/// 1. 背景を引いた画像を少しぼかし、ノイズより明るい画素を取り出す。
/// 2. 計測した星を塗りつぶし、小さな塊（星・ノイズ）と太い塊（銀河・星雲）を除いて、細長い塊だけを残す。
/// 3. 確率的 Hough 変換で線分を探し、同じ直線上の線分をつなぐ。
/// 4. 線に沿った明るさを調べ、確かに線があるものだけを残して種類を見分ける。
/// </remarks>
public static class LineDetector
{

    public sealed record Options
    {
        /// <summary>取り出す画素の閾値（ぼかした画像のノイズの何倍か）。</summary>
        public double ThresholdSigma { get; init; } = 2.0;
        /// <summary>残す塊の最小の大きさ（解析画像の画素）。</summary>
        public int MinComponentExtent { get; init; } = 15;
        /// <summary>残す塊の最大の太さ（面積 ÷ 長さ、解析画像の画素）。</summary>
        public double MaxComponentThickness { get; init; } = 12;
        /// <summary>残す塊の最小の細長さ（長さ ÷ 太さ）。</summary>
        public double MinComponentAspect { get; init; } = 4;
        /// <summary>線の最小の長さ（画面の短い辺に対する割合）。</summary>
        public double MinLengthFraction { get; init; } = 0.08;
        /// <summary>線として残す最小の明るさ（ノイズの何倍か）と、線に沿って明るい部分の割合。</summary>
        public double MinSnr { get; init; } = 2.5;
        public double MinCoverage { get; init; } = 0.5;
        /// <summary>点滅とみなす自己相関の強さ。</summary>
        public double BlinkThreshold { get; init; } = 0.35;
        /// <summary>この幅（解析画像の画素）の中で画面の端に沿った線は捨てる（RAW の端の明るい行・列。EOS 40D で確認）。</summary>
        public int BorderPx { get; init; } = 4;
    }

    public static IReadOnlyList<LineFeature> Detect(float[] residual, int w, int h, double noise, IReadOnlyList<StarMeasurement> stars, int binFactor, Options? options = null)
    {
        var o = options ?? new Options();
        if (noise <= 0) return [];

        using var res = OpenCvBridge.PlaneToMat(residual, w, h);
        using var smooth = new Mat();
        Cv2.GaussianBlur(res, smooth, new Size(0, 0), 1.5);
        smooth.GetArray(out float[] sm);
        double smNoise = Robust.SigmaClippedMedian(Sample(sm, 400_000), 3, 5).Sigma;
        if (smNoise <= 0) return [];

        // 1〜2. 明るい画素を取り出し、細長い塊だけを残す。
        //      明るい線は低い閾値では裾まで含まれて太くなるので、閾値を何段階か変えて試し、
        //      どれかの段階で細長く見えた塊を残す（流星・明るい飛行機など）。
        //      星は塗りつぶさない（明るい線の上の山を星として計測していることがあり、塗りつぶすと線が細切れになる）。
        //      星は小さく丸い塊なので形の条件で除かれ、線に重なった星は線の塊の一部になる。
        var bytes = new byte[w * h];
        var cur = new byte[w * h];
        using var bin = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        foreach (double mult in new[] { 1.0, 3.0, 10.0, 30.0 })
        {
            float thr = (float)(o.ThresholdSigma * mult * smNoise);
            int bright = 0;
            for (int i = 0; i < cur.Length; i++) { cur[i] = sm[i] > thr ? (byte)255 : (byte)0; if (cur[i] != 0) bright++; }
            if (bright == 0) break;
            System.Runtime.InteropServices.Marshal.Copy(cur, 0, bin.Data, cur.Length);
            using var labels = new Mat();
            using var stats = new Mat();
            using var cents = new Mat();
            int n = Cv2.ConnectedComponentsWithStats(bin, labels, stats, cents, PixelConnectivity.Connectivity8);
            var keep = new bool[n];
            for (int k = 1; k < n; k++)
            {
                int bw = stats.At<int>(k, (int)ConnectedComponentsTypes.Width);
                int bh = stats.At<int>(k, (int)ConnectedComponentsTypes.Height);
                int area = stats.At<int>(k, (int)ConnectedComponentsTypes.Area);
                double extent = Math.Sqrt((double)bw * bw + (double)bh * bh);
                double thickness = area / extent;
                keep[k] = extent >= o.MinComponentExtent && thickness <= o.MaxComponentThickness && extent / Math.Max(thickness, 0.5) >= o.MinComponentAspect;
            }
            labels.GetArray(out int[] lab);
            for (int i = 0; i < bytes.Length; i++) if (lab[i] > 0 && keep[lab[i]]) bytes[i] = 255;
        }
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bin.Data, bytes.Length);

        // 3. 線分を探してつなぐ
        int minLen = (int)(o.MinLengthFraction * Math.Min(w, h));
        var segs = Cv2.HoughLinesP(bin, 1, Math.PI / 360, Math.Max(25, minLen / 3), minLen / 2, 20);
        var merged = Merge(segs.Select(l => (X0: (double)l.P1.X, Y0: (double)l.P1.Y, X1: (double)l.P2.X, Y1: (double)l.P2.Y)).ToList());

        // 4. 線に沿った明るさを調べる
        var lines = new List<LineFeature>();
        foreach (var m in merged)
        {
            // 画面の端に沿った線（RAW の端の明るい行・列）は捨てる
            int bd = o.BorderPx;
            if ((m.X0 < bd && m.X1 < bd) || (m.Y0 < bd && m.Y1 < bd) || (m.X0 > w - 1 - bd && m.X1 > w - 1 - bd) || (m.Y0 > h - 1 - bd && m.Y1 > h - 1 - bd)) continue;
            double len = Math.Sqrt((m.X1 - m.X0) * (m.X1 - m.X0) + (m.Y1 - m.Y0) * (m.Y1 - m.Y0));
            if (len < minLen) continue;
            var f = Measure(residual, w, h, noise, m, len, binFactor, o);
            if (f != null) lines.Add(f);
        }

        // 人工衛星は画面を横切るので、明るい銀河などで途切れて 2 本に分かれることがある（参考データ M31）。
        // 確認に通った線どうしが同じ直線上（ずれ 4 px・向き 1° 以内）なら、つないで測り直す。測り直して通らなければ別々のまま
        bool joined = true;
        while (joined)
        {
            joined = false;
            for (int i = 0; i < lines.Count && !joined; i++)
                for (int j = i + 1; j < lines.Count && !joined; j++)
                {
                    var a = lines[i]; var b = lines[j];
                    if (AngleDiff(a.AngleDeg, b.AngleDeg) > 1 || PerpDistance(a, b.X0, b.Y0, b.X1, b.Y1) > 4 || Overlaps(a, b)) continue;
                    var ends = new[] { (a.X0, a.Y0), (a.X1, a.Y1), (b.X0, b.Y0), (b.X1, b.Y1) };
                    double best = -1; (double, double) p0 = default, p1 = default;
                    foreach (var e1 in ends)
                        foreach (var e2 in ends)
                        {
                            double d = (e1.Item1 - e2.Item1) * (e1.Item1 - e2.Item1) + (e1.Item2 - e2.Item2) * (e1.Item2 - e2.Item2);
                            if (d > best) { best = d; p0 = e1; p1 = e2; }
                        }
                    var seg = (p0.Item1, p0.Item2, p1.Item1, p1.Item2);
                    var f = Measure(residual, w, h, noise, seg, Math.Sqrt(best), binFactor, o);
                    if (f == null) continue;
                    lines.RemoveAt(j); lines.RemoveAt(i);
                    lines.Add(f);
                    joined = true;
                }
        }

        // 同じ線の重複（太い線の両側のふちが別の線として残る）を 1 本にまとめる
        lines = lines.OrderByDescending(l => l.Snr * l.LengthPx).ToList();
        var unique = new List<LineFeature>();
        foreach (var l in lines)
            if (!unique.Any(u => AngleDiff(u.AngleDeg, l.AngleDeg) < 2 && PerpDistance(u, l.X0, l.Y0, l.X1, l.Y1) < 8 && Overlaps(u, l)))
                unique.Add(l);
        lines = unique;

        // 平行な線（飛行機の翼の灯火は 2〜3 本並ぶ）
        for (int i = 0; i < lines.Count; i++)
            for (int j = 0; j < lines.Count; j++)
            {
                if (i == j) continue;
                if (AngleDiff(lines[i].AngleDeg, lines[j].AngleDeg) > 1.5) continue;
                double d = PerpDistance(lines[i], lines[j].X0, lines[j].Y0, lines[j].X1, lines[j].Y1) * binFactor;
                if (d is > 12 and < 200 && Overlaps(lines[i], lines[j]))
                    lines[i] = lines[i] with { HasParallel = true };
            }

        return lines.Select(l => l with { Kind = Classify(l, o) }).ToList();
    }

    private static LineKind Classify(LineFeature l, Options o)
    {
        // 飛行機：点滅（周期的で、明るさのばらつきも大きい）か、平行な線が並ぶ。
        // 一様な線（ばらつきが小さい）は、線の上の星で弱い周期が見えても人工衛星とする（参考データ test1 0002）
        if ((l.BlinkStrength >= o.BlinkThreshold && l.Variation >= 0.6) || l.HasParallel) return LineKind.Airplane;
        // 流星：途中で始まって終わり、明るさが大きく変わる明るい線。暗い線は、明るい銀河の上を通って
        // ばらつきが大きく見えているだけのことがあるので流星にしない（参考データ M31）
        if (!l.CrossesFrame && l.Variation > 0.45 && l.Snr >= 5) return LineKind.Meteor;
        if (l.Variation <= 0.45) return LineKind.Satellite;
        return LineKind.Unknown;
    }

    private static LineFeature? Measure(float[] r, int w, int h, double noise, (double X0, double Y0, double X1, double Y1) m, double len, int bin, Options o)
    {
        double ux = (m.X1 - m.X0) / len, uy = (m.Y1 - m.Y0) / len;
        double vx = -uy, vy = ux;
        int n = (int)len;
        var prof = new List<double>(n);
        var across = new double[21];   // -10..10 の断面
        int acrossCount = 0;
        for (int k = 0; k <= n; k++)
        {
            double x = m.X0 + ux * k, y = m.Y0 + uy * k;
            // 線の上（±1）と、両脇（±6〜9）の背景
            double on = 0; int cOn = 0;
            for (int q = -1; q <= 1; q++) { if (Sample(r, w, h, x + vx * q, y + vy * q) is { } v) { on += v; cOn++; } }
            var side = new List<double>();
            for (int q = 6; q <= 9; q++)
            {
                if (Sample(r, w, h, x + vx * q, y + vy * q) is { } a) side.Add(a);
                if (Sample(r, w, h, x - vx * q, y - vy * q) is { } b) side.Add(b);
            }
            if (cOn == 0 || side.Count == 0) continue;
            double bg = Robust.Median(side);
            prof.Add(on / cOn - bg);
            for (int q = -10; q <= 10; q++)
                if (Sample(r, w, h, x + vx * q, y + vy * q) is { } v2) across[q + 10] += v2 - bg;
            acrossCount++;
        }
        if (prof.Count < 20) return null;

        // 線の上の星の影響を除くため、中央値でならした断面で調べる
        var smooth = MedianFilter(prof.ToArray(), 9);
        double sigmaOn = noise / Math.Sqrt(3);
        double median = Robust.Median(smooth);
        double snr = median / noise;
        double coverage = smooth.Count(v => v > 1.5 * sigmaOn) / (double)smooth.Length;
        if (snr < o.MinSnr / Math.Sqrt(3) || coverage < o.MinCoverage) return null;

        double mean = smooth.Average();
        double sd = Math.Sqrt(smooth.Average(v => (v - mean) * (v - mean)));
        double variation = mean > 0 ? sd / mean : double.MaxValue;

        // 点滅：平らにならした断面の自己相関で、周期的な山を探す
        var (period, strength) = Periodicity(MedianFilter(prof.ToArray(), 3), mean);

        // 断面の幅（半値幅）
        for (int i = 0; i < across.Length; i++) across[i] /= Math.Max(1, acrossCount);
        double peak = across.Max(), half = peak / 2;
        int width = across.Count(v => v >= half);

        double edge = 0.03 * Math.Min(w, h);
        bool NearEdge(double x, double y) => x < edge || y < edge || x > w - 1 - edge || y > h - 1 - edge;
        double ang = -Math.Atan2(m.Y1 - m.Y0, m.X1 - m.X0) * 180 / Math.PI;
        if (ang <= -90) ang += 180;
        if (ang > 90) ang -= 180;

        return new LineFeature
        {
            X0 = m.X0, Y0 = m.Y0, X1 = m.X1, Y1 = m.Y1,
            LengthPx = len * bin,
            WidthPx = width * bin,
            AngleDeg = ang,
            Snr = snr,
            Variation = variation,
            BlinkPeriodPx = period * bin,
            BlinkStrength = strength,
            CrossesFrame = NearEdge(m.X0, m.Y0) && NearEdge(m.X1, m.Y1),
            Kind = LineKind.Unknown,
        };
    }

    /// <summary>自己相関の最初の山（ずれ 6 画素以上）の位置と高さ。</summary>
    private static (double Period, double Strength) Periodicity(double[] p, double mean)
    {
        int n = p.Length;
        var d = p.Select(v => v - mean).ToArray();
        double var0 = d.Sum(v => v * v);
        if (var0 <= 0) return (0, 0);
        int maxLag = Math.Min(n / 3, 400);
        var ac = new double[maxLag + 1];
        for (int lag = 1; lag <= maxLag; lag++)
        {
            double s = 0;
            for (int i = 0; i + lag < n; i++) s += d[i] * d[i + lag];
            ac[lag] = s / var0 * n / (n - lag);
        }
        // 最初に負になってから後の、最大の山
        int start = 1;
        while (start < maxLag && ac[start] > 0) start++;
        double best = 0; int bestLag = 0;
        for (int lag = Math.Max(start, 6); lag < maxLag; lag++)
            if (ac[lag] > ac[lag - 1] && ac[lag] >= ac[lag + 1] && ac[lag] > best) { best = ac[lag]; bestLag = lag; }
        return (bestLag, Math.Max(0, best));
    }

    private static List<(double X0, double Y0, double X1, double Y1)> Merge(List<(double X0, double Y0, double X1, double Y1)> segs)
    {
        var result = new List<(double X0, double Y0, double X1, double Y1)>();
        var used = new bool[segs.Count];
        // 長い線分から順に、同じ直線上の線分を集める
        var order = Enumerable.Range(0, segs.Count).OrderByDescending(i => Len(segs[i])).ToList();
        foreach (int i in order)
        {
            if (used[i]) continue;
            used[i] = true;
            var s = segs[i];
            double len = Len(s), ux = (s.X1 - s.X0) / len, uy = (s.Y1 - s.Y0) / len;
            double tmin = 0, tmax = len;
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (int j in order)
                {
                    if (used[j]) continue;
                    var t = segs[j];
                    double a1 = Math.Atan2(uy, ux), a2 = Math.Atan2(t.Y1 - t.Y0, t.X1 - t.X0);
                    double da = Math.Abs(Math.IEEERemainder(a1 - a2, Math.PI));
                    if (da > 1.5 * Math.PI / 180) continue;
                    double d0 = Math.Abs((t.X0 - s.X0) * -uy + (t.Y0 - s.Y0) * ux);
                    double d1 = Math.Abs((t.X1 - s.X0) * -uy + (t.Y1 - s.Y0) * ux);
                    if (d0 > 6 || d1 > 6) continue;
                    double p0 = (t.X0 - s.X0) * ux + (t.Y0 - s.Y0) * uy, p1 = (t.X1 - s.X0) * ux + (t.Y1 - s.Y0) * uy;
                    double lo = Math.Min(p0, p1), hi = Math.Max(p0, p1);
                    if (lo > tmax + 80 || hi < tmin - 80) continue;   // 離れすぎた線分はつながない
                    tmin = Math.Min(tmin, lo); tmax = Math.Max(tmax, hi);
                    used[j] = true;
                    changed = true;
                }
            }
            result.Add((s.X0 + ux * tmin, s.Y0 + uy * tmin, s.X0 + ux * tmax, s.Y0 + uy * tmax));
        }
        return result;
    }

    private static double Len((double X0, double Y0, double X1, double Y1) s) => Math.Sqrt((s.X1 - s.X0) * (s.X1 - s.X0) + (s.Y1 - s.Y0) * (s.Y1 - s.Y0));

    private static double AngleDiff(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 180));

    private static double PerpDistance(LineFeature l, double x0, double y0, double x1, double y1)
    {
        double len = Math.Sqrt((l.X1 - l.X0) * (l.X1 - l.X0) + (l.Y1 - l.Y0) * (l.Y1 - l.Y0));
        double nx = -(l.Y1 - l.Y0) / len, ny = (l.X1 - l.X0) / len;
        double mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
        return Math.Abs((mx - l.X0) * nx + (my - l.Y0) * ny);
    }

    private static bool Overlaps(LineFeature a, LineFeature b)
    {
        double len = Math.Sqrt((a.X1 - a.X0) * (a.X1 - a.X0) + (a.Y1 - a.Y0) * (a.Y1 - a.Y0));
        double ux = (a.X1 - a.X0) / len, uy = (a.Y1 - a.Y0) / len;
        double p0 = (b.X0 - a.X0) * ux + (b.Y0 - a.Y0) * uy, p1 = (b.X1 - a.X0) * ux + (b.Y1 - a.Y0) * uy;
        double lo = Math.Min(p0, p1), hi = Math.Max(p0, p1);
        return Math.Min(hi, len) - Math.Max(lo, 0) > 0.3 * Math.Min(len, hi - lo);
    }

    private static double[] MedianFilter(double[] a, int win)
    {
        int r = win / 2;
        var o = new double[a.Length];
        var buf = new List<double>(win);
        for (int i = 0; i < a.Length; i++)
        {
            buf.Clear();
            for (int k = Math.Max(0, i - r); k <= Math.Min(a.Length - 1, i + r); k++) buf.Add(a[k]);
            buf.Sort();
            o[i] = buf[buf.Count / 2];
        }
        return o;
    }

    private static double? Sample(float[] r, int w, int h, double x, double y)
    {
        int xi = (int)Math.Round(x), yi = (int)Math.Round(y);
        if (xi < 0 || yi < 0 || xi >= w || yi >= h) return null;
        return r[yi * w + xi];
    }

    private static float[] Sample(float[] a, int max)
    {
        int step = Math.Max(1, a.Length / max);
        var s = new float[(a.Length + step - 1) / step];
        for (int i = 0, k = 0; i < a.Length; i += step, k++) s[k] = a[i];
        return s;
    }
}
