using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Synthetic;
using Xunit.Abstractions;

namespace AstroPhotoChecker.Tests;

public class LineTests(ITestOutputHelper output)
{
    private FrameAnalysis Analyze(SyntheticOptions o)
    {
        var (img, _) = SyntheticStarField.Generate(o);
        var a = new FrameAnalyzer().Analyze(new LoadedImage("s.fits", ImageFormat.Fits, img, new FitsHeader()));
        foreach (var l in a.Lines)
            output.WriteLine($"{l.Kind} len={l.LengthPx:F0} w={l.WidthPx:F0} ang={l.AngleDeg:F1} snr={l.Snr:F1} var={l.Variation:F2} blink={l.BlinkPeriodPx:F0}/{l.BlinkStrength:F2} cross={l.CrossesFrame} par={l.HasParallel} ({l.X0:F0},{l.Y0:F0})-({l.X1:F0},{l.Y1:F0})");
        output.WriteLine($"lines={a.Lines.Count} {a.ElapsedMs}ms");
        return a;
    }

    [Fact]
    public void NoLines_InNormalFrame()
    {
        Assert.Empty(Analyze(new SyntheticOptions { NoiseSeed = 1 }).Lines);
        Assert.Empty(Analyze(new SyntheticOptions { NoiseSeed = 2, TrailLengthPx = 8, TrailAngleDeg = 60 }).Lines);
    }

    [Theory]
    [InlineData(1500)]
    [InlineData(150)]   // 暗い衛星（背景のノイズ約 39 の 4 倍ほど）
    public void Satellite_IsDetected(double brightness)
    {
        var a = Analyze(new SyntheticOptions { NoiseSeed = 3, Lines = [new SyntheticLine(0, 100, 1600, 900, brightness, 2.5)] });
        var l = Assert.Single(a.Lines);
        Assert.Equal(LineKind.Satellite, l.Kind);
        Assert.True(l.CrossesFrame);
        Assert.InRange(l.AngleDeg, -27.5, -24.5);   // y 下向きに 800/1600 → 上向き座標で約 -26.6°
    }

    [Fact]
    public void Airplane_Blinking_IsDetected()
    {
        var a = Analyze(new SyntheticOptions
        {
            NoiseSeed = 4,
            Lines = [new SyntheticLine(100, 1000, 1500, 50, 2000, 3) { BlinkPeriodPx = 60 }],
        });
        Assert.Contains(a.Lines, l => l.Kind == LineKind.Airplane);
    }

    [Fact]
    public void Airplane_ParallelLights_IsDetected()
    {
        var a = Analyze(new SyntheticOptions
        {
            NoiseSeed = 5,
            Lines = [new SyntheticLine(0, 300, 1600, 500, 800, 3), new SyntheticLine(0, 330, 1600, 530, 600, 3)],
        });
        Assert.True(a.Lines.Count >= 2);
        Assert.All(a.Lines, l => Assert.Equal(LineKind.Airplane, l.Kind));
    }

    [Fact]
    public void Meteor_IsDetected()
    {
        var a = Analyze(new SyntheticOptions
        {
            NoiseSeed = 6,
            Lines = [new SyntheticLine(500, 300, 1100, 650, 3000, 4) { MeteorProfile = true }],
        });
        var l = Assert.Single(a.Lines);
        Assert.Equal(LineKind.Meteor, l.Kind);
        Assert.False(l.CrossesFrame);
    }

    [Fact]
    public void Bayer_Satellite_IsDetected()
    {
        var a = Analyze(new SyntheticOptions { NoiseSeed = 7, Bayer = BayerPattern.RGGB, Lines = [new SyntheticLine(0, 900, 1600, 200, 600, 3)] });
        Assert.Contains(a.Lines, l => l.Kind == LineKind.Satellite);
    }
}
