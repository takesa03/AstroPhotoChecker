using System.Buffers.Binary;
using System.Text;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary>
/// FITS の読み込み（最初の HDU の画像だけ）。BITPIX 8/16/32/-32/-64、BZERO/BSCALE、
/// NAXIS=2（モノクロ・ベイヤー）と NAXIS=3（NAXIS3=3 のカラー）に対応する。
/// </summary>
public static class FitsReader
{
    private const int BlockSize = 2880;
    private const int CardSize = 80;

    /// <summary>ヘッダーとデータ部の位置。</summary>
    public sealed record Layout(FitsHeader Header, long DataOffset, long DataLength, int Width, int Height, int Depth, int BitPix);

    public static bool IsFits(ReadOnlySpan<byte> head)
        => head.Length >= 30 && Encoding.ASCII.GetString(head[..9]) == "SIMPLE  =";

    /// <summary>ヘッダーだけを読む（画素は読まない）。</summary>
    public static Layout ReadLayout(string path)
    {
        // ヘッダーは通常数ブロック。足りなければ広げて読み直す
        int size = BlockSize * 16;
        while (true)
        {
            var head = SourceFile.ReadHead(path, size);
            var layout = TryParseLayout(head, out bool needMore);
            if (layout != null) return layout;
            if (!needMore || head.Length < size) throw new InvalidDataException($"FITS ヘッダーの END が見つからない: {path}");
            size *= 4;
        }
    }

    public static FitsHeader ReadHeader(string path) => ReadLayout(path).Header;

    /// <summary>ファイルの長さがデータ部の終わりまで揃っているか（書き込み途中でないか）。</summary>
    public static bool IsComplete(string path)
    {
        try
        {
            var layout = ReadLayout(path);
            long len = new FileInfo(path).Length;
            return len >= layout.DataOffset + layout.DataLength;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static (ImageData Image, FitsHeader Header) Read(string path)
        => Read(SourceFile.ReadAllBytes(path), path);

    public static (ImageData Image, FitsHeader Header) Read(byte[] bytes, string nameForErrors = "")
    {
        var layout = TryParseLayout(bytes, out _) ?? throw new InvalidDataException($"FITS ヘッダーが読めない: {nameForErrors}");
        if (bytes.LongLength < layout.DataOffset + layout.DataLength)
            throw new InvalidDataException($"FITS のデータ部が途中で切れている（書き込み途中の可能性）: {nameForErrors}");

        var h = layout.Header;
        double bzero = h.GetDouble("BZERO") ?? 0;
        double bscale = h.GetDouble("BSCALE") ?? 1;
        int w = layout.Width, hgt = layout.Height, depth = layout.Depth;
        int n = w * hgt;
        int bpp = Math.Abs(layout.BitPix) / 8;
        var planes = new float[depth][];
        var span = bytes.AsSpan((int)layout.DataOffset, (int)layout.DataLength);
        float max = float.MinValue;

        for (int c = 0; c < depth; c++)
        {
            var plane = new float[n];
            var src = span.Slice(c * n * bpp, n * bpp);
            switch (layout.BitPix)
            {
                case 8:
                    for (int i = 0; i < n; i++) plane[i] = (float)(bzero + bscale * src[i]);
                    break;
                case 16:
                    for (int i = 0; i < n; i++) plane[i] = (float)(bzero + bscale * BinaryPrimitives.ReadInt16BigEndian(src.Slice(i * 2, 2)));
                    break;
                case 32:
                    for (int i = 0; i < n; i++) plane[i] = (float)(bzero + bscale * BinaryPrimitives.ReadInt32BigEndian(src.Slice(i * 4, 4)));
                    break;
                case -32:
                    for (int i = 0; i < n; i++) plane[i] = (float)(bzero + bscale * BinaryPrimitives.ReadSingleBigEndian(src.Slice(i * 4, 4)));
                    break;
                case -64:
                    for (int i = 0; i < n; i++) plane[i] = (float)(bzero + bscale * BinaryPrimitives.ReadDoubleBigEndian(src.Slice(i * 8, 8)));
                    break;
            }
            if (layout.BitPix < 0)
                foreach (var v in plane) if (!float.IsNaN(v) && v > max) max = v;
            planes[c] = plane;
        }

        // FITS は本来「下の行から」の並び。N.I.N.A などは ROWORDER='TOP-DOWN' を書く。
        // ここでは常に「上の行から」に揃える（ベイヤー配列の向きも合わせて補正する）。
        bool bottomUp = string.Equals(h.GetString("ROWORDER")?.Trim(), "BOTTOM-UP", StringComparison.OrdinalIgnoreCase);
        if (bottomUp)
            foreach (var p in planes) FlipVertical(p, w, hgt);

        float white = layout.BitPix switch
        {
            8 => (float)(bzero + bscale * 255),
            16 => (float)(bzero + bscale * short.MaxValue),   // BZERO=32768 なら 65535
            32 => (float)(bzero + bscale * int.MaxValue),
            _ => max <= 1.0001f ? 1f : max <= 65535.5f ? 65535f : max,
        };

        var bayer = depth == 1 ? BayerInfo.FromHeader(h, hgt, bottomUp) : BayerPattern.None;
        return (new ImageData(w, hgt, planes, white, bayer), h);
    }

    private static void FlipVertical(float[] p, int w, int h)
    {
        var tmp = new float[w];
        for (int y = 0; y < h / 2; y++)
        {
            var a = p.AsSpan(y * w, w);
            var b = p.AsSpan((h - 1 - y) * w, w);
            a.CopyTo(tmp);
            b.CopyTo(a);
            tmp.CopyTo(b);
        }
    }

    private static Layout? TryParseLayout(ReadOnlySpan<byte> bytes, out bool needMore)
    {
        needMore = false;
        if (!IsFits(bytes)) return null;
        var header = new FitsHeader();
        int pos = 0;
        bool end = false;
        while (pos + CardSize <= bytes.Length)
        {
            var card = Encoding.ASCII.GetString(bytes.Slice(pos, CardSize));
            pos += CardSize;
            var key = card[..8].TrimEnd();
            if (key == "END") { end = true; break; }
            header.Add(ParseCard(key, card));
        }
        if (!end) { needMore = true; return null; }

        long dataOffset = (pos + BlockSize - 1) / BlockSize * BlockSize;
        int bitpix = header.GetInt("BITPIX") ?? throw new InvalidDataException("BITPIX がない");
        if (bitpix is not (8 or 16 or 32 or -32 or -64)) throw new NotSupportedException($"BITPIX={bitpix} は未対応");
        int naxis = header.GetInt("NAXIS") ?? 0;
        if (naxis is not (2 or 3)) throw new NotSupportedException($"NAXIS={naxis} の画像は未対応");
        int w = header.GetInt("NAXIS1") ?? 0, h = header.GetInt("NAXIS2") ?? 0;
        int d = naxis == 3 ? header.GetInt("NAXIS3") ?? 1 : 1;
        if (w <= 0 || h <= 0) throw new InvalidDataException("NAXIS1/NAXIS2 が不正");
        if (d is not (1 or 3)) throw new NotSupportedException($"NAXIS3={d} は未対応（1か3のみ）");
        long dataLen = (long)w * h * d * Math.Abs(bitpix) / 8;
        return new Layout(header, dataOffset, dataLen, w, h, d, bitpix);
    }

    internal static HeaderCard ParseCard(string key, string card)
    {
        if (card.Length < 10 || card[8] != '=' || card[9] != ' ')
            return new HeaderCard(key, null, card.Length > 8 ? card[8..].TrimEnd() : null, false);

        var rest = card[10..];
        int i = 0;
        while (i < rest.Length && rest[i] == ' ') i++;
        if (i < rest.Length && rest[i] == '\'')
        {
            var sb = new StringBuilder();
            int j = i + 1;
            while (j < rest.Length)
            {
                if (rest[j] == '\'')
                {
                    if (j + 1 < rest.Length && rest[j + 1] == '\'') { sb.Append('\''); j += 2; continue; }
                    break;
                }
                sb.Append(rest[j]);
                j++;
            }
            var after = j + 1 < rest.Length ? rest[(j + 1)..] : "";
            int slash = after.IndexOf('/');
            var comment = slash >= 0 ? after[(slash + 1)..].Trim() : null;
            // FITS の文字列は末尾の空白に意味を持たない
            return new HeaderCard(key, sb.ToString().TrimEnd(), comment, true);
        }
        else
        {
            int slash = rest.IndexOf('/');
            var value = (slash >= 0 ? rest[..slash] : rest).Trim();
            var comment = slash >= 0 ? rest[(slash + 1)..].Trim() : null;
            return new HeaderCard(key, value, comment, false);
        }
    }
}
