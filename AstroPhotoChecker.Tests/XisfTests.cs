using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Tests;

public class XisfTests
{
    /// <summary>最小限の XISF を作る（UInt16、モノクロ、ベイヤー）。</summary>
    private static byte[] BuildXisf(ushort[] pixels, int w, int h, string? compression = null, bool shuffle = false, bool truncate = false)
    {
        var raw = new byte[pixels.Length * 2];
        for (int i = 0; i < pixels.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i * 2), pixels[i]);

        byte[] payload = raw;
        string compAttr = "";
        if (compression == "zlib")
        {
            var src = raw;
            if (shuffle)
            {
                src = new byte[raw.Length];
                int n = raw.Length / 2, k = 0;
                for (int j = 0; j < 2; j++) for (int i = 0; i < n; i++) src[k++] = raw[i * 2 + j];
            }
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(src);
            payload = ms.ToArray();
            compAttr = shuffle ? $" compression=\"zlib+sh:{raw.Length}:2\"" : $" compression=\"zlib:{raw.Length}\"";
        }

        // ヘッダーの長さが決まらないと位置が決まらないので、位置は固定の 4096 にする
        const int dataOffset = 4096;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <xisf version="1.0" xmlns="http://www.pixinsight.com/xisf">
              <Image geometry="{w}:{h}:1" sampleFormat="UInt16" colorSpace="Gray" location="attachment:{dataOffset}:{payload.Length}"{compAttr}>
                <FITSKeyword name="IMAGETYP" value="'LIGHT'" comment="Type of exposure"/>
                <FITSKeyword name="EXPTIME" value="120." comment="[s]"/>
                <FITSKeyword name="FILTER" value="'L'" comment=""/>
                <FITSKeyword name="DATE-OBS" value="'2026-10-11T12:00:00.000'" comment=""/>
                <ColorFilterArray pattern="RGGB" width="2" height="2"/>
              </Image>
              <Metadata>
                <Property id="XISF:CreatorApplication" type="String">N.I.N.A. 3.2.0.9001</Property>
              </Metadata>
            </xisf>
            """;
        var xmlBytes = Encoding.UTF8.GetBytes(xml);
        var file = new byte[dataOffset + payload.Length];
        "XISF0100"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)xmlBytes.Length);
        xmlBytes.CopyTo(file, 16);
        payload.CopyTo(file, dataOffset);
        return truncate ? file[..(file.Length - 10)] : file;
    }

    private static ushort[] Pixels(int n) => Enumerable.Range(0, n).Select(i => (ushort)(i * 37 % 65536)).ToArray();

    [Theory]
    [InlineData(null, false)]
    [InlineData("zlib", false)]
    [InlineData("zlib", true)]
    public void Read_UInt16(string? comp, bool shuffle)
    {
        using var dir = new TempDir();
        var path = dir.File("a.xisf");
        var px = Pixels(6 * 4);
        File.WriteAllBytes(path, BuildXisf(px, 6, 4, comp, shuffle));

        var img = ImageLoader.Load(path);
        Assert.Equal(ImageFormat.Xisf, img.Format);
        Assert.Equal(6, img.Image.Width);
        Assert.Equal(4, img.Image.Height);
        Assert.Equal(65535f, img.Image.WhiteLevel);
        Assert.Equal(BayerPattern.RGGB, img.Image.Bayer);
        Assert.Equal(px.Select(v => (float)v).ToArray(), img.Image.Planes[0]);
        Assert.Equal("LIGHT", img.Header.GetString("IMAGETYP"));
        Assert.True(ImageLoader.IsComplete(path));
    }

    [Fact]
    public void CaptureInfo_FromXisf_DetectsNina()
    {
        using var dir = new TempDir();
        var path = dir.File("a.xisf");
        File.WriteAllBytes(path, BuildXisf(Pixels(16), 4, 4));
        var info = new CaptureInfoReader().ReadFromFile(path);
        Assert.Equal("N.I.N.A", info.SoftwareProfile);
        Assert.Equal(120, info.ExposureSec);
        Assert.Equal("L", info.FilterGroup);
        Assert.Equal(new DateTime(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc), info.ObservationTimeUtc);
    }

    [Fact]
    public void Truncated_IsNotComplete()
    {
        using var dir = new TempDir();
        var path = dir.File("t.xisf");
        File.WriteAllBytes(path, BuildXisf(Pixels(16), 4, 4, truncate: true));
        Assert.False(ImageLoader.IsComplete(path));
        Assert.Throws<InvalidDataException>(() => ImageLoader.Load(path));
    }
}
