using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Synthetic;

namespace AstroPhotoChecker.Tests;

public class FitsTests
{
    private static ImageData Gradient(int w, int h, BayerPattern bayer = BayerPattern.None)
    {
        var p = new float[w * h];
        for (int i = 0; i < p.Length; i++) p[i] = i % 65536;
        return new ImageData(w, h, [p], 65535f, bayer);
    }

    [Fact]
    public void Write16AndRead_RoundTrip()
    {
        using var dir = new TempDir();
        var path = dir.File("a.fits");
        var src = Gradient(37, 23, BayerPattern.RGGB);
        FitsWriter.Write16(path, src, [("FILTER", "Ha", null), ("EXPTIME", 180.0, null)]);

        var img = ImageLoader.Load(path);
        Assert.Equal(ImageFormat.Fits, img.Format);
        Assert.Equal(37, img.Image.Width);
        Assert.Equal(23, img.Image.Height);
        Assert.Equal(65535f, img.Image.WhiteLevel);
        Assert.Equal(BayerPattern.RGGB, img.Image.Bayer);
        Assert.Equal(src.Planes[0], img.Image.Planes[0]);
        Assert.Equal("Ha", img.Header.GetString("FILTER"));
        Assert.Equal(180.0, img.Header.GetDouble("EXPTIME"));
        Assert.True(ImageLoader.IsComplete(path));
    }

    [Fact]
    public void TruncatedFile_IsNotComplete_AndReadFails()
    {
        using var dir = new TempDir();
        var path = dir.File("a.fits");
        FitsWriter.Write16(path, Gradient(100, 100));
        var cut = dir.File("cut.fits");
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(cut, bytes[..(bytes.Length - 5000)]);

        Assert.False(ImageLoader.IsComplete(cut));
        Assert.Throws<InvalidDataException>(() => ImageLoader.Load(cut));
    }

    [Fact]
    public void HeaderOnly_TruncatedInHeader_IsNotComplete()
    {
        using var dir = new TempDir();
        var path = dir.File("h.fits");
        File.WriteAllText(path, "SIMPLE  =                    T".PadRight(80) + "BITPIX  =                   16".PadRight(80));
        Assert.False(ImageLoader.IsComplete(path));
    }

    [Fact]
    public void ParseCard_StringWithQuotesAndComment()
    {
        var c = FitsReader.ParseCard("OBJECT", "OBJECT  = 'O''Brien  '         / name of object".PadRight(80));
        Assert.Equal("O'Brien", c.Value);
        Assert.Equal("name of object", c.Comment);
        Assert.True(c.IsString);

        var n = FitsReader.ParseCard("EXPTIME", "EXPTIME =                180.0 / [s] Exposure".PadRight(80));
        Assert.Equal("180.0", n.Value);
    }

    [Fact]
    public void Float32_IsReadAndNormalized()
    {
        using var dir = new TempDir();
        var path = dir.File("f.fits");
        var sb = new StringBuilder();
        foreach (var c in new[] { "SIMPLE  =                    T", "BITPIX  =                  -32", "NAXIS   =                    2",
                                  "NAXIS1  =                    2", "NAXIS2  =                    2", "END" })
            sb.Append(c.PadRight(80));
        while (sb.Length % 2880 != 0) sb.Append(' ');
        var data = new byte[2880];
        float[] vals = [0f, 0.25f, 0.5f, 1f];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(i * 4), vals[i]);
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()).Concat(data).ToArray());

        var img = ImageLoader.Load(path);
        Assert.Equal(1f, img.Image.WhiteLevel);
        Assert.Equal(vals, img.Image.Planes[0]);
    }

    [Fact]
    public void BottomUp_IsFlippedToTopDown_AndBayerAdjusted()
    {
        using var dir = new TempDir();
        var path = dir.File("bu.fits");
        // 4 行なので、反転後の1行目は元の3行目（奇数行）→ ベイヤーの行が入れ替わる（RGGB → GBRG）
        var sb = new StringBuilder();
        foreach (var c in new[] { "SIMPLE  =                    T", "BITPIX  =                   16", "NAXIS   =                    2",
                                  "NAXIS1  =                    2", "NAXIS2  =                    4", "BZERO   =                32768",
                                  "ROWORDER= 'BOTTOM-UP'", "BAYERPAT= 'RGGB'", "END" })
            sb.Append(c.PadRight(80));
        while (sb.Length % 2880 != 0) sb.Append(' ');
        var data = new byte[2880];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(i * 2), (short)(i * 100 - 32768));
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()).Concat(data).ToArray());

        var img = ImageLoader.Load(path).Image;
        Assert.Equal([600f, 700f, 400f, 500f, 200f, 300f, 0f, 100f], img.Planes[0]);
        Assert.Equal(BayerPattern.GBRG, img.Bayer);
    }

    [Fact]
    public void Load_DoesNotModifySource_AndWorksWhileWriterHoldsFile()
    {
        using var dir = new TempDir();
        var path = dir.File("locked.fits");
        FitsWriter.Write16(path, Gradient(64, 64));
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var mtime = File.GetLastWriteTimeUtc(path);

        // 撮影ソフトが書き込み用に開いたままでも読めること
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            var img = ImageLoader.Load(path);
            Assert.Equal(64, img.Image.Width);
        }

        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void FitsWriter_NeverOverwrites()
    {
        using var dir = new TempDir();
        var path = dir.File("x.fits");
        FitsWriter.Write16(path, Gradient(8, 8));
        Assert.Throws<IOException>(() => FitsWriter.Write16(path, Gradient(8, 8)));
    }
}
