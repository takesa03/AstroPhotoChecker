namespace AstroPhotoChecker.Core.Imaging;

public enum StretchMode
{
    /// <summary>中央値と MAD から自動で決める（PixInsight の STF と同じ考え方）。</summary>
    Auto,
    /// <summary>黒点・中間・白点を指定する。</summary>
    Manual,
    /// <summary>asinh。明るい星の芯を飛ばさずに淡い部分を持ち上げる。</summary>
    Asinh,
    /// <summary>ストレッチなし（飽和の確認用）。</summary>
    Linear,
}

/// <summary>
/// 1チャンネル分のストレッチの値（0〜1 に正規化した値）。
/// 黒点 <see cref="Shadows"/> 以下は 0、白点 <see cref="Highlights"/> 以上は 1、
/// その間をミッドトーン変換関数 MTF(<see cref="Midtone"/>) で曲げる。
/// </summary>
public readonly record struct StretchParams(double Shadows, double Midtone, double Highlights)
{
    public static readonly StretchParams Identity = new(0, 0.5, 1);
}

/// <summary>表示用ストレッチの設定。</summary>
public sealed record StretchSettings
{
    public StretchMode Mode { get; init; } = StretchMode.Auto;
    /// <summary>true: RGB を同じ値で（色のバランスを保つ）、false: チャンネルごと（色かぶりを取る）。</summary>
    public bool Linked { get; init; } = false;
    /// <summary>
    /// オートホワイトバランス：背景を灰色にそろえ、星の平均の色が白になるよう色ごとの強さを合わせる（Linked より優先）。
    /// </summary>
    public bool AutoWhiteBalance { get; init; } = false;
    /// <summary>オートで背景をこの明るさ（0〜1）にする。</summary>
    public double TargetBackground { get; init; } = 0.25;
    /// <summary>オートの黒点：中央値 + この値 × MAD（負の値）。</summary>
    public double ShadowsClipSigma { get; init; } = -2.8;
    /// <summary>asinh の強さ。</summary>
    public double AsinhStretch { get; init; } = 200;
    /// <summary>線形のときの倍率（黒点を引いたあと、この倍率で明るくする）。</summary>
    public double LinearGain { get; init; } = 1;

    /// <summary>
    /// 「明るさ」（0.02〜0.8、既定 0.25）から、方式ごとの値を決める。
    /// オート：背景の明るさそのもの。asinh：強さ 200 × 10^((明るさ − 0.25) × 6)。線形：倍率 4 × 10^((明るさ − 0.25) × 3)（0.02 で約 0.8 倍、0.6 で約 45 倍）。
    /// </summary>
    public static StretchSettings FromBrightness(StretchMode mode, double brightness, bool linked, bool autoWhiteBalance) => new()
    {
        Mode = mode,
        Linked = linked,
        AutoWhiteBalance = autoWhiteBalance,
        TargetBackground = brightness,
        AsinhStretch = 200 * Math.Pow(10, (brightness - 0.25) * 6),
        LinearGain = 4 * Math.Pow(10, (brightness - 0.25) * 3),
    };
    /// <summary>手動のときの値（全チャンネル共通）。</summary>
    public StretchParams Manual { get; init; } = StretchParams.Identity;
}

/// <summary>
/// 表示用のストレッチ。**表示用のコピーにだけ**かけ、元データ（<see cref="ImageData"/>）は変更しない。
/// 判定・計測はストレッチ前のデータで行う。
/// </summary>
public static class Stretch
{
    /// <summary>ミッドトーン変換関数。MTF(m, x)：m=0.5 で恒等、m が小さいほど持ち上がる。</summary>
    public static double Mtf(double m, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        if (m == x) return 0.5;
        return (m - 1) * x / ((2 * m - 1) * x - m);
    }

    /// <summary>チャンネルごとの中央値と MAD（正規化した値、間引いて計算）。</summary>
    public static (double Median, double Mad)[] ChannelStats(ImageData img, int maxSamples = 1_000_000)
    {
        var res = new (double, double)[img.Channels];
        for (int c = 0; c < img.Channels; c++)
        {
            var p = img.Planes[c];
            int step = Math.Max(1, p.Length / maxSamples);
            var s = new float[(p.Length + step - 1) / step];
            int n = 0;
            for (int i = 0; i < p.Length; i += step)
            {
                float v = p[i];
                if (!float.IsNaN(v)) s[n++] = v / img.WhiteLevel;
            }
            Array.Resize(ref s, n);
            double med = Median(s);
            for (int i = 0; i < s.Length; i++) s[i] = Math.Abs(s[i] - (float)med);
            double mad = Median(s);
            res[c] = (med, mad);
        }
        return res;
    }

    /// <summary>オートストレッチの値を求める（チャンネル数分。Linked なら全て同じ値）。</summary>
    public static StretchParams[] ComputeAuto(ImageData img, StretchSettings s)
    {
        var stats = ChannelStats(img);
        if (s.AutoWhiteBalance && stats.Length == 3 && WhiteBalanceGains(img, stats) is { } gains)
            return BalancedAuto(stats, gains, s);
        if (s.Linked && stats.Length > 1)
        {
            double med = stats.Average(t => t.Median), mad = stats.Average(t => t.Mad);
            var p = AutoFor(med, mad, s);
            return Enumerable.Repeat(p, stats.Length).ToArray();
        }
        return stats.Select(t => AutoFor(t.Median, t.Mad, s)).ToArray();
    }

    /// <summary>
    /// 色ごとの強さ（緑を 1）。明るいが飽和していない画素（星）で、背景を引いた明るさの平均がそろうようにする。
    /// 星が少なすぎるときは null（背景だけ合わせる方式になる）。
    /// </summary>
    public static double[]? WhiteBalanceGains(ImageData img, (double Median, double Mad)[] stats, int maxSamples = 2_000_000)
    {
        int n = img.Width * img.Height;
        int step = Math.Max(1, n / maxSamples);
        float wl = img.WhiteLevel;
        var lum = new List<(float L, int I)>(n / step + 1);
        for (int i = 0; i < n; i += step)
        {
            float r = img.Planes[0][i] / wl, g = img.Planes[1][i] / wl, b = img.Planes[2][i] / wl;
            if (r >= 0.95f || g >= 0.95f || b >= 0.95f || float.IsNaN(r + g + b)) continue;   // 飽和した星は色が白く飛ぶので除く
            lum.Add(((float)((r - stats[0].Median) + (g - stats[1].Median) + (b - stats[2].Median)), i));
        }
        if (lum.Count < 1000) return null;
        lum.Sort((a, c) => c.L.CompareTo(a.L));
        int take = Math.Max(50, lum.Count / 200);   // 明るい方から 0.5 %
        // 背景のノイズより十分明るいものだけ
        double noise = 1.4826 * (stats[0].Mad + stats[1].Mad + stats[2].Mad);
        var sum = new double[3];
        int used = 0;
        foreach (var (L, i) in lum.Take(take))
        {
            if (L < 10 * noise) break;
            for (int c = 0; c < 3; c++) sum[c] += img.Planes[c][i] / wl - stats[c].Median;
            used++;
        }
        if (used < 30 || sum.Any(v => v <= 0)) return null;
        return [Math.Clamp(sum[1] / sum[0], 0.25, 4), 1, Math.Clamp(sum[1] / sum[2], 0.25, 4)];
    }

    /// <summary>
    /// 色ごとの強さ g で合わせた明るさ u = 緑の背景 + (x − 背景) × g に共通のオートストレッチをかけ、
    /// それを色ごとの黒点・白点に直す（共通のミッドトーン）。
    /// </summary>
    private static StretchParams[] BalancedAuto((double Median, double Mad)[] stats, double[] g, StretchSettings s)
    {
        double bRef = stats[1].Median;
        double mad = Enumerable.Range(0, 3).Average(c => stats[c].Mad * g[c]);
        var p = AutoFor(bRef, mad, s);
        double c0 = p.Shadows, range = p.Highlights - p.Shadows;
        return Enumerable.Range(0, 3).Select(c =>
        {
            double sh = stats[c].Median + (c0 - bRef) / g[c];
            return new StretchParams(sh, p.Midtone, sh + range / g[c]);
        }).ToArray();
    }

    private static StretchParams AutoFor(double median, double mad, StretchSettings s)
    {
        double madN = 1.4826 * mad;
        double c0 = Math.Clamp(median + s.ShadowsClipSigma * madN, 0, 1);
        double x = median - c0;
        if (median >= 1 || x <= 0) return new StretchParams(c0, 0.5, 1);
        double range = 1 - c0;
        // 黒点を引いたあとの中央値 x/range が TargetBackground に写るミッドトーン
        double m = Mtf(s.TargetBackground, x / range);
        return new StretchParams(c0, Math.Clamp(m, 1e-6, 1 - 1e-6), 1);
    }

    /// <summary>設定に従ってストレッチの値を決める（Auto 以外もここで揃える）。</summary>
    public static StretchParams[] Resolve(ImageData img, StretchSettings s) => s.Mode switch
    {
        StretchMode.Auto => ComputeAuto(img, s),
        StretchMode.Manual => Enumerable.Repeat(s.Manual, img.Channels).ToArray(),
        StretchMode.Asinh => ComputeAuto(img, s with { TargetBackground = 0.5 }).Select(p => p with { Midtone = 0.5 }).ToArray(),
        // 線形：黒点と色の合わせ方（背景・オート WB）はオートと同じ値を使い、ミッドトーンは使わない（倍率だけ）
        StretchMode.Linear => ComputeAuto(img, s).Select(p => p with { Midtone = 0.5 }).ToArray(),
        _ => Enumerable.Repeat(StretchParams.Identity, img.Channels).ToArray(),
    };

    /// <summary>1つの値（正規化済み）を表示用の 0〜1 に変換する。</summary>
    public static double Apply(double x, StretchParams p, StretchMode mode, double asinhStretch, double linearGain = 1)
    {
        double range = p.Highlights - p.Shadows;
        double t = range > 0 ? Math.Clamp((x - p.Shadows) / range, 0, 1) : 0;
        return mode switch
        {
            StretchMode.Asinh => Math.Asinh(asinhStretch * t) / Math.Asinh(asinhStretch),
            StretchMode.Linear => Math.Clamp(t * linearGain, 0, 1),
            _ => Mtf(p.Midtone, t),
        };
    }

    /// <summary>
    /// 表示用の 8bit 画像（BGR の順に並んだ配列、またはグレー）を作る。
    /// 変換は 4096 段階の参照テーブルで行う。
    /// </summary>
    public static byte[] ToDisplay8(ImageData img, StretchParams[] ps, StretchSettings s)
    {
        const int LutSize = 4096;
        int ch = img.Channels;
        var luts = new byte[ch][];
        for (int c = 0; c < ch; c++)
        {
            var lut = new byte[LutSize + 1];
            for (int i = 0; i <= LutSize; i++)
                lut[i] = (byte)Math.Round(255 * Apply((double)i / LutSize, ps[Math.Min(c, ps.Length - 1)], s.Mode, s.AsinhStretch, s.LinearGain));
            luts[c] = lut;
        }

        int n = img.Width * img.Height;
        var dst = new byte[n * ch];
        float k = LutSize / img.WhiteLevel;
        Parallel.For(0, img.Height, y =>
        {
            for (int c = 0; c < ch; c++)
            {
                var p = img.Planes[c];
                var lut = luts[c];
                int dc = ch == 3 ? 2 - c : 0;   // RGB → BGR
                for (int x = 0, i = y * img.Width; x < img.Width; x++, i++)
                {
                    float v = p[i] * k;
                    int li = float.IsNaN(v) || v <= 0 ? 0 : v >= LutSize ? LutSize : (int)(v + 0.5f);
                    dst[i * ch + dc] = lut[li];
                }
            }
        });
        return dst;
    }

    private static double Median(float[] a)
    {
        if (a.Length == 0) return 0;
        var copy = (float[])a.Clone();
        int k = copy.Length / 2;
        return QuickSelect(copy, k);
    }

    private static float QuickSelect(float[] a, int k)
    {
        int lo = 0, hi = a.Length - 1;
        var rnd = new Random(1);
        while (lo < hi)
        {
            float pivot = a[rnd.Next(lo, hi + 1)];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (k <= j) hi = j;
            else if (k >= i) lo = i;
            else return a[k];
        }
        return a[k];
    }
}
