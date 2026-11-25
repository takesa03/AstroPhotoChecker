using OpenCvSharp;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary>表示用に作った画像と、使ったストレッチの値。</summary>
public sealed record PreviewResult(byte[] Encoded, int Width, int Height, StretchParams[] Params);

/// <summary>
/// ストレッチしたプレビュー画像（PNG/JPEG）を作る。元データは変更しない。
/// </summary>
public static class PreviewRenderer
{
    /// <param name="maxWidth">この幅を超えるなら縮小する（0 なら縮小しない）。</param>
    /// <param name="fixedParams">
    /// 指定すると、この値でストレッチする（基準画像と同じ値で並べて比べるため）。
    /// null なら <paramref name="settings"/> に従って画像ごとに決める。
    /// </param>
    /// <param name="format">".png" または ".jpg"。</param>
    public static PreviewResult Render(ImageData image, StretchSettings settings, int maxWidth = 0,
                                       StretchParams[]? fixedParams = null, string format = ".png")
    {
        var disp = Debayer.ForDisplay(image);
        var ps = fixedParams ?? Stretch.Resolve(disp, settings);
        var bytes = Stretch.ToDisplay8(disp, ps, settings);

        using var mat = new Mat(disp.Height, disp.Width, disp.Channels == 3 ? MatType.CV_8UC3 : MatType.CV_8UC1);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, mat.Data, bytes.Length);

        Mat outMat = mat;
        using var resized = new Mat();
        if (maxWidth > 0 && disp.Width > maxWidth)
        {
            int h = (int)Math.Round((double)disp.Height * maxWidth / disp.Width);
            Cv2.Resize(mat, resized, new Size(maxWidth, h), 0, 0, InterpolationFlags.Area);
            outMat = resized;
        }

        var prms = format == ".jpg" ? new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 92) } : Array.Empty<ImageEncodingParam>();
        Cv2.ImEncode(format, outMat, out var encoded, prms);
        return new PreviewResult(encoded, outMat.Width, outMat.Height, ps);
    }
}
