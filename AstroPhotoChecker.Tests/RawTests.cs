using AstroPhotoChecker.Astrometry;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Tests;

/// <summary>P8：RAW・StellaShot の撮影情報。</summary>
public class RawTests
{
    [Fact]
    public void StellaShot_Sidecar_IsRead()
    {
        using var d = new TempDir();
        var img = d.File("a.arw");
        File.WriteAllBytes(img, []);
        File.WriteAllText(d.File("a.metadata.json"), """
        {"context":{"frame":"Light","created_at":"2023-09-13T21:16:45+0900","exposure":{"value":30},"iso":8000},
         "center":{"RA":10.68,"Dec":41.27,"object_id":"M31"},
         "equipment":{"focal_length":448,"image_sensor":{"width":35.6,"height":23.8},"model":"ILCE-7S"}}
        """);
        var h = StellaShotMetadata.Read(img, 4240);
        Assert.NotNull(h);
        var c = new CaptureInfoReader().Read(img, h!);
        Assert.Equal(30, c.ExposureSec);
        Assert.Equal(new DateTime(2023, 9, 13, 12, 16, 15, DateTimeKind.Utc), c.ObservationTimeUtc);   // 保存の 30 秒前
        Assert.Equal(448, c.FocalLengthMm);
        Assert.Equal(23.8, c.SensorHeightMm);
        Assert.Equal(2 * Math.Atan(23.8 / 2 / 448) * 180 / Math.PI, c.FieldHeightDeg!.Value, 6);
    }

    [Fact]
    public void ParseCreated_AcceptsOffsetWithoutColon()
        => Assert.Equal(TimeSpan.FromHours(9), StellaShotMetadata.ParseCreated("2023-09-13T21:16:45+0900")!.Value.Offset);

    [Fact]
    public void RawExtensions_AreRecognized()
    {
        Assert.True(RawLoader.IsRaw(@"x\a.CR2"));
        Assert.True(RawLoader.IsRaw("a.raf"));
        Assert.False(RawLoader.IsRaw("a.fits"));
    }

    [Fact]
    public void ScaleToSensor_KeepsSkyPositions()
    {
        var w = new Wcs { CrPix1 = 500.5, CrPix2 = 300.5, CrVal1 = 80, CrVal2 = 20, Cd11 = -0.001, Cd12 = 0, Cd21 = 0, Cd22 = 0.001, Width = 1000, Height = 600 };
        var s = AstapSolver.ScaleToSensor(w, 2);
        Assert.Equal(w.PixelScaleArcsec / 2, s.PixelScaleArcsec, 9);
        // 縮小画像の画素 (100, 50) の中心 = センサーの (199.5, 99.5)
        var a = w.PixelToSky(100, 50);
        var b = s.PixelToSky(199.5, 99.5);
        Assert.Equal(a.Ra, b.Ra, 9);
        Assert.Equal(a.Dec, b.Dec, 9);
    }

    [Fact]
    public void LineDetector_IgnoresBrightEdgeRow()
    {
        int w = 400, h = 300;
        var rng = new Random(1);
        var res = new float[w * h];
        for (int i = 0; i < res.Length; i++) res[i] = (float)(rng.NextDouble() - 0.5) * 2;
        for (int x = 0; x < w; x++) { res[(h - 1) * w + x] = 50; res[(h - 2) * w + x] = 50; }
        Assert.Empty(LineDetector.Detect(res, w, h, 0.6, [], 1));
    }

    [Fact]
    public void CameraSensors_BuiltIn_HasOwnedCameras()
    {
        foreach (var m in new[] { "Canon EOS 40D", "Canon EOS 7D", "Sony ILCE-7S", "Fujifilm X-T1" })
        {
            var s = CameraSensors.BuiltIn.Find(m);
            Assert.NotNull(s);
            Assert.True(s!.WidthMm > 0 && s.HeightMm > 0 && s.PitchUm > 0, m);
        }
    }

    [Fact]
    public void CameraSensors_OverrideFile_AddsModel()
    {
        using var d = new TempDir();
        var f = d.File("camera_sensors.json");
        File.WriteAllText(f, """{"cameras":[{"model":"Canon EOS 40D","widthMm":22.2,"heightMm":14.8,"pitchUm":5.8},{"model":"Nikon Z 6","widthMm":35.9,"heightMm":23.9,"pitchUm":5.9}]}""");
        var t = CameraSensors.Load(f);
        Assert.Equal(5.8, t.Find("canon eos 40d")!.PitchUm);
        Assert.Equal(35.9, t.Find("Nikon Z 6")!.WidthMm);
        Assert.NotNull(t.Find("Sony ILCE-7S"));
    }

    [Fact]
    public void CameraSensors_FitsInstrumentName_MatchesWithoutMaker()
    {
        var s = CameraSensors.BuiltIn.Find("SC571CC");
        Assert.NotNull(s);
        Assert.Equal(3.76, s!.PitchUm);
        Assert.Null(CameraSensors.BuiltIn.Find("571CC"));
    }

    [Fact]
    public void CaptureInfo_FillsPixelSizeFromTable_WhenHeaderLacksIt()
    {
        var h = new FitsHeader();
        h.Add(new HeaderCard("INSTRUME", "SC571CC", null, true));
        h.Add(new HeaderCard("FOCALLEN", "280", null, false));
        var c = new CaptureInfoReader().Read("x.fits", h);
        Assert.Equal(3.76, c.PixelSizeXUm);
        Assert.Equal(15.7, c.SensorHeightMm);
    }

    [Fact]
    public void DateOnly_IsCombinedWithUt()
    {
        var h = new FitsHeader();
        h.Add(new HeaderCard("DATE-OBS", "2024-02-02", null, true));
        h.Add(new HeaderCard("UT", "13:02:36.000", null, true));
        var c = new CaptureInfoReader().Read("x.fts", h);
        Assert.Equal(new DateTime(2024, 2, 2, 13, 2, 36, DateTimeKind.Utc), c.ObservationTimeUtc);
    }

    [Fact]
    public void FileName_StellaShotStyle_IsParsed()
    {
        Assert.Equal(new DateTime(2024, 2, 2, 22, 2, 0), new FileNameTime().Parse("240202_2202_IC443__Gain300_150s_448mm-01.fts"));
        Assert.Equal(new DateTime(2026, 11, 1, 1, 48, 34), new FileNameTime().Parse("2026-11-01_01-48-34_SC571CC_0000.fits"));
    }

    [Fact]
    public void Fits_WithStellaShotSidecar_GetsFocalLengthAndType()
    {
        using var d = new TempDir();
        var f = d.File("240202_2202_IC443-01.fts");
        AstroPhotoChecker.Core.Synthetic.FitsWriter.Write16(f, new ImageData(8, 8, [new float[64]], 65535));
        File.WriteAllText(d.File("240202_2202_IC443-01.metadata.json"), """{"context":{"frame":"Light","exposure":{"value":150}},"center":{"RA":94.26,"Dec":22.57,"object_id":"deepskyobject.IC443"},"equipment":{"focal_length":448}}""");
        var c = new CaptureInfoReader().ReadFromFile(f);
        Assert.Equal(448, c.FocalLengthMm);
        Assert.Equal("LIGHT", c.ImageType);
        Assert.Equal("IC443", c.Object);
    }

    [Fact]
    public void FileName_CustomPattern_AndInvalidPatternFallsBack()
    {
        Assert.Equal(new DateTime(2024, 2, 2, 22, 2, 5), new FileNameTime(@"IC443_(?<y>\d{4})(?<M>\d{2})(?<d>\d{2})-(?<h>\d{2})(?<m>\d{2})(?<s>\d{2})").Parse("IC443_20240202-220205.fts"));
        Assert.Equal(new DateTime(2026, 11, 1, 1, 48, 34), new FileNameTime("(unclosed").Parse("2026-11-01_01-48-34_x.fits"));
    }
}
