using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Synthetic;

/// <summary>合成星野画像の条件。正常なフレームと、各種の異常（流れ・二重像・ドリフト・人工衛星・雲）を作れる。</summary>
public sealed record SyntheticOptions
{
    public int Width { get; init; } = 1600;
    public int Height { get; init; } = 1072;
    /// <summary>星の並び（空の上の位置と明るさ）を決める乱数の種。同じ値なら同じ星空になる。</summary>
    public int SkySeed { get; init; } = 1;
    /// <summary>ノイズの乱数の種（フレームごとに変える）。</summary>
    public int NoiseSeed { get; init; } = 1;
    public int StarCount { get; init; } = 400;
    /// <summary>最も明るい星の総フラックス（ADU）。</summary>
    public double MaxStarFlux { get; init; } = 400_000;
    public double MinStarFlux { get; init; } = 2_000;
    public double FwhmPx { get; init; } = 3.5;
    public double MoffatBeta { get; init; } = 3.0;
    public double Background { get; init; } = 1500;
    /// <summary>背景の勾配（画面の左端から右端までの増分、ADU）。</summary>
    public double BackgroundGradient { get; init; }
    public double ReadNoise { get; init; } = 8;
    /// <summary>e-/ADU。ショットノイズの計算用。</summary>
    public double GainElectronsPerAdu { get; init; } = 1.0;
    public BayerPattern Bayer { get; init; } = BayerPattern.None;

    /// <summary>位置のずれ（ディザリング・ドリフト）。px。</summary>
    public double ShiftX { get; init; }
    public double ShiftY { get; init; }
    /// <summary>画面中央を軸にした回転（度）。</summary>
    public double RotationDeg { get; init; }

    /// <summary>露出中の流れの長さ（px）と向き（度、x 軸から反時計回り）。</summary>
    public double TrailLengthPx { get; init; }
    public double TrailAngleDeg { get; init; }

    /// <summary>二重像：露出の途中で跳んだ量（px）。</summary>
    public double DoubleOffsetX { get; init; }
    public double DoubleOffsetY { get; init; }
    /// <summary>二重像：跳んだ後の位置にいた時間の割合（0〜1）。</summary>
    public double DoubleFraction { get; init; }

    /// <summary>雲などによる星の減光（1 = 減光なし）。</summary>
    public double Transmission { get; init; } = 1.0;

    /// <summary>人工衛星などの線（端から端まで）。null なら無し。</summary>
    public (double X0, double Y0, double X1, double Y1, double Brightness, double WidthPx)? Line { get; init; }

    /// <summary>線状の写り込み（人工衛星・飛行機・流星）。<see cref="Line"/> より細かく指定できる。</summary>
    public IReadOnlyList<SyntheticLine> Lines { get; init; } = [];
}

/// <summary>
/// 合成する線。端から端まで、ガウス型の断面で描く。
/// <see cref="BlinkPeriodPx"/> が正なら、その間隔で明るさが点滅する（飛行機の衝突防止灯）。
/// <see cref="MeteorProfile"/> なら、途中で明るくなって消える（流星）。
/// </summary>
public sealed record SyntheticLine(double X0, double Y0, double X1, double Y1, double Brightness, double WidthPx)
{
    public double BlinkPeriodPx { get; init; }
    /// <summary>点滅で明るい部分の割合（0〜1）と、暗い部分の明るさ（Brightness に対する比）。</summary>
    public double BlinkDuty { get; init; } = 0.3;
    public double BlinkLow { get; init; } = 0.15;
    public bool MeteorProfile { get; init; }
}

/// <summary>合成した星の正解（画像上の位置と総フラックス）。</summary>
public sealed record StarTruth(double X, double Y, double Flux);

/// <summary>
/// 合成星野画像のジェネレーター。星像は Moffat 関数。
/// 手元の参考データだけでは作れない条件（決まった量のずれ・流れ・二重像など）の回帰テストに使う。
/// </summary>
public static class SyntheticStarField
{
    public static (ImageData Image, IReadOnlyList<StarTruth> Stars) Generate(SyntheticOptions o)
    {
        int w = o.Width, h = o.Height;
        var img = new double[w * h];
        var skyRng = new Random(o.SkySeed);

        // 星の並び：画面より一回り広い範囲に置く（ずれ・回転で入ってくる星もあるように）
        double margin = 0.15;
        var stars = new List<StarTruth>();
        double cx = w / 2.0, cy = h / 2.0;
        double rot = o.RotationDeg * Math.PI / 180, cr = Math.Cos(rot), sr = Math.Sin(rot);
        var colors = new List<double[]>();
        for (int i = 0; i < o.StarCount; i++)
        {
            double sx = (skyRng.NextDouble() * (1 + 2 * margin) - margin) * w;
            double sy = (skyRng.NextDouble() * (1 + 2 * margin) - margin) * h;
            // 明るさはべき分布（暗い星ほど多い）
            double u = skyRng.NextDouble();
            double flux = o.MinStarFlux * Math.Pow(o.MaxStarFlux / o.MinStarFlux, Math.Pow(u, 3));
            double tint = skyRng.NextDouble();
            colors.Add([0.8 + 0.4 * tint, 1.0, 1.2 - 0.4 * tint]);

            double dx = sx - cx, dy = sy - cy;
            double x = cx + cr * dx - sr * dy + o.ShiftX;
            double y = cy + sr * dx + cr * dy + o.ShiftY;
            stars.Add(new StarTruth(x, y, flux * o.Transmission));
        }

        double alpha = o.FwhmPx / (2 * Math.Sqrt(Math.Pow(2, 1 / o.MoffatBeta) - 1));
        double norm = (o.MoffatBeta - 1) / (Math.PI * alpha * alpha);
        int radius = (int)Math.Ceiling(o.FwhmPx * 4 + Math.Max(o.TrailLengthPx, Math.Abs(o.DoubleOffsetX) + Math.Abs(o.DoubleOffsetY)));

        // 露出中の星の位置（重み付きの点列）
        var path = new List<(double Dx, double Dy, double W)>();
        if (o.TrailLengthPx > 0)
        {
            int k = Math.Max(2, (int)Math.Ceiling(o.TrailLengthPx * 2));
            double a = o.TrailAngleDeg * Math.PI / 180;
            for (int i = 0; i < k; i++)
            {
                double t = (double)i / (k - 1) - 0.5;
                path.Add((t * o.TrailLengthPx * Math.Cos(a), -t * o.TrailLengthPx * Math.Sin(a), 1.0 / k));
            }
        }
        else path.Add((0, 0, 1));
        if (o.DoubleFraction > 0)
        {
            var first = path.Select(p => (p.Dx, p.Dy, p.W * (1 - o.DoubleFraction))).ToList();
            var second = path.Select(p => (p.Dx + o.DoubleOffsetX, p.Dy + o.DoubleOffsetY, p.W * o.DoubleFraction));
            path = first.Concat(second).ToList();
        }

        var colorMask = o.Bayer == BayerPattern.None ? null : BayerInfo.ColorIndexes(o.Bayer);
        for (int s = 0; s < stars.Count; s++)
        {
            var st = stars[s];
            if (st.X < -radius || st.Y < -radius || st.X > w + radius || st.Y > h + radius) continue;
            int x0 = Math.Max(0, (int)st.X - radius), x1 = Math.Min(w - 1, (int)st.X + radius);
            int y0 = Math.Max(0, (int)st.Y - radius), y1 = Math.Min(h - 1, (int)st.Y + radius);
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double v = 0;
                foreach (var (pdx, pdy, pw) in path)
                {
                    double rx = x - (st.X + pdx), ry = y - (st.Y + pdy);
                    double r2 = (rx * rx + ry * ry) / (alpha * alpha);
                    v += pw * norm * Math.Pow(1 + r2, -o.MoffatBeta);
                }
                double c = colorMask == null ? 1 : colors[s][colorMask[(y & 1) * 2 + (x & 1)]];
                img[y * w + x] += v * st.Flux * c;
            }
        }

        var lines = o.Lines.ToList();
        if (o.Line is { } l0) lines.Add(new SyntheticLine(l0.X0, l0.Y0, l0.X1, l0.Y1, l0.Brightness, l0.WidthPx));
        foreach (var line in lines)
        {
            double lx = line.X1 - line.X0, ly = line.Y1 - line.Y0;
            double len = Math.Sqrt(lx * lx + ly * ly);
            double sigma = line.WidthPx / 2.3548;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double t = ((x - line.X0) * lx + (y - line.Y0) * ly) / (len * len);
                if (t < 0 || t > 1) continue;
                double px = line.X0 + t * lx - x, py = line.Y0 + t * ly - y;
                double d2 = px * px + py * py;
                if (d2 > 25 * sigma * sigma) continue;
                double b = line.Brightness;
                if (line.BlinkPeriodPx > 0)
                {
                    double phase = (t * len / line.BlinkPeriodPx) % 1.0;
                    b *= phase < line.BlinkDuty ? 1.0 : line.BlinkLow;
                }
                if (line.MeteorProfile) b *= Math.Pow(Math.Sin(Math.PI * t), 2);
                img[y * w + x] += b * Math.Exp(-d2 / (2 * sigma * sigma));
            }
        }

        // 背景とノイズ
        var rng = new Random(o.NoiseSeed);
        var plane = new float[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            double signal = o.Background + o.BackgroundGradient * x / w + img[i];
            double sigma = Math.Sqrt(Math.Max(signal, 0) / o.GainElectronsPerAdu + o.ReadNoise * o.ReadNoise);
            double v = signal + sigma * Gaussian(rng);
            plane[i] = (float)Math.Clamp(Math.Round(v), 0, 65535);
        }

        var truth = stars.Where(s => s.X >= 0 && s.Y >= 0 && s.X < w && s.Y < h).ToList();
        return (new ImageData(w, h, [plane], 65535f, o.Bayer), truth);
    }

    private static double Gaussian(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
