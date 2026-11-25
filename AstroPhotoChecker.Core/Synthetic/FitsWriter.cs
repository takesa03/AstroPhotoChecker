using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Synthetic;

/// <summary>
/// 合成画像（テスト・検証用）を FITS に書き出す。16bit（BZERO=32768）、上の行から（ROWORDER='TOP-DOWN'）。
/// </summary>
/// <remarks>
/// **新しいファイルにしか書かない**（既にあれば例外）。撮影した元画像を上書きすることはない。
/// </remarks>
public static class FitsWriter
{
    public static void Write16(string path, ImageData img, IEnumerable<(string Key, object Value, string? Comment)>? extra = null)
    {
        var cards = new List<string>
        {
            Card("SIMPLE", true, "C# FITS"),
            Card("BITPIX", 16, null),
            Card("NAXIS", img.Channels == 3 ? 3 : 2, null),
            Card("NAXIS1", img.Width, null),
            Card("NAXIS2", img.Height, null),
        };
        if (img.Channels == 3) cards.Add(Card("NAXIS3", 3, null));
        cards.Add(Card("BZERO", 32768, null));
        cards.Add(Card("BSCALE", 1, null));
        cards.Add(Card("ROWORDER", "TOP-DOWN", "FITS Image Orientation"));
        if (img.IsBayer) cards.Add(Card("BAYERPAT", img.Bayer.ToString(), "Sensor Bayer pattern"));
        if (extra != null) foreach (var (k, v, c) in extra) cards.Add(Card(k, v, c));
        cards.Add("END".PadRight(80));

        var header = new StringBuilder();
        foreach (var c in cards) header.Append(c);
        while (header.Length % 2880 != 0) header.Append(' ');

        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        fs.Write(Encoding.ASCII.GetBytes(header.ToString()));

        float scale = 65535f / img.WhiteLevel;
        var buf = new byte[img.Width * 2];
        long written = 0;
        foreach (var plane in img.Planes)
        {
            for (int y = 0; y < img.Height; y++)
            {
                for (int x = 0; x < img.Width; x++)
                {
                    float v = plane[y * img.Width + x] * scale;
                    int u = float.IsNaN(v) ? 0 : (int)Math.Clamp(MathF.Round(v), 0, 65535);
                    BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(x * 2, 2), (short)(u - 32768));
                }
                fs.Write(buf);
                written += buf.Length;
            }
        }
        int pad = (int)((2880 - written % 2880) % 2880);
        if (pad > 0) fs.Write(new byte[pad]);
    }

    private static string Card(string key, object value, string? comment)
    {
        string v = value switch
        {
            bool b => (b ? "T" : "F").PadLeft(20),
            string s => ("'" + s.Replace("'", "''").PadRight(8) + "'").PadRight(20),
            int i => i.ToString(CultureInfo.InvariantCulture).PadLeft(20),
            double d => d.ToString("R", CultureInfo.InvariantCulture).PadLeft(20),
            float f => ((double)f).ToString("R", CultureInfo.InvariantCulture).PadLeft(20),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!.PadLeft(20),
        };
        var s2 = key.PadRight(8)[..8] + "= " + v + (comment != null ? " / " + comment : "");
        return s2.Length > 80 ? s2[..80] : s2.PadRight(80);
    }
}
