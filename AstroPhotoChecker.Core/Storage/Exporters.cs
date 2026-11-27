using System.Globalization;
using System.Text;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>書き出すフレームの選び方。</summary>
public sealed record ExportOptions
{
    /// <summary>注意のフレームも採用する（警告と除外フォルダに移したものは採用しない）。</summary>
    public bool IncludeCaution { get; init; } = true;
    /// <summary>このスコア未満は採用しない（0 なら使わない）。</summary>
    public double MinScore { get; init; }
    /// <summary>フィルターのグループで絞る（null ならすべて）。</summary>
    public string? FilterGroup { get; init; }
}

/// <summary>スタック用のフレームの一覧の書き出し（計画書 §6「外部ツール向け出力」）。元の画像には触れない。</summary>
public static class Exporters
{
    /// <summary>採用するフレーム（撮影時刻の順）。除外フォルダに移したものは、移した記録があれば除く。</summary>
    public static IReadOnlyList<FrameRecord> Accepted(IEnumerable<FrameRecord> records, IEnumerable<FileAction>? currentlyRejected, ExportOptions? options = null)
    {
        var o = options ?? new ExportOptions();
        var rejected = new HashSet<string>((currentlyRejected ?? []).Select(a => a.File), StringComparer.OrdinalIgnoreCase);
        return records
            .Where(r => !rejected.Contains(r.File))
            .Where(r => r.Level < (int)CheckLevel.Warning)
            .Where(r => o.IncludeCaution || r.Level == (int)CheckLevel.Normal)
            .Where(r => o.MinScore <= 0 || (r.Metrics.GetValueOrDefault("score") ?? 100) >= o.MinScore)
            .Where(r => o.FilterGroup == null || string.Equals(r.FilterGroup, o.FilterGroup, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.ObservationTimeUtc)
            .ToList();
    }

    /// <summary>DeepSkyStacker のファイルリスト（.txt）。採用フレームはチェックを付け、除いたフレームはチェックを外して載せる。</summary>
    public static void WriteDssList(string path, string folder, IReadOnlyList<FrameRecord> all, IReadOnlyCollection<FrameRecord> accepted)
    {
        var ok = new HashSet<string>(accepted.Select(r => r.File), StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.Append("DSS file list\r\n");
        sb.Append("CHECKED\tTYPE\tFILE\r\n");
        foreach (var r in all.OrderBy(r => r.ObservationTimeUtc))
        {
            var full = Path.GetFullPath(Path.Combine(folder, r.File));
            if (!File.Exists(full)) continue;   // 除外フォルダに移したものなど
            sb.Append(ok.Contains(r.File) ? "1" : "0").Append("\tlight\t").Append(full).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>採用フレームのパスの一覧（1 行に 1 つ）。Siril・PixInsight などで読み込む元に使う。</summary>
    public static void WriteList(string path, string folder, IEnumerable<FrameRecord> accepted)
        => File.WriteAllLines(path, accepted.Select(r => Path.GetFullPath(Path.Combine(folder, r.File))), new UTF8Encoding(false));

    /// <summary>
    /// 重み付きの一覧（CSV：ファイル, スコア, FWHM, 星の数）。PixInsight の重み付けや表計算での確認用。
    /// </summary>
    public static void WriteWeights(string path, string folder, IEnumerable<FrameRecord> accepted)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("file,score,weight,fwhmPx,stars,filterGroup\r\n");
        var list = accepted.ToList();
        double max = list.Select(r => r.Metrics.GetValueOrDefault("score") ?? 0).DefaultIfEmpty(1).Max();
        foreach (var r in list)
        {
            double score = r.Metrics.GetValueOrDefault("score") ?? 0;
            sb.Append('"').Append(Path.GetFullPath(Path.Combine(folder, r.File)).Replace("\"", "\"\"")).Append("\",")
              .Append(score.ToString("0.0", inv)).Append(',')
              .Append((max > 0 ? score / max : 0).ToString("0.000", inv)).Append(',')
              .Append((r.Metrics.GetValueOrDefault("stars.fwhmPx") ?? 0).ToString("0.00", inv)).Append(',')
              .Append((r.Metrics.GetValueOrDefault("stars.count") ?? 0).ToString("0", inv)).Append(',')
              .Append(r.FilterGroup).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }
}
