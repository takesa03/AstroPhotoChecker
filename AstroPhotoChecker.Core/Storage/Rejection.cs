using System.Text;
using System.Text.Json;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>除外の判断の設定（計画書 §5.3）。</summary>
public sealed record RejectionOptions
{
    /// <summary>警告のフレームを除外する。</summary>
    public bool RejectWarnings { get; init; } = true;
    /// <summary>警告でも、この分類だけなら除外しない（流星は残したい人もいる）。</summary>
    public IReadOnlyList<string> KeepCategories { get; init; } = [ReasonCategory.Meteor];
    /// <summary>セッションの中で相対的にスコアが低いフレームを除外する（中央値 − k × MAD を下回る）。</summary>
    public bool RejectRelativeLowScore { get; init; } = true;
    public double LowScoreK { get; init; } = 3.0;
    /// <summary>相対的な判断をする最小の枚数（少ないと中央値が当てにならない）。</summary>
    public int MinFramesForRelative { get; init; } = 8;
    /// <summary>スコアがこれ未満なら除外（0 なら使わない）。</summary>
    public double MinScore { get; init; } = 0;
}

/// <summary>除外の候補。</summary>
public sealed record RejectionCandidate(string File, double Score, int Level, string Category, string Why);

/// <summary>記録（frames.jsonl）から除外の候補を選ぶ。相対的な判断はフィルターのグループごと。</summary>
public static class RejectionPlanner
{
    public static IReadOnlyList<RejectionCandidate> Plan(IEnumerable<FrameRecord> records, RejectionOptions? options = null)
    {
        var o = options ?? new RejectionOptions();
        var list = records.ToList();
        var result = new List<RejectionCandidate>();
        foreach (var grp in list.GroupBy(r => r.FilterGroup))
        {
            var scores = grp.Select(r => r.Metrics.GetValueOrDefault("score")).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            double limit = double.NegativeInfinity;
            if (o.RejectRelativeLowScore && scores.Count >= o.MinFramesForRelative)
            {
                double med = Robust.Median(scores);
                double mad = 1.4826 * Robust.Median(scores.Select(s => Math.Abs(s - med)));
                limit = med - o.LowScoreK * Math.Max(mad, 2.0);   // MAD が極端に小さいときに除外しすぎないよう下限を置く
            }
            foreach (var r in grp)
            {
                double score = r.Metrics.GetValueOrDefault("score") ?? double.NaN;
                var cats = r.Categories.Where(c => !o.KeepCategories.Contains(c)).ToList();
                if (o.RejectWarnings && r.Level >= (int)CheckLevel.Warning && cats.Count > 0)
                {
                    result.Add(new RejectionCandidate(r.File, score, r.Level, cats[0], string.Join(" / ", r.Reasons.Where(x => x != "基準フレーム"))));
                    continue;
                }
                if (!double.IsNaN(score) && (score < limit || (o.MinScore > 0 && score < o.MinScore)))
                    result.Add(new RejectionCandidate(r.File, score, r.Level, ReasonCategory.LowScore,
                        $"スコア {score:F0}（このグループの中で低い。目安 {Math.Max(limit, o.MinScore):F0} 未満）"));
            }
        }
        return result;
    }
}

/// <summary>退避の操作の記録（AstroPhotoChecker.actions.jsonl の1行）。</summary>
public sealed record FileAction
{
    public required DateTime TimeUtc { get; init; }
    /// <summary>"reject"（除外フォルダへ移した）か "restore"（元に戻した）。</summary>
    public required string Action { get; init; }
    /// <summary>元の場所（撮影フォルダからの相対パス）。</summary>
    public required string File { get; init; }
    /// <summary>移した先（撮影フォルダからの相対パス）。</summary>
    public required string To { get; init; }
    public IReadOnlyList<string> Sidecars { get; init; } = [];
    public string? Category { get; init; }
    public string? Why { get; init; }
}

/// <summary>1 ファイルの退避・復元の結果。</summary>
public sealed record MoveResult(string File, bool Done, string Message, IReadOnlyList<string> Sidecars);

/// <summary>
/// 除外フォルダへの退避と、元に戻す処理（計画書 §6）。
/// </summary>
/// <remarks>
/// - 移動だけを行い、削除はしない。移す先に同じ名前のファイルがあれば上書きせずに飛ばす。
/// - 撮影ソフトが書き込み中・開いている（排他で開けない）ファイルは動かさない。
/// - 同じ名前の付随ファイル（.wcs・.xmp・SharpCap の .CameraSettings.txt など）も一緒に動かす。
/// - 操作は AstroPhotoChecker.actions.jsonl に追記し、元に戻すときに使う。
/// </remarks>
public sealed class FrameMover
{
    public const string RejectFolderName = "_rejected";
    public const string ActionsFileName = "AstroPhotoChecker.actions.jsonl";
    public static readonly string[] DefaultSidecarExtensions = [".wcs", ".ini", ".xmp", ".CameraSettings.txt", ".metadata.json"];

    private readonly object _gate = new();

    public FrameMover(string folder, IReadOnlyList<string>? sidecarExtensions = null)
    {
        Folder = Path.GetFullPath(folder);
        SidecarExtensions = sidecarExtensions ?? DefaultSidecarExtensions;
    }

    public string Folder { get; }
    public IReadOnlyList<string> SidecarExtensions { get; }
    public string ActionsPath => Path.Combine(Folder, ActionsFileName);

    private string Full(string rel) => Path.GetFullPath(Path.Combine(Folder, rel));
    private string Rel(string full) => Path.GetRelativePath(Folder, full).Replace('\\', '/');

    /// <summary>除外フォルダへの移す先（理由別のサブフォルダにするか選べる。元のサブフォルダの構成は保つ）。</summary>
    public string DestinationOf(string relFile, string? category, bool byCategory)
    {
        var parts = new List<string> { RejectFolderName };
        if (byCategory && !string.IsNullOrEmpty(category)) parts.Add(category);
        parts.Add(relFile.Replace('/', Path.DirectorySeparatorChar));
        return Path.Combine(Folder, Path.Combine(parts.ToArray()));
    }

    /// <summary>付随ファイル（同じフォルダの「拡張子を除いた名前 + 付随の拡張子」または「名前 + 付随の拡張子」）。</summary>
    public IReadOnlyList<string> SidecarsOf(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath)!;
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var name = Path.GetFileName(fullPath);
        var found = new List<string>();
        foreach (var ext in SidecarExtensions)
            foreach (var cand in new[] { Path.Combine(dir, stem + ext), Path.Combine(dir, name + ext) })
                if (File.Exists(cand) && !found.Contains(cand, StringComparer.OrdinalIgnoreCase)) found.Add(cand);
        return found;
    }

    /// <summary>除外フォルダへ移す。<paramref name="dryRun"/> なら何もせず、移す予定だけを返す。</summary>
    public MoveResult Reject(string relFile, string? category, bool byCategory, string? why = null, bool dryRun = false)
    {
        var src = Full(relFile);
        if (!File.Exists(src)) return new MoveResult(relFile, false, "ファイルが見つからない（既に移したか、名前が変わった）", []);
        var dst = DestinationOf(relFile, category, byCategory);
        var sidecars = SidecarsOf(src);
        if (File.Exists(dst)) return new MoveResult(relFile, false, $"移す先に同じ名前のファイルがある: {Rel(dst)}", []);
        if (IsLocked(src)) return new MoveResult(relFile, false, "ファイルが使用中（撮影ソフトが書き込み中など）", []);
        if (dryRun) return new MoveResult(relFile, false, $"移す予定: {Rel(dst)}", sidecars.Select(Rel).ToList());

        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Move(src, dst);
        var movedSidecars = new List<string>();
        foreach (var sc in sidecars)
        {
            var scDst = Path.Combine(Path.GetDirectoryName(dst)!, Path.GetFileName(sc));
            if (File.Exists(scDst) || IsLocked(sc)) continue;
            File.Move(sc, scDst);
            movedSidecars.Add(Rel(sc));
        }
        Append(new FileAction { TimeUtc = DateTime.UtcNow, Action = "reject", File = relFile, To = Rel(dst), Sidecars = movedSidecars, Category = category, Why = why });
        return new MoveResult(relFile, true, $"移した: {Rel(dst)}", movedSidecars);
    }

    /// <summary>今も除外フォルダにある（移したあと元に戻していない）ファイル。</summary>
    public IReadOnlyList<FileAction> CurrentlyRejected()
    {
        var last = new Dictionary<string, FileAction>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in ReadActions()) last[a.File] = a;
        return last.Values.Where(a => a.Action == "reject").OrderBy(a => a.TimeUtc).ToList();
    }

    /// <summary>元の場所に戻す。元の場所に同じ名前のファイルがあれば上書きしない。</summary>
    public MoveResult Restore(string relFile)
    {
        var act = CurrentlyRejected().LastOrDefault(a => string.Equals(a.File, relFile, StringComparison.OrdinalIgnoreCase));
        if (act == null) return new MoveResult(relFile, false, "除外フォルダに移した記録がない", []);
        var from = Full(act.To);
        var to = Full(act.File);
        if (!File.Exists(from)) return new MoveResult(relFile, false, $"除外フォルダにファイルがない: {act.To}", []);
        if (File.Exists(to)) return new MoveResult(relFile, false, "元の場所に同じ名前のファイルがある", []);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
        var restored = new List<string>();
        foreach (var sc in act.Sidecars)
        {
            var scFrom = Path.Combine(Path.GetDirectoryName(from)!, Path.GetFileName(sc));
            var scTo = Full(sc);
            if (File.Exists(scFrom) && !File.Exists(scTo)) { File.Move(scFrom, scTo); restored.Add(sc); }
        }
        Append(new FileAction { TimeUtc = DateTime.UtcNow, Action = "restore", File = act.File, To = act.To, Sidecars = restored, Category = act.Category });
        RemoveEmptyFolders(Path.GetDirectoryName(from)!);
        return new MoveResult(relFile, true, "元の場所に戻した", restored);
    }

    /// <summary>除外フォルダの中の空になったフォルダを片づける（ファイルは消さない）。</summary>
    private void RemoveEmptyFolders(string dir)
    {
        var root = Path.Combine(Folder, RejectFolderName);
        while (dir.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            if (string.Equals(dir, root, StringComparison.OrdinalIgnoreCase)) break;
            dir = Path.GetDirectoryName(dir)!;
        }
    }

    public IReadOnlyList<FileAction> ReadActions()
    {
        if (!File.Exists(ActionsPath)) return [];
        var list = new List<FileAction>();
        foreach (var line in File.ReadLines(ActionsPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<FileAction>(line, FrameJournal.JsonOptions) is { } a) list.Add(a); }
            catch (JsonException) { }
        }
        return list;
    }

    private void Append(FileAction a)
    {
        lock (_gate)
            File.AppendAllText(ActionsPath, JsonSerializer.Serialize(a, FrameJournal.JsonOptions) + "\n", new UTF8Encoding(false));
    }

    /// <summary>ほかのプロセスが開いている（排他で開けない）か。</summary>
    private static bool IsLocked(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
