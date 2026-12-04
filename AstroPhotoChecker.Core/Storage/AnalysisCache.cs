using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AstroPhotoChecker.Core.Analysis;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>
/// フレームの解析結果（星の計測・線・撮影情報）を、ファイルごとに保存しておく。
/// 監視を始め直したとき、ファイルが変わっていなければ画像を読み直さずにこれを使う（判定は基準に合わせてやり直す）。
/// 保存先はアプリの settings の下（撮影フォルダには書かない）。撮影情報に観測地が入ることがあるので Git 管理外の場所に置く。
/// ファイルの大きさ・更新時刻、または解析の条件（<see cref="Signature"/>）が変わっていれば使わない。
/// </summary>
public sealed class AnalysisCache
{
    /// <summary>解析の中身を変えたら上げる（古いキャッシュを使わないため）。</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _dir;

    /// <param name="directory">保存先のフォルダ（撮影フォルダごとに分ける）。</param>
    /// <param name="signature">解析の条件（設定・ヘッダーの対応表など）。変わったら古いものは使わない。</param>
    public AnalysisCache(string directory, string signature)
    {
        _dir = directory;
        Signature = $"{FormatVersion}:{signature}";
    }

    public string Signature { get; }

    /// <summary>撮影フォルダごとのキャッシュの置き場所（root の下に、フォルダのパスから作った名前で）。</summary>
    public static string DirectoryFor(string root, string watchFolder)
        => Path.Combine(root, Hash(Path.GetFullPath(watchFolder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())[..16]);

    /// <summary>条件の文字列を短い指紋にする。</summary>
    public static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private string FileFor(string imagePath, string kind)
        => Path.Combine(_dir, Hash(Path.GetFullPath(imagePath).ToUpperInvariant())[..24] + kind);

    private sealed record Entry<T>(string Signature, string FileName, long Size, long WriteTicksUtc, T Value);

    /// <summary>保存してある解析結果（ファイルが変わっていない場合だけ）。FilePath は今のパスに直す。</summary>
    public FrameAnalysis? TryLoad(string imagePath)
    {
        var e = Read<FrameAnalysis>(imagePath, ".json");
        if (e == null) return null;
        return e with { FilePath = imagePath, Capture = e.Capture with { FilePath = imagePath } };
    }

    public void Save(FrameAnalysis a) => Write(a.FilePath, ".json", a);

    /// <summary>解析のほかに付けておく値（プレートソルブの解など）。</summary>
    public T? TryLoadExtra<T>(string imagePath, string name) where T : class => Read<T>(imagePath, "." + name + ".json");

    public void SaveExtra<T>(string imagePath, string name, T value) => Write(imagePath, "." + name + ".json", value);

    private T? Read<T>(string imagePath, string kind) where T : class
    {
        try
        {
            var f = FileFor(imagePath, kind);
            if (!File.Exists(f)) return null;
            var info = new FileInfo(imagePath);
            if (!info.Exists) return null;
            var e = JsonSerializer.Deserialize<Entry<T>>(File.ReadAllBytes(f), Json);
            if (e == null || e.Signature != Signature || e.Size != info.Length || e.WriteTicksUtc != info.LastWriteTimeUtc.Ticks
                || !string.Equals(e.FileName, info.Name, StringComparison.OrdinalIgnoreCase)) return null;
            return e.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;   // 壊れていたら読み直すだけ
        }
    }

    private void Write<T>(string imagePath, string kind, T value)
    {
        try
        {
            var info = new FileInfo(imagePath);
            if (!info.Exists) return;
            Directory.CreateDirectory(_dir);
            var f = FileFor(imagePath, kind);
            var tmp = f + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(new Entry<T>(Signature, info.Name, info.Length, info.LastWriteTimeUtc.Ticks, value), Json));
            File.Move(tmp, f, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 保存できなくても判定には影響しない（次回は読み直す）
        }
    }
}
