namespace AstroPhotoChecker.Core.Imaging;

/// <summary>
/// 元の画像ファイルへのアクセスをここに集約する。**読み取り専用でしか開かない**。
/// </summary>
/// <remarks>
/// 撮影ソフト（N.I.N.A など）が書き込み中・移動中でも妨げないよう、
/// 共有モードは ReadWrite | Delete で開き、読み終えたらすぐ閉じる。
/// このアプリには元ファイルへ書き込む処理を持たせない（計画書 §4.5）。
/// </remarks>
public static class SourceFile
{
    public static FileStream OpenRead(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
               bufferSize: 1 << 16, FileOptions.SequentialScan);

    /// <summary>ファイル全体を一度にメモリへ読み込む（ネットワーク越しでもロックを長く持たないため）。</summary>
    public static byte[] ReadAllBytes(string path)
    {
        using var fs = OpenRead(path);
        long len = fs.Length;
        if (len > int.MaxValue) throw new NotSupportedException($"2GB を超えるファイルは未対応: {path}");
        var buf = new byte[len];
        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read != buf.Length) Array.Resize(ref buf, read);
        return buf;
    }

    /// <summary>先頭から最大 <paramref name="maxBytes"/> バイトだけ読む（ヘッダーの読み取り用）。</summary>
    public static byte[] ReadHead(string path, int maxBytes)
    {
        using var fs = OpenRead(path);
        var buf = new byte[(int)Math.Min(maxBytes, fs.Length)];
        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read != buf.Length) Array.Resize(ref buf, read);
        return buf;
    }
}
