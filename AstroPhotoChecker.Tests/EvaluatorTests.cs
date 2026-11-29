using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Storage;
using AstroPhotoChecker.Core.Synthetic;

namespace AstroPhotoChecker.Tests;

public class EvaluatorTests
{
    private static readonly FrameAnalyzer Analyzer = new();

    private static FrameAnalysis Frame(string name, SyntheticOptions o, string? filter = null, int minute = 0)
    {
        var (img, _) = SyntheticStarField.Generate(o with { Bayer = BayerPattern.RGGB });
        var h = new FitsHeader();
        h.Add(new HeaderCard("DATE-OBS", new DateTime(2026, 7, 10, 13, minute, 0).ToString("yyyy-MM-ddTHH:mm:ss"), null, true));
        h.Add(new HeaderCard("EXPTIME", "60", null, false));
        h.Add(new HeaderCard("BAYERPAT", "RGGB", null, true));
        if (filter != null) h.Add(new HeaderCard("FILTER", filter, null, true));
        return Analyzer.Analyze(new LoadedImage(Path.Combine(Path.GetTempPath(), name), ImageFormat.Fits, img, h));
    }

    [Fact]
    public void Sequence_DetectsEachAbnormality()
    {
        var ev = new FrameEvaluator();
        var b = new SyntheticOptions();
        Assert.True(ev.Evaluate(Frame("0.fits", b with { NoiseSeed = 1 })).IsReference);
        Assert.Equal(CheckLevel.Normal, ev.Evaluate(Frame("1.fits", b with { NoiseSeed = 2, ShiftX = 7, ShiftY = -4 })).Level);

        var trail = ev.Evaluate(Frame("2.fits", b with { NoiseSeed = 3, TrailLengthPx = 8, TrailAngleDeg = 90 }));
        Assert.True(trail.Level == CheckLevel.Warning, string.Join(" / ", trail.Reasons) + " " + string.Join(",", trail.RatioToReference.Select(kv => $"{kv.Key}={kv.Value:F2}")));
        Assert.Contains(trail.Reasons, r => r.Contains("流れ"));

        var cloud = ev.Evaluate(Frame("3.fits", b with { NoiseSeed = 4, Transmission = 0.3, Background = 3500 }));
        Assert.Equal(CheckLevel.Warning, cloud.Level);
        Assert.Contains(cloud.Reasons, r => r.Contains("暗く"));
        Assert.Contains(cloud.Reasons, r => r.Contains("背景"));

        var defocus = ev.Evaluate(Frame("4.fits", b with { NoiseSeed = 5, FwhmPx = 6 }));
        Assert.Contains(defocus.Reasons, r => r.Contains("FWHM"));

        // 異常なフレームは基準に取り込まないので、次の正常フレームは正常のまま
        Assert.Equal(CheckLevel.Normal, ev.Evaluate(Frame("5.fits", b with { NoiseSeed = 6 })).Level);
    }

    [Fact]
    public void FilterGroups_HaveSeparateReferences()
    {
        var ev = new FrameEvaluator();
        var b = new SyntheticOptions();
        Assert.True(ev.Evaluate(Frame("l.fits", b with { NoiseSeed = 1 }, "L")).IsReference);
        // Hα は星が暗く少ないが、別グループなので基準になる（L と比べない）
        Assert.True(ev.Evaluate(Frame("ha.fits", b with { NoiseSeed = 2, Transmission = 0.2 }, "Ha")).IsReference);
        Assert.Equal(CheckLevel.Normal, ev.Evaluate(Frame("ha2.fits", b with { NoiseSeed = 3, Transmission = 0.2 }, "Ha")).Level);
    }

    [Fact]
    public void NoStars_IsWarning()
    {
        var ev = new FrameEvaluator();
        var r = ev.Evaluate(Frame("empty.fits", new SyntheticOptions { StarCount = 0 }));
        Assert.Equal(CheckLevel.Warning, r.Level);
        Assert.False(r.IsReference);
    }

    [Fact]
    public void Journal_WritesRelativePaths_AndReadsLatest()
    {
        using var dir = new TempDir();
        var journal = new FrameJournal(dir.Path);
        var ev = new FrameEvaluator();
        var a = Frame("x.fits", new SyntheticOptions()) with { FilePath = dir.File("sub/x.fits") };
        var r = ev.Evaluate(a);
        journal.Append(journal.CreateRecord(a, r, 0));
        journal.Append(journal.CreateRecord(a, r with { Level = CheckLevel.Caution, Reasons = ["再判定"] }, 0));

        var recs = journal.ReadLatest();
        var rec = Assert.Single(recs);
        Assert.Equal("sub/x.fits", rec.File);
        Assert.Equal(1, rec.Level);
        Assert.Equal("再判定", rec.Reasons[0]);
        Assert.True(rec.Metrics["stars.fwhmPx"] > 0);
        // 日本語はそのまま書かれる
        Assert.Contains("再判定", File.ReadAllText(journal.JournalPath));

        var csv = dir.File("out.csv");
        FrameJournal.ExportCsv(recs, csv);
        var lines = File.ReadAllLines(csv);
        Assert.Equal(2, lines.Length);
        Assert.Contains("stars.fwhmPx", lines[0]);
    }

    [Fact]
    public void TrailedReference_ComparesFwhmByMinorAxis()
    {
        // 基準が流れている（伸び 1.4 以上）。次も同じだけ流れていて、星そのものが約 4 割太い
        var ev = new FrameEvaluator();
        var b = new SyntheticOptions { TrailLengthPx = 6, TrailAngleDeg = 30 };
        var refA = Frame("t0.fits", b with { NoiseSeed = 11 });
        var r0 = ev.Evaluate(refA);
        Assert.True(r0.IsReference);
        Assert.Contains(r0.Reasons, x => x.Contains("基準フレームの星が流れている"));

        var fat = Frame("t1.fits", b with { NoiseSeed = 12, FwhmPx = 5.0 }, minute: 3);
        var r1 = ev.Evaluate(fat);
        double gmRatio = fat.FwhmPx / refA.FwhmPx, minorRatio = fat.FwhmMinorPx / refA.FwhmMinorPx;
        var msg = $"gm {gmRatio:F2} minor {minorRatio:F2} / {string.Join(" / ", r1.Reasons)}";
        Assert.True(gmRatio < 1.25, msg);        // 相乗平均では見逃す
        Assert.True(minorRatio >= 1.25, msg);    // 短径なら太い
        Assert.Contains(r1.Reasons, x => x.Contains("星像が太い") && x.Contains("短径"));
    }

    [Fact]
    public void AfterAutofocus_BetterFrameReplacesReference()
    {
        var ev = new FrameEvaluator();
        var b = new SyntheticOptions { FwhmPx = 4.5 };
        Assert.True(ev.Evaluate(Frame("a0.fits", b with { NoiseSeed = 21 })).IsReference);
        for (int i = 1; i <= 4; i++) ev.Evaluate(Frame($"a{i}.fits", b with { NoiseSeed = 21 + i }, minute: i * 3));
        // 見直しの期間を過ぎると、良いフレームが来ても基準は替わらない
        Assert.False(ev.Evaluate(Frame("a5.fits", b with { NoiseSeed = 30, FwhmPx = 3.5 }, minute: 15)).IsReference);
        // オートフォーカスのあとは替わる
        ev.RestartReferenceWarmup();
        var r = ev.Evaluate(Frame("a6.fits", b with { NoiseSeed = 31, FwhmPx = 3.5 }, minute: 18));
        Assert.True(r.IsReference, string.Join(" / ", r.Reasons));
        Assert.Contains(r.Reasons, x => x.StartsWith("基準を更新"));
    }
}
