using AstroPhotoChecker.Core.Charts;

namespace AstroPhotoChecker.Tests;

/// <summary>推移グラフの縦の範囲と、線を切る間隔。</summary>
public class GraphScaleTests
{
    [Fact]
    public void YRange_FitsValues_AndLeavesOutThresholdsNotCrossed()
    {
        // FWHM の比が 1.00〜1.08（注意 1.25・警告 1.5 は越えていない）→ 閾値線は範囲に入れない
        var (min, max) = GraphScale.YRange([1.00, 1.04, 1.08], 0.1, higherIsWorse: true, 1.25, 1.5);
        Assert.True(min < 1.00 && min > 0.9);
        Assert.True(max > 1.08 && max < 1.2);
    }

    [Fact]
    public void YRange_IncludesThresholdOnlyWhenCrossed()
    {
        // 注意（1.25）を越えた → 注意の線は入れる。警告（1.5）は越えていないので入れない
        var (_, max) = GraphScale.YRange([1.0, 1.3], 0.1, higherIsWorse: true, 1.25, 1.5);
        Assert.True(max >= 1.3 && max < 1.5);

        // 星の数（低いほど悪い）：注意 0.8 を下回った → 注意の線まで入れる。警告 0.5 は入れない
        var (min, _) = GraphScale.YRange([0.75, 1.0], 0.1, higherIsWorse: false, 0.8, 0.5);
        Assert.True(min <= 0.75 && min > 0.5);

        // 警告まで越えたら、両方の線が入る
        var (min2, _) = GraphScale.YRange([0.4, 1.0], 0.1, higherIsWorse: false, 0.8, 0.5);
        Assert.True(min2 <= 0.4);
    }

    [Fact]
    public void YRange_HasMinimumSpan_AndDriftStaysPositive()
    {
        var (min, max) = GraphScale.YRange([1.0, 1.0], 0.1, true, 1.25, 1.5);
        Assert.Equal(0.1, max - min, 6);
        Assert.Equal(1.0, (min + max) / 2, 6);

        var (dmin, dmax) = GraphScale.YRange([0.01, 0.02], 0.2, true, 0.5, 1.0, floorZero: true);
        Assert.Equal(0, dmin);
        Assert.True(dmax > 0.199);

        var (emin, emax) = GraphScale.YRange([], 0.1, true, 1.25, 1.5);
        Assert.True(emin < 1 && emax > 1);
    }

    [Fact]
    public void GapThreshold_IsFiveTimesTheMedianInterval_AtLeastTenMinutes()
    {
        var t0 = new DateTime(2026, 12, 5, 21, 0, 0);
        // 5 分ごと（途中に 1 時間の中断）→ 中央値 5 分 × 5 = 25 分
        var times = Enumerable.Range(0, 10).Select(i => t0.AddMinutes(5 * i))
            .Concat(Enumerable.Range(0, 10).Select(i => t0.AddMinutes(105 + 5 * i))).ToArray();
        Assert.Equal(TimeSpan.FromMinutes(25), GraphScale.GapThreshold(times));

        // 30 秒ごと → 2.5 分だが、最小の 10 分
        var fast = Enumerable.Range(0, 10).Select(i => t0.AddSeconds(30 * i)).ToArray();
        Assert.Equal(TimeSpan.FromMinutes(10), GraphScale.GapThreshold(fast));
    }
}
