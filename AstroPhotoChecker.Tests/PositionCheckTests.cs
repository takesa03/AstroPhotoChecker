using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Synthetic;
using Xunit.Abstractions;

namespace AstroPhotoChecker.Tests;

public class PositionCheckTests(ITestOutputHelper output)
{
    private static readonly FrameAnalyzer Analyzer = new();
    private static readonly DateTime T0 = new(2026, 7, 10, 13, 0, 0, DateTimeKind.Utc);

    private static FrameAnalysis Frame(int minute, SyntheticOptions o, Action<FitsHeader>? header = null)
    {
        var (img, _) = SyntheticStarField.Generate(o with { Width = 1200, Height = 800, StarCount = 300 });
        var h = new FitsHeader();
        h.Add(new HeaderCard("DATE-OBS", T0.AddMinutes(minute).ToString("yyyy-MM-ddTHH:mm:ss"), null, true));
        h.Add(new HeaderCard("EXPTIME", "180", null, false));
        h.Add(new HeaderCard("GAIN", "100", null, false));
        h.Add(new HeaderCard("CCD-TEMP", "-10", null, false));
        header?.Invoke(h);
        return Analyzer.Analyze(new LoadedImage($"f{minute:000}.fits", ImageFormat.Fits, img, h));
    }

    private void Log(EvaluationResult r)
    {
        var p = r.Position;
        output.WriteLine($"{r.Level} {string.Join(" / ", r.Reasons)} | " +
            (p == null ? "" : $"matched={p.Matched} shift=({p.DxPx:F1},{p.DyPx:F1}) rot={p.RotationDeg:F2} overlap={p.Overlap:F2} drift={p.DriftRatePxPerMin:F2} step={p.StepPx:F1}"));
    }

    [Fact]
    public void Dither_IsNormal_ButSteadyDrift_IsDetected()
    {
        var ev = new FrameEvaluator();
        var rnd = new Random(3);
        // ディザリング（±8 px のばらつき）だけ：正常
        for (int i = 0; i < 6; i++)
        {
            var r = ev.Evaluate(Frame(i * 3, new SyntheticOptions { NoiseSeed = i + 1, ShiftX = rnd.Next(-8, 9), ShiftY = rnd.Next(-8, 9) }));
            Log(r);
            Assert.Equal(CheckLevel.Normal, r.Level);
        }

        // ドリフト：3 分ごとに 12 px（4 px/分）ずつ流れ続ける → 警告
        var ev2 = new FrameEvaluator();
        EvaluationResult last = null!;
        for (int i = 0; i < 8; i++)
        {
            last = ev2.Evaluate(Frame(i * 3, new SyntheticOptions { NoiseSeed = i + 1, ShiftX = i * 12, ShiftY = 0 }));
            Log(last);
        }
        Assert.Contains(last.Reasons, x => x.Contains("ドリフト"));
        Assert.InRange(last.Position!.DriftRatePxPerMin, 3.5, 4.5);
    }

    [Fact]
    public void LargeShift_ReducesOverlap()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2, ShiftX = 200, ShiftY = 100 }));
        Log(r);
        Assert.InRange(r.Position!.Overlap, 0.6, 0.75);
        Assert.Contains(r.Reasons, x => x.Contains("重なる範囲"));
        Assert.Contains(r.Reasons, x => x.Contains("跳んだ"));
    }

    [Fact]
    public void MeridianFlip_IsNotRotationError()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }, h => h.Add(new HeaderCard("PIERSIDE", "East", null, true))));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2, RotationDeg = 180, ShiftX = 5 }, h => h.Add(new HeaderCard("PIERSIDE", "West", null, true))));
        Log(r);
        Assert.True(r.Position!.MeridianFlipped);
        Assert.Contains("子午線反転後", r.Reasons);
        Assert.DoesNotContain(r.Reasons, x => x.Contains("回転"));
        Assert.Equal(CheckLevel.Normal, r.Level);
    }

    [Fact]
    public void FieldRotation_IsDetected()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2, RotationDeg = 1.0 }));
        Log(r);
        Assert.Equal(CheckLevel.Caution, r.Level);
        Assert.Contains(r.Reasons, x => x.Contains("回転"));
    }

    [Fact]
    public void DoubleImage_IsWarning()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2, DoubleOffsetY = 8, DoubleFraction = 0.4 }));
        Log(r);
        Assert.Equal(CheckLevel.Warning, r.Level);
        Assert.Contains(r.Reasons, x => x.Contains("二重"));
    }

    [Fact]
    public void CaptureMismatch_IsDetected()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2 }, h =>
        {
            // 先に同じキーがあるので、別のフレームとして作り直す
        }));
        Assert.DoesNotContain(r.Reasons, x => x.Contains("基準と違う"));

        var ev2 = new FrameEvaluator();
        ev2.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var (img, _) = SyntheticStarField.Generate(new SyntheticOptions { Width = 1200, Height = 800, StarCount = 300, NoiseSeed = 3 });
        var h = new FitsHeader();
        h.Add(new HeaderCard("DATE-OBS", T0.AddMinutes(6).ToString("yyyy-MM-ddTHH:mm:ss"), null, true));
        h.Add(new HeaderCard("EXPTIME", "120", null, false));
        h.Add(new HeaderCard("GAIN", "100", null, false));
        h.Add(new HeaderCard("CCD-TEMP", "-5", null, false));
        var r2 = ev2.Evaluate(Analyzer.Analyze(new LoadedImage("x.fits", ImageFormat.Fits, img, h)));
        Log(r2);
        Assert.Equal(CheckLevel.Warning, r2.Level);
        Assert.Contains(r2.Reasons, x => x.Contains("露出時間"));
        Assert.Contains(r2.Reasons, x => x.Contains("温度"));
    }

    [Fact]
    public void Cloud_UsesMatchedStarFluxRatio()
    {
        var ev = new FrameEvaluator();
        ev.Evaluate(Frame(0, new SyntheticOptions { NoiseSeed = 1 }));
        var r = ev.Evaluate(Frame(3, new SyntheticOptions { NoiseSeed = 2, Transmission = 0.5, ShiftX = 6 }));
        Log(r);
        Assert.InRange(r.Position!.MatchedFluxRatio, 0.45, 0.55);
    }
}
