using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Storage;
using AstroPhotoChecker.Core.Synthetic;

namespace AstroPhotoChecker.Tests;

/// <summary>解析結果の保存（監視を始め直したときに画像を読み直さないため）。</summary>
public class AnalysisCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "apc_cache_test_" + Guid.NewGuid().ToString("N"));

    public AnalysisCacheTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private (string Path, FrameAnalysis A) Frame(string name, int seed)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "dummy " + seed);   // 中身は使わない（大きさと更新時刻だけ見る）
        var (img, _) = SyntheticStarField.Generate(new SyntheticOptions { NoiseSeed = seed, TrailLengthPx = 3, Bayer = BayerPattern.RGGB });
        var a = new FrameAnalyzer().Analyze(new LoadedImage(path, ImageFormat.Fits, img, new FitsHeader()));
        return (path, a);
    }

    [Fact]
    public void RoundTrip_GivesSameJudgement()
    {
        var cache = new AnalysisCache(Path.Combine(_dir, "cache"), "sig");
        var (p1, a1) = Frame("a.fits", 21);
        var (p2, a2) = Frame("b.fits", 22);
        cache.Save(a1);
        cache.Save(a2);

        var b1 = cache.TryLoad(p1);
        var b2 = cache.TryLoad(p2);
        Assert.NotNull(b1);
        Assert.NotNull(b2);
        Assert.Equal(a1.Stars.Count, b1!.Stars.Count);
        Assert.Equal(a1.FwhmPx, b1.FwhmPx);
        Assert.Equal(a1.FwhmMinorPx, b1.FwhmMinorPx);
        Assert.Equal(a1.Capture.ObservationTimeUtc, b1.Capture.ObservationTimeUtc);
        Assert.Equal(a1.Capture.FilterGroup, b1.Capture.FilterGroup);
        Assert.Equal(a1.Lines.Count, b1.Lines.Count);

        // 同じ判定になる（位置合わせ・星像の比較に必要なものが残っている）
        var e1 = new FrameEvaluator(new CheckThresholds());
        e1.Evaluate(a1);
        var r1 = e1.Evaluate(a2);
        var e2 = new FrameEvaluator(new CheckThresholds());
        e2.Evaluate(b1);
        var r2 = e2.Evaluate(b2!);
        Assert.Equal(r1.Level, r2.Level);
        Assert.Equal(r1.Reasons, r2.Reasons);
        Assert.Equal(r1.Position?.Matched, r2.Position?.Matched);
    }

    [Fact]
    public void ChangedFile_OrChangedConditions_AreNotUsed()
    {
        var root = Path.Combine(_dir, "cache");
        var (p, a) = Frame("c.fits", 23);
        new AnalysisCache(root, "sig").Save(a);

        Assert.Null(new AnalysisCache(root, "other").TryLoad(p));   // 条件が違う
        File.AppendAllText(p, "more");                               // ファイルが変わった
        Assert.Null(new AnalysisCache(root, "sig").TryLoad(p));
    }

    [Fact]
    public void Folders_GetSeparateDirectories()
    {
        Assert.NotEqual(AnalysisCache.DirectoryFor("r", @"D:\a"), AnalysisCache.DirectoryFor("r", @"D:\b"));
        Assert.Equal(AnalysisCache.DirectoryFor("r", @"D:\a\"), AnalysisCache.DirectoryFor("r", @"d:\A"));
    }
}
