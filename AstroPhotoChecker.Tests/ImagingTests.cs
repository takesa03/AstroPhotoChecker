using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Synthetic;

namespace AstroPhotoChecker.Tests;

public class ImagingTests
{
    /// <summary>R=1000, G=500, B=100 の一様な色をベイヤー配列で並べた生データ。</summary>
    private static ImageData Mosaic(BayerPattern p, int w = 16, int h = 12)
    {
        var idx = BayerInfo.ColorIndexes(p);
        float[] val = [1000, 500, 100];
        var plane = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                plane[y * w + x] = val[idx[(y & 1) * 2 + (x & 1)]];
        return new ImageData(w, h, [plane], 65535f, p);
    }

    [Theory]
    [InlineData(BayerPattern.RGGB)]
    [InlineData(BayerPattern.BGGR)]
    [InlineData(BayerPattern.GRBG)]
    [InlineData(BayerPattern.GBRG)]
    public void SuperPixel_RecoversColors(BayerPattern p)
    {
        var rgb = Debayer.SuperPixel(Mosaic(p));
        Assert.Equal(8, rgb.Width);
        Assert.Equal(6, rgb.Height);
        Assert.All(rgb.Planes[0], v => Assert.Equal(1000f, v));
        Assert.All(rgb.Planes[1], v => Assert.Equal(500f, v));
        Assert.All(rgb.Planes[2], v => Assert.Equal(100f, v));
    }

    [Theory]
    [InlineData(BayerPattern.RGGB)]
    [InlineData(BayerPattern.BGGR)]
    [InlineData(BayerPattern.GRBG)]
    [InlineData(BayerPattern.GBRG)]
    public void Bilinear_OpenCvCodeMatchesPattern(BayerPattern p)
    {
        var rgb = Debayer.Bilinear(Mosaic(p));
        Assert.Equal(16, rgb.Width);
        // 端は補間が乱れるので内側で確認
        int i = 6 * rgb.Width + 7;
        Assert.InRange(rgb.Planes[0][i], 990f, 1010f);
        Assert.InRange(rgb.Planes[1][i], 490f, 510f);
        Assert.InRange(rgb.Planes[2][i], 90f, 110f);
    }

    [Fact]
    public void AutoStretch_MapsBackgroundToTarget()
    {
        var (img, _) = SyntheticStarField.Generate(new SyntheticOptions { Width = 400, Height = 300, StarCount = 50 });
        var s = new StretchSettings { TargetBackground = 0.25 };
        var ps = Stretch.Resolve(img, s);
        var stats = Stretch.ChannelStats(img);
        double shown = Stretch.Apply(stats[0].Median, ps[0], s.Mode, s.AsinhStretch);
        Assert.InRange(shown, 0.24, 0.26);
    }

    [Fact]
    public void Preview_DoesNotChangeImageData()
    {
        var (img, _) = SyntheticStarField.Generate(new SyntheticOptions { Width = 200, Height = 150, StarCount = 20, Bayer = BayerPattern.RGGB });
        var copy = (float[])img.Planes[0].Clone();
        var res = PreviewRenderer.Render(img, new StretchSettings(), maxWidth: 80);
        Assert.Equal(80, res.Width);
        Assert.Equal(copy, img.Planes[0]);
        Assert.Equal(3, res.Params.Length);
    }

    [Fact]
    public void Preview_FixedParams_AreUsedAsIs()
    {
        var (a, _) = SyntheticStarField.Generate(new SyntheticOptions { Width = 200, Height = 150, StarCount = 20 });
        var (b, _) = SyntheticStarField.Generate(new SyntheticOptions { Width = 200, Height = 150, StarCount = 20, Background = 4000 });
        var refRes = PreviewRenderer.Render(a, new StretchSettings());
        var same = PreviewRenderer.Render(b, new StretchSettings(), fixedParams: refRes.Params);
        Assert.Equal(refRes.Params, same.Params);
    }

    [Fact]
    public void Synthetic_IsDeterministic_AndStarsAreAtTruth()
    {
        var o = new SyntheticOptions { Width = 300, Height = 200, StarCount = 30, ReadNoise = 0, GainElectronsPerAdu = 1e9 };
        var (a, stars) = SyntheticStarField.Generate(o);
        var (b, _) = SyntheticStarField.Generate(o);
        Assert.Equal(a.Planes[0], b.Planes[0]);

        var bright = stars.Where(s => s.X > 10 && s.Y > 10 && s.X < 290 && s.Y < 190).OrderByDescending(s => s.Flux).First();
        int cx = (int)Math.Round(bright.X), cy = (int)Math.Round(bright.Y);
        float peak = a.Planes[0][cy * 300 + cx];
        Assert.True(peak > o.Background + 100, $"星の位置が明るくない: {peak}");
    }

    [Fact]
    public void Synthetic_ShiftMovesStars()
    {
        var o = new SyntheticOptions { Width = 300, Height = 200, StarCount = 30 };
        var (_, s0) = SyntheticStarField.Generate(o);
        var (_, s1) = SyntheticStarField.Generate(o with { ShiftX = 5, ShiftY = -3 });
        var a = s0.First(s => s.X is > 20 and < 280 && s.Y is > 20 and < 180);
        var b = s1.First(s => Math.Abs(s.Flux - a.Flux) < 1e-6);
        Assert.Equal(a.X + 5, b.X, 6);
        Assert.Equal(a.Y - 3, b.Y, 6);
    }
}
