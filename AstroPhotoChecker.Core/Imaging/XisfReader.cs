using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary>
/// XISF 1.0（PixInsight 形式。N.I.N.A の保存形式の1つ）の読み込み。最初の Image だけを読む。
/// 非圧縮と zlib 圧縮（バイトシャッフルあり／なし）に対応する。LZ4 は未対応。
/// </summary>
public static class XisfReader
{
    private static readonly byte[] Signature = "XISF0100"u8.ToArray();

    public sealed record Layout(
        FitsHeader Header, int Width, int Height, int Channels, string SampleFormat,
        long DataOffset, long DataLength, string? Compression, bool Planar, bool BigEndian,
        double BoundsLow, double BoundsHigh, BayerPattern Bayer);

    public static bool IsXisf(ReadOnlySpan<byte> head) => head.Length >= 16 && head[..8].SequenceEqual(Signature);

    public static Layout ReadLayout(string path)
    {
        var head = SourceFile.ReadHead(path, 16);
        if (!IsXisf(head)) throw new InvalidDataException($"XISF ではない: {path}");
        int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8, 4));
        var all = SourceFile.ReadHead(path, 16 + len);
        if (all.Length < 16 + len) throw new InvalidDataException($"XISF ヘッダーが途中で切れている: {path}");
        return ParseLayout(all, path);
    }

    public static FitsHeader ReadHeader(string path) => ReadLayout(path).Header;

    public static bool IsComplete(string path)
    {
        try
        {
            var l = ReadLayout(path);
            return new FileInfo(path).Length >= l.DataOffset + l.DataLength;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or System.Xml.XmlException)
        {
            return false;
        }
    }

    public static (ImageData Image, FitsHeader Header) Read(string path)
        => Read(SourceFile.ReadAllBytes(path), path);

    public static (ImageData Image, FitsHeader Header) Read(byte[] bytes, string nameForErrors = "")
    {
        var l = ParseLayout(bytes, nameForErrors);
        if (bytes.LongLength < l.DataOffset + l.DataLength)
            throw new InvalidDataException($"XISF のデータが途中で切れている（書き込み途中の可能性）: {nameForErrors}");

        byte[] raw = bytes.AsSpan((int)l.DataOffset, (int)l.DataLength).ToArray();
        int itemSize = SampleSize(l.SampleFormat);
        if (l.Compression is { } comp) raw = Decompress(raw, comp, itemSize);

        int w = l.Width, h = l.Height, ch = l.Channels, n = w * h;
        if (raw.Length < (long)n * ch * itemSize) throw new InvalidDataException("XISF の画素データの長さが足りない");

        var planes = new float[ch][];
        for (int c = 0; c < ch; c++) planes[c] = new float[n];
        var span = raw.AsSpan();
        for (int c = 0; c < ch; c++)
        {
            var plane = planes[c];
            for (int i = 0; i < n; i++)
            {
                // Planar: 平面ごとに連続、Normal: 画素ごとにチャンネルが並ぶ
                int idx = l.Planar ? c * n + i : i * ch + c;
                plane[i] = ReadSample(span.Slice(idx * itemSize, itemSize), l.SampleFormat, l.BigEndian);
            }
        }

        float white = l.SampleFormat switch
        {
            "UInt8" => 255f,
            "UInt16" => 65535f,
            "UInt32" => uint.MaxValue,
            _ => (float)l.BoundsHigh,
        };
        if (l.SampleFormat is "Float32" or "Float64" && l.BoundsLow != 0)
        {
            // 下限が 0 でない範囲は 0 起点にずらす
            float lo = (float)l.BoundsLow;
            foreach (var p in planes) for (int i = 0; i < p.Length; i++) p[i] -= lo;
            white = (float)(l.BoundsHigh - l.BoundsLow);
        }

        var bayer = ch == 1 ? l.Bayer : BayerPattern.None;
        return (new ImageData(w, h, planes, white, bayer), l.Header);
    }

    private static Layout ParseLayout(byte[] bytes, string name)
    {
        if (!IsXisf(bytes)) throw new InvalidDataException($"XISF ではない: {name}");
        int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));
        if (bytes.Length < 16 + len) throw new InvalidDataException($"XISF ヘッダーが途中で切れている: {name}");
        var xml = Encoding.UTF8.GetString(bytes, 16, len).TrimEnd('\0', ' ', '\r', '\n');
        var doc = XDocument.Parse(xml);
        var image = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Image")
            ?? throw new InvalidDataException($"XISF に Image がない: {name}");

        var geometry = ((string?)image.Attribute("geometry") ?? "").Split(':');
        if (geometry.Length < 2) throw new InvalidDataException("XISF の geometry が不正");
        int w = int.Parse(geometry[0], CultureInfo.InvariantCulture);
        int h = int.Parse(geometry[1], CultureInfo.InvariantCulture);
        int ch = geometry.Length >= 3 ? int.Parse(geometry[^1], CultureInfo.InvariantCulture) : 1;
        if (geometry.Length > 3) throw new NotSupportedException("3次元以上の XISF 画像は未対応");
        if (ch is not (1 or 3)) throw new NotSupportedException($"チャンネル数 {ch} は未対応");

        var fmt = (string?)image.Attribute("sampleFormat") ?? throw new InvalidDataException("sampleFormat がない");
        if (fmt is not ("UInt8" or "UInt16" or "UInt32" or "Float32" or "Float64"))
            throw new NotSupportedException($"sampleFormat={fmt} は未対応");

        var loc = ((string?)image.Attribute("location") ?? "").Split(':');
        if (loc.Length != 3 || loc[0] != "attachment") throw new NotSupportedException("attachment 以外の XISF 画像の格納方法は未対応");
        long off = long.Parse(loc[1], CultureInfo.InvariantCulture);
        long size = long.Parse(loc[2], CultureInfo.InvariantCulture);

        double lo = 0, hi = 1;
        var bounds = (string?)image.Attribute("bounds");
        if (bounds != null)
        {
            var b = bounds.Split(':');
            lo = double.Parse(b[0], CultureInfo.InvariantCulture);
            hi = double.Parse(b[1], CultureInfo.InvariantCulture);
        }

        var header = new FitsHeader();
        foreach (var kw in image.Elements().Where(e => e.Name.LocalName == "FITSKeyword"))
        {
            var key = ((string?)kw.Attribute("name") ?? "").Trim().ToUpperInvariant();
            var raw = (string?)kw.Attribute("value") ?? "";
            var t = raw.Trim();
            bool isStr = t.StartsWith('\'');
            var val = isStr ? t.Trim('\'').Replace("''", "'").TrimEnd() : t;
            header.Add(new HeaderCard(key, val, (string?)kw.Attribute("comment"), isStr));
        }
        foreach (var prop in doc.Descendants().Where(e => e.Name.LocalName == "Property"))
        {
            var id = (string?)prop.Attribute("id");
            var val = (string?)prop.Attribute("value") ?? prop.Value;
            if (id != null && val != null) header.Properties.TryAdd(id, val);
        }

        var cfa = image.Elements().FirstOrDefault(e => e.Name.LocalName == "ColorFilterArray");
        var bayer = BayerInfo.Parse((string?)cfa?.Attribute("pattern"));
        if (bayer == BayerPattern.None) bayer = BayerInfo.FromHeader(header, h, false);

        return new Layout(header, w, h, ch, fmt, off, size,
            (string?)image.Attribute("compression"),
            !string.Equals((string?)image.Attribute("pixelStorage"), "Normal", StringComparison.OrdinalIgnoreCase),
            string.Equals((string?)image.Attribute("byteOrder"), "big", StringComparison.OrdinalIgnoreCase),
            lo, hi, bayer);
    }

    private static int SampleSize(string fmt) => fmt switch
    {
        "UInt8" => 1,
        "UInt16" => 2,
        "UInt32" or "Float32" => 4,
        "Float64" => 8,
        _ => throw new NotSupportedException(fmt),
    };

    private static float ReadSample(ReadOnlySpan<byte> s, string fmt, bool big) => fmt switch
    {
        "UInt8" => s[0],
        "UInt16" => big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s),
        "UInt32" => big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s),
        "Float32" => big ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s),
        "Float64" => (float)(big ? BinaryPrimitives.ReadDoubleBigEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s)),
        _ => 0,
    };

    /// <summary>compression="codec:元のサイズ[:要素サイズ]"。codec は zlib / zlib+sh に対応。</summary>
    private static byte[] Decompress(byte[] data, string spec, int itemSize)
    {
        var parts = spec.Split(':');
        var codec = parts[0].ToLowerInvariant();
        int uncompressed = int.Parse(parts[1], CultureInfo.InvariantCulture);
        bool shuffled = codec.EndsWith("+sh", StringComparison.Ordinal);
        var baseCodec = shuffled ? codec[..^3] : codec;
        if (baseCodec != "zlib") throw new NotSupportedException($"XISF の圧縮形式 {parts[0]} は未対応（zlib のみ対応）");

        var output = new byte[uncompressed];
        using (var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress))
        {
            int read = 0;
            while (read < output.Length)
            {
                int n = z.Read(output, read, output.Length - read);
                if (n == 0) break;
                read += n;
            }
        }
        if (!shuffled) return output;

        int size = parts.Length >= 3 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : itemSize;
        return Unshuffle(output, size);
    }

    private static byte[] Unshuffle(byte[] s, int itemSize)
    {
        if (itemSize <= 1) return s;
        int count = s.Length / itemSize;
        var d = new byte[s.Length];
        int k = 0;
        for (int j = 0; j < itemSize; j++)
            for (int i = 0; i < count; i++)
                d[i * itemSize + j] = s[k++];
        // 割り切れない端数はそのまま
        Array.Copy(s, count * itemSize, d, count * itemSize, s.Length - count * itemSize);
        return d;
    }
}
