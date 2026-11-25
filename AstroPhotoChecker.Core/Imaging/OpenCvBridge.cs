using OpenCvSharp;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary><see cref="ImageData"/> と OpenCV の Mat の相互変換。</summary>
public static class OpenCvBridge
{
    /// <summary>OpenCV の画像（グレー・BGR・BGRA、8U/16U/32F）から RGB の平面を作る。</summary>
    public static ImageData FromMat(Mat src)
    {
        int depth = src.Depth();
        float white = depth switch
        {
            MatType.CV_8U => 255f,
            MatType.CV_16U => 65535f,
            MatType.CV_32F or MatType.CV_64F => 1f,
            _ => throw new NotSupportedException($"未対応の画素の型: {src.Type()}"),
        };

        using var f = new Mat();
        src.ConvertTo(f, MatType.CV_32F);
        int ch = f.Channels();
        int w = f.Width, h = f.Height;

        if (ch == 1)
        {
            var plane = new float[w * h];
            CopyOut(f, plane);
            return new ImageData(w, h, [plane], white);
        }

        var parts = Cv2.Split(f);
        try
        {
            // OpenCV は BGR(A) の順
            var r = new float[w * h]; var g = new float[w * h]; var b = new float[w * h];
            CopyOut(parts[2], r); CopyOut(parts[1], g); CopyOut(parts[0], b);
            return new ImageData(w, h, [r, g, b], white);
        }
        finally
        {
            foreach (var p in parts) p.Dispose();
        }
    }

    /// <summary>1つの平面を CV_32FC1 の Mat にする（呼び出し側で Dispose）。</summary>
    public static Mat PlaneToMat(float[] plane, int width, int height)
    {
        var m = new Mat(height, width, MatType.CV_32FC1);
        m.SetArray(plane);
        return m;
    }

    private static void CopyOut(Mat m, float[] dst)
    {
        float[] arr;
        if (m.IsContinuous()) m.GetArray(out arr);
        else { using var c = m.Clone(); c.GetArray(out arr); }
        Array.Copy(arr, dst, dst.Length);
    }
}
