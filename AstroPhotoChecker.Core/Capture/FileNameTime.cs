using System.Globalization;
using System.Text.RegularExpressions;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>
/// ファイル名から撮影日時を読む。パターンは正規表現の名前付きグループ
/// (?&lt;y&gt;)(?&lt;M&gt;)(?&lt;d&gt;)(?&lt;h&gt;)(?&lt;m&gt;)(?&lt;s&gt;) で指定する（秒は省略可）。
/// 読んだ時刻は現地時刻とみなす（N.I.N.A のファイル名は現地時刻）。
/// </summary>
public sealed class FileNameTime
{
    /// <summary>N.I.N.A の既定（yyyy-MM-dd_HH-mm-ss）。区切りは - _ . 空白 T を許す。</summary>
    public const string DefaultPattern =
        @"(?<y>\d{4})[-_.]?(?<M>\d{2})[-_.]?(?<d>\d{2})[ _T-]+(?<h>\d{2})[-_.:]?(?<m>\d{2})[-_.:]?(?<s>\d{2})";

    /// <summary>StellaShot の既定（yyMMdd_HHmm_対象…、秒なし）。ファイル名の先頭だけ見る。</summary>
    public const string StellaShotPattern = @"^(?<yy>\d{2})(?<M>\d{2})(?<d>\d{2})_(?<h>\d{2})(?<m>\d{2})(?:_|$)";

    private readonly Regex _regex;
    private readonly Regex? _fallback;

    public FileNameTime(string? pattern = null)
    {
        // 設定のパターンが正規表現として正しくなければ既定に戻す
        Regex? custom = null;
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            try { custom = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled); }
            catch (ArgumentException) { pattern = null; }
        }
        _regex = custom ?? new Regex(DefaultPattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
        // 既定のパターンのときは StellaShot の形も試す
        if (string.IsNullOrWhiteSpace(pattern)) _fallback = new Regex(StellaShotPattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public DateTime? Parse(string path) => ParseWithPrecision(path)?.Time;

    /// <summary>日時と、その細かさ（秒。秒が無いパターンなら 60）。</summary>
    public (DateTime Time, int PrecisionSec)? ParseWithPrecision(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var m = _regex.Match(name);
        if (!m.Success && _fallback != null) m = _fallback.Match(name);
        if (!m.Success) return null;
        int G(string g, int def) => m.Groups[g].Success && int.TryParse(m.Groups[g].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : def;
        try
        {
            int year = m.Groups["yy"].Success ? 2000 + G("yy", 0) : G("y", 0);
            int prec = m.Groups["s"].Success ? 1 : 60;
            return (new DateTime(year, G("M", 1), G("d", 1), G("h", 0), G("m", 0), G("s", 0), DateTimeKind.Unspecified), prec);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
