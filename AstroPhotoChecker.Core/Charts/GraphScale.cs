namespace AstroPhotoChecker.Core.Charts;

/// <summary>推移グラフの縦の範囲と、線を切る間隔の計算（画面に依存しない部分）。</summary>
public static class GraphScale
{
    /// <summary>
    /// 線を切る間隔。撮影間隔（中央値）の 5 倍、ただし 10 分以上。
    /// 雲で止めた時間や別の夜のあいだを直線でつながないため。
    /// </summary>
    public static TimeSpan GapThreshold(IReadOnlyList<DateTime> sortedTimes)
    {
        var min = TimeSpan.FromMinutes(10);
        if (sortedTimes.Count < 3) return min;
        var d = new List<long>(sortedTimes.Count - 1);
        for (int i = 1; i < sortedTimes.Count; i++) d.Add((sortedTimes[i] - sortedTimes[i - 1]).Ticks);
        d.Sort();
        var t = TimeSpan.FromTicks(d[d.Count / 2] * 5);
        return t < min ? min : t;
    }

    /// <summary>
    /// 表示中の値の最小〜最大に、上下に幅の 10% の余白を足した縦の範囲（小さな揺れも見えるように）。
    /// 閾値を越えた値（higherIsWorse なら閾値より大きい値、そうでなければ小さい値）があるときだけ、その閾値線も範囲に入れる。
    /// 幅は minSpan 以上（中央を保って広げる）。floorZero なら負にしない（ドリフトの速さ）。
    /// </summary>
    public static (double Min, double Max) YRange(IReadOnlyList<double> values, double minSpan, bool higherIsWorse,
        double caution, double warning, bool floorZero = false, double emptyCenter = 1.0)
    {
        double min, max;
        if (values.Count == 0)
        {
            min = max = floorZero ? 0 : emptyCenter;
        }
        else
        {
            min = values.Min();
            max = values.Max();
            foreach (var th in new[] { caution, warning })
            {
                if (double.IsNaN(th)) continue;
                if (higherIsWorse ? max > th : min < th) { min = Math.Min(min, th); max = Math.Max(max, th); }
            }
            double pad = (max - min) * 0.1;
            min -= pad;
            max += pad;
        }
        if (max - min < minSpan)
        {
            double mid = (min + max) / 2;
            min = mid - minSpan / 2;
            max = mid + minSpan / 2;
        }
        if (floorZero && min < 0)
        {
            max -= min;   // 幅を保ったまま 0 から始める
            min = 0;
        }
        return (min, max);
    }
}
