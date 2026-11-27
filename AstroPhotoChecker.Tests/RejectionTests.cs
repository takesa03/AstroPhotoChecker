using System.Security.Cryptography;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Storage;

namespace AstroPhotoChecker.Tests;

public class RejectionTests
{
    private static FrameRecord Rec(string file, double score, int level = 0, string group = "OSC", params string[] reasons) => new()
    {
        File = file, ObservationTimeUtc = DateTime.UtcNow, RecordedUtc = DateTime.UtcNow, FilterGroup = group,
        Level = level, Reasons = reasons, Categories = reasons.Select(ReasonCategory.Of).Distinct().ToList(),
        Capture = new Dictionary<string, string?>(), Metrics = new Dictionary<string, double?> { ["score"] = score },
    };

    [Fact]
    public void Plan_RejectsWarnings_KeepsMeteor_AndLowScore()
    {
        var recs = new List<FrameRecord>();
        for (int i = 0; i < 10; i++) recs.Add(Rec($"f{i}.fits", 95 + i % 3));
        recs.Add(Rec("plane.fits", 50, 2, "OSC", "飛行機が写っている（長さ 4000 px）"));
        recs.Add(Rec("meteor.fits", 90, 2, "OSC", "流星の可能性（長さ 600 px）"));
        recs.Add(Rec("soft.fits", 60));                 // 相対的に低い
        recs.Add(Rec("ha.fits", 60, 0, "Ha"));          // 別グループ（枚数が少ないので相対判断しない）
        var plan = RejectionPlanner.Plan(recs);
        Assert.Equal(["plane.fits", "soft.fits"], plan.Select(p => p.File).OrderBy(x => x));
        Assert.Equal(ReasonCategory.Airplane, plan.Single(p => p.File == "plane.fits").Category);
        Assert.Equal(ReasonCategory.LowScore, plan.Single(p => p.File == "soft.fits").Category);
    }

    [Fact]
    public void Plan_RelativeCanBeDisabled()
    {
        var recs = Enumerable.Range(0, 10).Select(i => Rec($"f{i}.fits", 95)).Append(Rec("soft.fits", 40)).ToList();
        Assert.Empty(RejectionPlanner.Plan(recs, new RejectionOptions { RejectRelativeLowScore = false }));
        Assert.Single(RejectionPlanner.Plan(recs, new RejectionOptions { RejectRelativeLowScore = false, MinScore = 50 }));
    }

    [Fact]
    public void Mover_RejectAndRestore_WithSidecar_RoundTrip()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("sub"));
        File.WriteAllBytes(dir.File("sub/a.fits"), [1, 2, 3]);
        File.WriteAllText(dir.File("sub/a.xmp"), "x");
        var hash = SHA256.HashData(File.ReadAllBytes(dir.File("sub/a.fits")));
        var m = new FrameMover(dir.Path);

        var dry = m.Reject("sub/a.fits", ReasonCategory.Guiding, true, dryRun: true);
        Assert.False(dry.Done);
        Assert.True(File.Exists(dir.File("sub/a.fits")));

        var r = m.Reject("sub/a.fits", ReasonCategory.Guiding, true, "二重像");
        Assert.True(r.Done);
        Assert.True(File.Exists(dir.File("_rejected/guiding/sub/a.fits")));
        Assert.True(File.Exists(dir.File("_rejected/guiding/sub/a.xmp")));
        Assert.False(File.Exists(dir.File("sub/a.fits")));
        Assert.Single(m.CurrentlyRejected());

        var back = m.Restore("sub/a.fits");
        Assert.True(back.Done);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(dir.File("sub/a.fits"))));
        Assert.True(File.Exists(dir.File("sub/a.xmp")));
        Assert.Empty(m.CurrentlyRejected());
        Assert.False(Directory.Exists(dir.File("_rejected")));   // 空になったフォルダは片づける
    }

    [Fact]
    public void Mover_NeverOverwrites_AndSkipsLockedFiles()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("a.fits"), "new");
        Directory.CreateDirectory(dir.File("_rejected"));
        File.WriteAllText(dir.File("_rejected/a.fits"), "old");
        var m = new FrameMover(dir.Path);
        var r = m.Reject("a.fits", null, false);
        Assert.False(r.Done);
        Assert.Equal("old", File.ReadAllText(dir.File("_rejected/a.fits")));
        Assert.Equal("new", File.ReadAllText(dir.File("a.fits")));

        File.WriteAllText(dir.File("b.fits"), "b");
        using (new FileStream(dir.File("b.fits"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var locked = m.Reject("b.fits", null, false);
            Assert.False(locked.Done);
            Assert.Contains("使用中", locked.Message);
        }
        Assert.True(File.Exists(dir.File("b.fits")));
    }

    [Fact]
    public void Mover_Restore_DoesNotOverwriteNewFile()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("a.fits"), "1");
        var m = new FrameMover(dir.Path);
        Assert.True(m.Reject("a.fits", null, false).Done);
        File.WriteAllText(dir.File("a.fits"), "2");   // 撮影ソフトが同じ名前で書いた
        var r = m.Restore("a.fits");
        Assert.False(r.Done);
        Assert.Equal("2", File.ReadAllText(dir.File("a.fits")));
        Assert.Equal("1", File.ReadAllText(dir.File("_rejected/a.fits")));
    }

    [Fact]
    public void ReasonCategory_MapsEvaluatorReasons()
    {
        Assert.Equal(ReasonCategory.Guiding, ReasonCategory.Of("星が二重になっている（ガイドの跳び、間隔 9.0 px、向き 82°）"));
        Assert.Equal(ReasonCategory.Guiding, ReasonCategory.Of("星が流れている（ガイドエラー、伸び 1.56 倍、向き 81°）"));
        Assert.Equal(ReasonCategory.Focus, ReasonCategory.Of("星像が太い（FWHM 1.48 倍、高度の補正後）"));
        Assert.Equal(ReasonCategory.Sky, ReasonCategory.Of("背景が明るくなった（2.76 倍、薄明・月・光害・雲）"));
        Assert.Equal(ReasonCategory.Position, ReasonCategory.Of("位置が流れ続けている（ドリフト 4.0 px/分）"));
        Assert.Equal(ReasonCategory.Capture, ReasonCategory.Of("露出時間が基準と違う（120 s ／ 基準 180 s）"));
        Assert.Equal(ReasonCategory.Satellite, ReasonCategory.Of("人工衛星が写っている（長さ 761 px）"));
    }
}
