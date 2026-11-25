using OpenCvSharp;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary>カラーカメラの生データ（ベイヤー配列）からカラー画像を作る。</summary>
public static class Debayer
{
    /// <summary>
    /// スーパーピクセル方式：2×2 画素を1画素にまとめる（R・G の平均・B）。サイズは縦横半分。
    /// 補間をしないので速く、色ずれもない。プレビューと解析に使う。
    /// </summary>
    public static ImageData SuperPixel(ImageData src)
    {
        if (!src.IsBayer) throw new ArgumentException("ベイヤー配列の画像ではない", nameof(src));
        int w = src.Width / 2, h = src.Height / 2;
        var idx = BayerInfo.ColorIndexes(src.Bayer);
        var r = new float[w * h]; var g = new float[w * h]; var b = new float[w * h];
        var outs = new[] { r, g, b };
        var p = src.Planes[0];
        int sw = src.Width;

        Parallel.For(0, h, y =>
        {
            int row0 = 2 * y * sw, row1 = row0 + sw;
            for (int x = 0; x < w; x++)
            {
                int o = y * w + x;
                float v0 = p[row0 + 2 * x], v1 = p[row0 + 2 * x + 1], v2 = p[row1 + 2 * x], v3 = p[row1 + 2 * x + 1];
                float gsum = 0;
                Span<float> vs = [v0, v1, v2, v3];
                for (int k = 0; k < 4; k++)
                {
                    if (idx[k] == 1) gsum += vs[k];
                    else outs[idx[k]][o] = vs[k];
                }
                g[o] = gsum * 0.5f;
            }
        });
        return new ImageData(w, h, [r, g, b], src.WhiteLevel);
    }

    /// <summary>OpenCV の双線形補間による原寸のデベイヤー。</summary>
    public static ImageData Bilinear(ImageData src)
    {
        if (!src.IsBayer) throw new ArgumentException("ベイヤー配列の画像ではない", nameof(src));
        float scale = 65535f / src.WhiteLevel;
        using var f = OpenCvBridge.PlaneToMat(src.Planes[0], src.Width, src.Height);
        using var u16 = new Mat();
        f.ConvertTo(u16, MatType.CV_16UC1, scale);
        using var bgr = new Mat();
        Cv2.CvtColor(u16, bgr, OpenCvCode(src.Bayer));
        using var bgrF = new Mat();
        bgr.ConvertTo(bgrF, MatType.CV_32FC3, 1.0 / scale);
        var img = OpenCvBridge.FromMat(bgrF);
        return new ImageData(img.Width, img.Height, img.Planes, src.WhiteLevel);
    }

    /// <summary>
    /// OpenCV の変換コード。OpenCV のベイヤーの名前は「2行目・2列目から始まる 2×2」で付いているため、
    /// センサーの左上が RGGB なら BayerBG を指定する（テストで確認済み）。
    /// </summary>
    internal static ColorConversionCodes OpenCvCode(BayerPattern p) => p switch
    {
        BayerPattern.RGGB => ColorConversionCodes.BayerBG2BGR,
        BayerPattern.BGGR => ColorConversionCodes.BayerRG2BGR,
        BayerPattern.GRBG => ColorConversionCodes.BayerGB2BGR,
        BayerPattern.GBRG => ColorConversionCodes.BayerGR2BGR,
        _ => throw new ArgumentException("ベイヤー配列ではない", nameof(p)),
    };

    /// <summary>
    /// 表示・解析向けのカラー画像にする。ベイヤーならスーパーピクセル（半分のサイズ）、
    /// それ以外はそのまま返す。
    /// </summary>
    public static ImageData ForDisplay(ImageData src) => src.IsBayer ? SuperPixel(src) : src;

    /// <summary>輝度の1平面（解析用）。ベイヤーはスーパーピクセルにしてから平均する。</summary>
    public static float[] Luminance(ImageData src, out int width, out int height)
    {
        var img = ForDisplay(src);
        width = img.Width; height = img.Height;
        if (img.Channels == 1) return img.Planes[0];
        var r = img.Planes[0]; var g = img.Planes[1]; var b = img.Planes[2];
        var lum = new float[r.Length];
        for (int i = 0; i < lum.Length; i++) lum[i] = (r[i] + g[i] + b[i]) / 3f;
        return lum;
    }
}
