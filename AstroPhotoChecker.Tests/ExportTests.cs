using AstroPhotoChecker.Core.Storage;

namespace AstroPhotoChecker.Tests;

public class ExportTests
{
    private static FrameRecord Rec(string file, int level, double score, int minute) => new()
    {
        File = file, ObservationTimeUtc = new DateTime(2026, 10, 1, 12, minute, 0, DateTimeKind.Utc), RecordedUtc = DateTime.UtcNow,
        FilterGroup = "OSC", Level = level, Reasons = level > 0 ? ["星が流れている（ガイドエラー）"] : [],
        Capture = new Dictionary<string, string?> { ["exposureSec"] = "180" },
        Metrics = new Dictionary<string, double?> { ["score"] = score, ["stars.fwhmPx"] = 4.0, ["stars.count"] = 500 },
    };

    [Fact]
    public void Accepted_ExcludesWarningsAndRejected()
    {
        var recs = new[] { Rec("a.fits", 0, 100, 0), Rec("b.fits", 1, 80, 3), Rec("c.fits", 2, 30, 6), Rec("d.fits", 0, 95, 9) };
        var rejected = new[] { new FileAction { TimeUtc = DateTime.UtcNow, Action = "reject", File = "d.fits", To = "_rejected/d.fits" } };
        Assert.Equal(["a.fits", "b.fits"], Exporters.Accepted(recs, rejected).Select(r => r.File));
        Assert.Equal(["a.fits"], Exporters.Accepted(recs, rejected, new ExportOptions { IncludeCaution = false }).Select(r => r.File));
        Assert.Equal(["a.fits"], Exporters.Accepted(recs, rejected, new ExportOptions { MinScore = 90 }).Select(r => r.File));
    }

    [Fact]
    public void DssList_And_Report_AreWritten()
    {
        using var dir = new TempDir();
        foreach (var f in new[] { "a.fits", "b.fits", "c.fits" }) File.WriteAllText(dir.File(f), "x");
        var recs = new[] { Rec("a.fits", 0, 100, 0), Rec("b.fits", 1, 80, 3), Rec("c.fits", 2, 30, 6) };
        var acc = Exporters.Accepted(recs, []);
        Exporters.WriteDssList(dir.File("list.txt"), dir.Path, recs, acc);
        var lines = File.ReadAllLines(dir.File("list.txt"));
        Assert.Equal("DSS file list", lines[0]);
        Assert.Equal("CHECKED\tTYPE\tFILE", lines[1]);
        Assert.Equal(3, lines.Length - 2);
        Assert.StartsWith("0\tlight\t", lines.Single(l => l.EndsWith("c.fits")));

        SessionReport.Write(dir.File("r.html"), "テスト", recs, []);
        var html = File.ReadAllText(dir.File("r.html"));
        Assert.Contains("<svg", html);
        Assert.Contains("ガイド", html);
        Assert.DoesNotContain(dir.Path, html);   // フォルダのパスは載せない
    }

    [Fact]
    public void SessionComparison_Summarizes_AndWritesFiles()
    {
        var recs = new[] { Rec("a.fits", 0, 100, 0), Rec("b.fits", 1, 80, 3), Rec("c.fits", 2, 30, 6), Rec("d.fits", 0, 95, 9) };
        var s = SessionComparison.Summarize("night1", recs);
        Assert.Equal(4, s.Frames);
        Assert.Equal(1, s.Cautions);
        Assert.Equal(1, s.Warnings);
        Assert.Equal(0.5, s.NormalRatio);
        Assert.Equal(12, s.ExposureMin);
        Assert.Equal(4.0, s.FwhmPx);
        using var d = new TempDir();
        SessionComparison.WriteHtml(d.File("c.html"), "比較", [s]);
        SessionComparison.WriteCsv(d.File("c.csv"), [s]);
        Assert.Contains("night1", File.ReadAllText(d.File("c.html")));
        Assert.Equal(2, File.ReadAllLines(d.File("c.csv")).Length);
    }
}
