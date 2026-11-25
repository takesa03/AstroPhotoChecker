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

    private readonly Regex _regex;

    public FileNameTime(string? pattern = null)
    {
        _regex = new Regex(string.IsNullOrWhiteSpace(pattern) ? DefaultPattern : pattern,
                           RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public DateTime? Parse(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var m = _regex.Match(name);
        if (!m.Success) return null;
        int G(string g, int def) => m.Groups[g].Success && int.TryParse(m.Groups[g].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : def;
        try
        {
            return new DateTime(G("y", 0), G("M", 1), G("d", 1), G("h", 0), G("m", 0), G("s", 0), DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
