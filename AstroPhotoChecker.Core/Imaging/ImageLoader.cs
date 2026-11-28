using AstroPhotoChecker.Core.Capture;
using OpenCvSharp;

namespace AstroPhotoChecker.Core.Imaging;

public enum ImageFormat
{
    Unknown,
    Fits,
    Xisf,
    Tiff,
    Png,
    Jpeg,
    /// <summary>一眼レフ・ミラーレスの RAW（LibRaw）。</summary>
    Raw,
}

/// <summary>読み込んだ画像とヘッダー。</summary>
public sealed record LoadedImage(string Path, ImageFormat Format, ImageData Image, FitsHeader Header);

/// <summary>
/// 拡張子・先頭のシグネチャから形式を判定して読み込む。元ファイルは読み取り専用で1回だけ読む。
/// </summary>
public static class ImageLoader
{
    public static readonly string[] DefaultExtensions = [".fits", ".fit", ".fts", ".xisf", ".tif", ".tiff", ".png", ".jpg", ".jpeg", .. RawLoader.Extensions];

    public static ImageFormat DetectFormat(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".fits" or ".fit" or ".fts" => ImageFormat.Fits,
            ".xisf" => ImageFormat.Xisf,
            ".tif" or ".tiff" => ImageFormat.Tiff,
            ".png" => ImageFormat.Png,
            ".jpg" or ".jpeg" => ImageFormat.Jpeg,
            _ when RawLoader.IsRaw(path) => ImageFormat.Raw,
            _ => ImageFormat.Unknown,
        };
    }

    public static bool IsSupported(string path) => DetectFormat(path) != ImageFormat.Unknown;

    public static LoadedImage Load(string path)
    {
        var bytes = SourceFile.ReadAllBytes(path);
        var fmt = DetectFormat(path);
        // 拡張子が当てにならない場合に備えてシグネチャも見る
        if (FitsReader.IsFits(bytes)) fmt = ImageFormat.Fits;
        else if (XisfReader.IsXisf(bytes)) fmt = ImageFormat.Xisf;

        switch (fmt)
        {
            case ImageFormat.Fits:
            {
                var (img, h) = FitsReader.Read(bytes, path);
                return new LoadedImage(path, fmt, img, StellaShotMetadata.MergeInto(h, path));
            }
            case ImageFormat.Xisf:
            {
                var (img, h) = XisfReader.Read(bytes, path);
                return new LoadedImage(path, fmt, img, StellaShotMetadata.MergeInto(h, path));
            }
            case ImageFormat.Raw:
            {
                var (img, h) = RawLoader.Read(bytes, path);
                return new LoadedImage(path, fmt, img, h);
            }
            case ImageFormat.Tiff or ImageFormat.Png or ImageFormat.Jpeg:
                return new LoadedImage(path, fmt, DecodeRaster(bytes, path), new FitsHeader());
            default:
                throw new NotSupportedException($"未対応の形式: {path}");
        }
    }

    /// <summary>ヘッダーだけを読む（一覧の作成用。画素は読まない）。TIFF などは空のヘッダー。</summary>
    public static FitsHeader ReadHeader(string path) => DetectFormat(path) switch
    {
        ImageFormat.Fits => StellaShotMetadata.MergeInto(FitsReader.ReadHeader(path), path),
        ImageFormat.Xisf => StellaShotMetadata.MergeInto(XisfReader.ReadHeader(path), path),
        ImageFormat.Raw => RawLoader.ReadHeader(path),
        _ => new FitsHeader(),
    };

    /// <summary>
    /// ファイルが最後まで書き込まれているか。FITS/XISF はヘッダーが示すデータの長さと比べる。
    /// TIFF などは実際に読めるかで判断する。
    /// </summary>
    public static bool IsComplete(string path)
    {
        try
        {
            return DetectFormat(path) switch
            {
                ImageFormat.Fits => FitsReader.IsComplete(path),
                ImageFormat.Xisf => XisfReader.IsComplete(path),
                ImageFormat.Raw => RawLoader.IsComplete(path),
                ImageFormat.Unknown => false,
                _ => TryDecode(path),
            };
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool TryDecode(string path)
    {
        using var m = Cv2.ImDecode(SourceFile.ReadAllBytes(path), ImreadModes.Unchanged);
        return !m.Empty();
    }

    private static ImageData DecodeRaster(byte[] bytes, string path)
    {
        using var src = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
        if (src.Empty()) throw new InvalidDataException($"画像を読み込めない: {path}");
        return OpenCvBridge.FromMat(src);
    }
}
