using AstroPhotoChecker.Astrometry;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Tests;

public class AstrometryTests
{
    // 0.6272"/px、北が上・東が左（普通の向き）、FITS の標準（下の行から）
    private static Wcs Normal(bool bottomUp = true, double rotDeg = 0) => Make(0.6272 / 3600, rotDeg, bottomUp);

    private static Wcs Make(double scaleDeg, double rotDeg, bool bottomUp)
    {
        double r = rotDeg * Math.PI / 180;
        // 普通の向き（下の行から）：CD1_1 = -s cosθ, CD1_2 = s sinθ, CD2_1 = s sinθ, CD2_2 = s cosθ
        double a = -scaleDeg * Math.Cos(r), b = scaleDeg * Math.Sin(r), c = scaleDeg * Math.Sin(r), d = scaleDeg * Math.Cos(r);
        if (!bottomUp) { b = -b; d = -d; }   // 上の行から格納されたファイルでは y の列の符号が逆になる
        return new Wcs { CrPix1 = 3112.5, CrPix2 = 2084.5, CrVal1 = 210.8, CrVal2 = 54.35, Cd11 = a, Cd12 = b, Cd21 = c, Cd22 = d, Width = 6224, Height = 4168, BottomUp = bottomUp };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PixelSky_RoundTrip(bool bottomUp)
    {
        var w = Normal(bottomUp, 30);
        foreach (var (x, y) in new[] { (1.0, 1.0), (6224.0, 4168.0), (100.5, 3000.25), (3112.5, 2084.5) })
        {
            var (ra, dec) = w.PixelToSky(x, y);
            var p = w.SkyToPixel(ra, dec)!.Value;
            Assert.Equal(x, p.X, 6);
            Assert.Equal(y, p.Y, 6);
        }
        var c = w.Center;
        Assert.Equal(210.8, c.Ra, 3);
        Assert.Equal(54.35, c.Dec, 3);
        Assert.Equal(0.6272, w.PixelScaleArcsec, 6);
        Assert.Equal(6224 * 0.6272 / 3600, w.FieldWidthDeg, 6);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 90)]
    [InlineData(false, 270)]
    public void Rotation_And_Flip_InDisplayOrientation(bool bottomUp, double rot)
    {
        var w = Normal(bottomUp, rot);
        Assert.False(w.Flipped);
        // 補助関数の角度は時計回り。RotationDeg は「上から北まで反時計回り」なので 360 − 角度
        Assert.Equal((360 - rot) % 360, w.RotationDeg, 6);

        // 表示の座標で、上へ動かすと（北が上なら）赤緯が増える
        if (rot == 0)
        {
            var (_, d1) = w.PixelToSky(w.FromImage(3000, 2000).X, w.FromImage(3000, 2000).Y);
            var (_, d2) = w.PixelToSky(w.FromImage(3000, 1900).X, w.FromImage(3000, 1900).Y);
            Assert.True(d2 > d1);
            // 東（赤経が増える方）は左
            var (r1, _) = w.PixelToSky(w.FromImage(3000, 2000).X, w.FromImage(3000, 2000).Y);
            var (r2, _) = w.PixelToSky(w.FromImage(2900, 2000).X, w.FromImage(2900, 2000).Y);
            Assert.True(r2 > r1);
        }
    }

    [Fact]
    public void Mirrored_IsDetected()
    {
        var n = Normal(true, 0);
        var m = new Wcs { CrPix1 = n.CrPix1, CrPix2 = n.CrPix2, CrVal1 = n.CrVal1, CrVal2 = n.CrVal2, Cd11 = -n.Cd11, Cd12 = n.Cd12, Cd21 = n.Cd21, Cd22 = n.Cd22, Width = n.Width, Height = n.Height, BottomUp = true };
        Assert.True(m.Flipped);
    }

    [Fact]
    public void ReadsAstapWcsFile()
    {
        using var dir = new TempDir();
        var cards = new[]
        {
            "SIMPLE  =                    T", "CRPIX1  =   3.1125000000000000E+003", "CRPIX2  =   2.0845000000000000E+003",
            "CRVAL1  =   2.1079995699892913E+002", "CRVAL2  =   5.4353418113850715E+001",
            "CD1_1   =   7.3630285970549442E-007", "CD1_2   =  -1.7422154299508042E-004",
            "CD2_1   =   1.7418796756629636E-004", "CD2_2   =   6.7322960574755771E-007", "END",
        };
        File.WriteAllText(dir.File("a.wcs"), string.Concat(cards.Select(c => c.PadRight(80))));
        var w = Wcs.FromHeader(Wcs.ReadHeaderFile(dir.File("a.wcs")), 6224, 4168)!;
        Assert.Equal(0.6271, w.PixelScaleArcsec, 3);
        Assert.Equal(210.80, w.Center.Ra, 2);
        Assert.Equal(54.353, w.Center.Dec, 2);
    }

    [Fact]
    public void FocalLength_FromSolve()
    {
        var c = new CaptureInfo { FilePath = "a", ObservationTimeUtc = DateTime.UtcNow, TimeSource = TimeSource.HeaderDateObs, PixelSizeXUm = 3.76, FocalLengthMm = 1218 };
        var r = new SolveResult { Success = true, Wcs = Normal() };
        Assert.Equal(206.264806 * 3.76 / 0.6272, r.EffectiveFocalLengthMm(c)!.Value, 3);
    }

    [Fact]
    public void AltAz_Sanity()
    {
        // 天頂：赤緯 = 緯度、時角 0 なら高度 90°
        var site = new SiteLocation(35, 139, 0, "test");
        var t = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        double lst = Sky.LocalSiderealDeg(t, site.LongitudeDeg);
        var (alt, _) = Sky.AltAz(lst, 35, t, site);
        Assert.InRange(alt, 89.9, 90.0);
        Assert.Equal(1.0, Sky.Airmass(90)!.Value, 3);
        Assert.InRange(Sky.Airmass(30)!.Value, 1.99, 2.0);
        Assert.Equal("14h 03m 12.0s", Sky.FormatRa(210.8));
        Assert.Equal("-13° 48′ 24″", Sky.FormatDec(-(13 + 48 / 60.0 + 24 / 3600.0)));
    }

    [Fact]
    public void AstapArguments_UseHints()
    {
        var c = new CaptureInfo
        {
            FilePath = "a", ObservationTimeUtc = DateTime.UtcNow, TimeSource = TimeSource.HeaderDateObs,
            PixelSizeXUm = 3.76, FocalLengthMm = 1218, Height = 4168, MountRaDeg = 274.689, MountDecDeg = -13.807, BayerPattern = "RGGB",
        };
        var args = new AstapSolver().Arguments(@"D:\x.fits", @"C:\t\solve", c).ToList();
        Assert.Equal("0.737", args[args.IndexOf("-fov") + 1]);
        Assert.Equal("18.3126", args[args.IndexOf("-ra") + 1]);
        Assert.Equal("76.193", args[args.IndexOf("-spd") + 1]);
        Assert.Contains("-check", args);
        Assert.DoesNotContain("-update", args);   // 元画像に書き込まない
    }

    [Fact]
    public void Astap_SolvesRealFrame_WhenAvailable()
    {
        var path = @"D:\Original\Claude\AstroPhotoChecker\参考\N.I.N.A\test2\2026-07-10_23-19-21_SC571CC_Gain1000_180.00s__-10.00dC_0002.fits";
        var solver = new AstapSolver();
        if (!solver.IsAvailable || !File.Exists(path)) return;   // ASTAP・参考データが無い環境では確認しない
        var before = File.GetLastWriteTimeUtc(path);
        var c = new CaptureInfoReader().ReadFromFile(path);
        var r = solver.SolveAsync(path, c).GetAwaiter().GetResult();
        Assert.True(r.Success, r.Message);
        Assert.InRange(r.PixelScaleArcsec!.Value, 0.62, 0.635);
        Assert.False(r.Flipped);
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));                       // 元画像は変わらない
        Assert.False(File.Exists(Path.ChangeExtension(path, ".wcs")));              // 撮影フォルダに書かない
    }
}
