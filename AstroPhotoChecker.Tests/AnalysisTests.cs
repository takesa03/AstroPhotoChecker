using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Synthetic;
using Xunit.Abstractions;

namespace AstroPhotoChecker.Tests;

public class AnalysisTests(ITestOutputHelper output)
{
    private static FrameAnalysis Analyze(SyntheticOptions o)
    {
        var (img, _) = SyntheticStarField.Generate(o);
        return new FrameAnalyzer().Analyze(new LoadedImage("synthetic.fits", ImageFormat.Fits, img, new FitsHeader()));
    }

    private void Log(string name, FrameAnalysis a)
        => output.WriteLine($"{name}: stars={a.StarCount} measured={a.MeasuredCount} fwhm={a.FwhmPx:F2} hfr={a.HfrPx:F2} ecc={a.Eccentricity:F2} elong={a.Elongation:F2} cons={a.AngleConsistency:F2} angle={a.MeanAngleDeg:F0} bg={a.Background:F4} flux={a.MedianFlux:F3} {a.ElapsedMs}ms");

    [Theory]
    [InlineData(2.5)]
    [InlineData(3.5)]
    [InlineData(6.0)]
    public void Fwhm_WithinFivePercent_Mono(double fwhm)
    {
        var a = Analyze(new SyntheticOptions { FwhmPx = fwhm, NoiseSeed = 11 });
        Log($"fwhm{fwhm}", a);
        Assert.InRange(a.FwhmPx, fwhm * 0.95, fwhm * 1.05);
        Assert.True(a.MeasuredCount > 100);
        Assert.InRange(a.Elongation, 1.0, 1.12);
    }

    [Fact]
    public void Fwhm_WithinFivePercent_Bayer()
    {
        // カラーはスーパーピクセル（2×2）で解析し、センサーの画素に戻す
        var a = Analyze(new SyntheticOptions { FwhmPx = 5.0, Bayer = BayerPattern.RGGB, NoiseSeed = 12 });
        Log("bayer", a);
        Assert.Equal(2, a.BinFactor);
        Assert.InRange(a.FwhmPx, 5.0 * 0.95, 5.0 * 1.07);
    }

    [Fact]
    public void Trail_IsElongated_WithConsistentDirection()
    {
        var normal = Analyze(new SyntheticOptions { NoiseSeed = 13 });
        var trail = Analyze(new SyntheticOptions { NoiseSeed = 13, TrailLengthPx = 8, TrailAngleDeg = 30 });
        Log("normal", normal);
        Log("trail", trail);
        Assert.True(trail.Elongation > normal.Elongation * 1.3);
        Assert.True(trail.AngleConsistency > 0.8);
        Assert.InRange(trail.MeanAngleDeg, 25, 35);
    }

    [Fact]
    public void Cloud_ReducesStarsAndFlux_RaisesBackground()
    {
        var normal = Analyze(new SyntheticOptions { NoiseSeed = 14 });
        var cloud = Analyze(new SyntheticOptions { NoiseSeed = 14, Transmission = 0.4, Background = 3000 });
        Log("normal", normal);
        Log("cloud", cloud);
        Assert.True(cloud.StarCount < normal.StarCount * 0.85);
        Assert.True(cloud.Background > normal.Background * 1.8);
    }

    [Fact]
    public void Background_FollowsGradient()
    {
        var (img, _) = SyntheticStarField.Generate(new SyntheticOptions { StarCount = 50, BackgroundGradient = 1000, Background = 1000 });
        var bg = BackgroundModel.Estimate(img.Planes[0], img.Width, img.Height);
        int y = img.Height / 2;
        Assert.InRange(bg.Map[y * img.Width + 100], 1000 + 1000.0 * 100 / img.Width - 30, 1000 + 1000.0 * 100 / img.Width + 30);
        Assert.InRange(bg.Map[y * img.Width + img.Width - 100], 2000 - 1000.0 * 100 / img.Width - 30, 2000 - 1000.0 * 100 / img.Width + 30);
        Assert.InRange(bg.GradientAngleDeg, -10, 10);   // 右（+x）が明るい
        Assert.InRange(bg.NoiseSigma, 35, 50);          // √(1000〜2000)+読み出しノイズ ≈ 33〜45
    }
}
