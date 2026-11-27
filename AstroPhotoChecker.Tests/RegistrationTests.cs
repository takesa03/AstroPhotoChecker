using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Registration;
using AstroPhotoChecker.Core.Synthetic;
using Xunit.Abstractions;

namespace AstroPhotoChecker.Tests;

public class RegistrationTests(ITestOutputHelper output)
{
    private static FrameAnalysis Analyze(SyntheticOptions o)
    {
        var (img, _) = SyntheticStarField.Generate(o);
        return new FrameAnalyzer().Analyze(new LoadedImage("s.fits", ImageFormat.Fits, img, new FitsHeader()));
    }

    [Theory]
    [InlineData(7.3, -4.1, 0.0)]
    [InlineData(60, 25, 0.5)]
    [InlineData(-120, 80, -2.0)]
    [InlineData(10, -6, 180.0)]   // 子午線反転
    public void Match_RecoversShiftAndRotation(double dx, double dy, double rotDeg)
    {
        var a = Analyze(new SyntheticOptions { NoiseSeed = 1 });
        var b = Analyze(new SyntheticOptions { NoiseSeed = 2, ShiftX = dx, ShiftY = dy, RotationDeg = rotDeg });
        var m = StarMatcher.Match(a.Stars, b.Stars);
        output.WriteLine($"matched={m.MatchedCount} rms={m.RmsPx:F3} rot={m.Transform.RotationDeg:F3} scale={m.Transform.Scale:F5}");
        Assert.True(m.Success);
        Assert.True(m.MatchedCount > 50);
        Assert.True(m.RmsPx < 0.5);   // 暗い星の重心のばらつきを含む

        // 合成画像は画面中央を軸に回してから平行移動している。中央の移動量で比べる
        var (cdx, cdy) = m.Transform.CenterShift(a.AnalysisWidth / 2.0, a.AnalysisHeight / 2.0);
        Assert.Equal(dx, cdx, 0.1);
        Assert.Equal(dy, cdy, 0.1);
        double rot = Math.IEEERemainder(m.Transform.RotationDeg - rotDeg, 360);
        Assert.InRange(rot, -0.05, 0.05);
        Assert.InRange(m.Transform.Scale, 0.999, 1.001);
    }

    [Fact]
    public void Match_FailsForDifferentSky()
    {
        var a = Analyze(new SyntheticOptions { SkySeed = 1 });
        var b = Analyze(new SyntheticOptions { SkySeed = 99 });
        Assert.False(StarMatcher.Match(a.Stars, b.Stars).Success);
    }

    [Fact]
    public void Match_WorksWithBayerAndCloud()
    {
        var a = Analyze(new SyntheticOptions { NoiseSeed = 1, Bayer = BayerPattern.RGGB });
        var b = Analyze(new SyntheticOptions { NoiseSeed = 2, Bayer = BayerPattern.RGGB, Transmission = 0.4, ShiftX = 20, ShiftY = 10 });
        var m = StarMatcher.Match(a.Stars, b.Stars);
        Assert.True(m.Success);
        // 2×2 にまとめた解析画像なので、ずれは半分
        var (cdx, cdy) = m.Transform.CenterShift(a.AnalysisWidth / 2.0, a.AnalysisHeight / 2.0);
        Assert.Equal(10, cdx, 0.15);
        Assert.Equal(5, cdy, 0.15);
    }

    [Theory]
    [InlineData("normal", 0, 0, 0, false)]
    [InlineData("trail", 8, 0, 0, false)]
    [InlineData("trail_long", 14, 0, 0, false)]
    [InlineData("double", 0, 8, 0.4, true)]
    [InlineData("double_short", 0, 7, 0.2, true)]
    [InlineData("double_diag", 6, 6, 0.5, true)]
    public void DoubleImage_IsDistinguishedFromTrail(string name, double trailOrDx, double dy, double frac, bool expected)
    {
        var o = name.StartsWith("trail")
            ? new SyntheticOptions { NoiseSeed = 5, TrailLengthPx = trailOrDx, TrailAngleDeg = 90 }
            : new SyntheticOptions { NoiseSeed = 5, DoubleOffsetX = trailOrDx, DoubleOffsetY = dy, DoubleFraction = frac };
        var a = Analyze(o);
        var d = a.DoubleImage;
        output.WriteLine($"{name}: detected={d.Detected} sep={d.SeparationPx:F2} angle={d.AngleDeg:F0} ratio={d.SecondaryRatio:F2} dip={d.DipDepth:F2} stars={d.StarsUsed} model={d.ModelRatio:F3} msep={d.ModelSeparationPx:F1} mamp={d.ModelAmplitudeRatio:F2}");
        Assert.Equal(expected, d.Detected);
        if (expected)
        {
            double sep = Math.Sqrt(trailOrDx * trailOrDx + dy * dy);
            Assert.InRange(d.SeparationPx, sep * 0.8, sep * 1.2);
        }
    }

    [Fact]
    public void DoubleImage_Bayer()
    {
        var a = Analyze(new SyntheticOptions { NoiseSeed = 6, Bayer = BayerPattern.RGGB, DoubleOffsetY = 10, DoubleFraction = 0.4 });
        output.WriteLine($"sep={a.DoubleImage.SeparationPx:F2} dip={a.DoubleImage.DipDepth:F2} angle={a.DoubleImage.AngleDeg:F0}");
        Assert.True(a.DoubleImage.Detected);
        Assert.InRange(Math.Abs(a.DoubleImage.AngleDeg), 80, 90);   // 縦方向
    }
}
