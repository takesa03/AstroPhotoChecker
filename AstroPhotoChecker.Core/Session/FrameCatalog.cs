using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Session;

/// <summary>一覧の1フレーム。</summary>
public sealed record CatalogFrame(CaptureInfo Info, int Segment, double? GapBeforeSec, bool IsLight, string? Error)
{
    public string Path => Info.FilePath;
}

/// <summary>撮影の区切り（時間の空きで分けた連続撮影のまとまり）。</summary>
public sealed record CatalogSegment(int Index, DateTime StartUtc, DateTime EndUtc, int Count);

public sealed class CatalogOptions
{
    public IReadOnlyList<string> Extensions { get; init; } = ImageLoader.DefaultExtensions;
    public bool Recursive { get; init; }
    /// <summary>退避フォルダなど、一覧に含めないフォルダ名。</summary>
    public IReadOnlyList<string> ExcludedFolders { get; init; } = ["_rejected", ".apc_cache"];
    /// <summary>前のフレームの露出終了から次の露出開始までが「露出時間 × この値」を超えたら区切る。</summary>
    public double GapFactor { get; init; } = 2.0;
    /// <summary>区切りとみなす最小の空き（秒）。短い露出で区切りすぎないように。</summary>
    public double MinGapSec { get; init; } = 120;
    public string? FileNamePattern { get; init; }
}

/// <summary>
/// フォルダ内のフレームの一覧。ヘッダーだけを読み、**撮影時刻（DATE-OBS）の順**に並べる
/// （ファイル名の連番はシーケンスのやり直しで重複するため使わない）。
/// 時間の空きで区切り（<see cref="CatalogSegment"/>）を付け、フィルターでグループに分ける。
/// </summary>
public sealed class FrameCatalog
{
    public IReadOnlyList<CatalogFrame> Frames { get; }
    public IReadOnlyList<CatalogSegment> Segments { get; }

    private FrameCatalog(IReadOnlyList<CatalogFrame> frames, IReadOnlyList<CatalogSegment> segments)
    {
        Frames = frames;
        Segments = segments;
    }

    /// <summary>ライトフレームをフィルターのグループごとに（撮影時刻順）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<CatalogFrame>> ByFilterGroup()
        => Frames.Where(f => f.IsLight && f.Error == null)
                 .GroupBy(f => f.Info.FilterGroup)
                 .ToDictionary(g => g.Key, g => (IReadOnlyList<CatalogFrame>)g.ToList());

    public static IEnumerable<string> EnumerateFiles(string folder, CatalogOptions opt)
    {
        var exts = new HashSet<string>(opt.Extensions, StringComparer.OrdinalIgnoreCase);
        var excluded = new HashSet<string>(opt.ExcludedFolders, StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(dir))
                if (exts.Contains(System.IO.Path.GetExtension(f))) yield return f;
            if (!opt.Recursive) continue;
            foreach (var d in Directory.EnumerateDirectories(dir))
                if (!excluded.Contains(System.IO.Path.GetFileName(d))) stack.Push(d);
        }
    }

    public static FrameCatalog Scan(string folder, CatalogOptions? options = null, CaptureInfoReader? reader = null)
    {
        var opt = options ?? new CatalogOptions();
        reader ??= new CaptureInfoReader(fileNamePattern: opt.FileNamePattern);
        var infos = new List<(CaptureInfo Info, string? Error)>();
        foreach (var f in EnumerateFiles(folder, opt))
        {
            try
            {
                infos.Add((reader.ReadFromFile(f), null));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                // 読めないファイルも一覧には残す（時刻はファイルの更新日時）
                infos.Add((new CaptureInfo { FilePath = f, ObservationTimeUtc = File.GetLastWriteTimeUtc(f), TimeSource = TimeSource.FileModified }, e.Message));
            }
        }
        return Build(infos, opt);
    }

    /// <summary>撮影情報の一覧から作る（テストや監視中の追加用）。</summary>
    public static FrameCatalog Build(IEnumerable<(CaptureInfo Info, string? Error)> items, CatalogOptions? options = null)
    {
        var opt = options ?? new CatalogOptions();
        var sorted = items.OrderBy(t => t.Info.ObservationTimeUtc)
                          .ThenBy(t => t.Info.FilePath, StringComparer.OrdinalIgnoreCase)
                          .ToList();

        var frames = new List<CatalogFrame>(sorted.Count);
        var segments = new List<CatalogSegment>();
        int seg = -1;
        DateTime segStart = default, segEnd = default, prevEnd = default;
        int segCount = 0;

        foreach (var (info, err) in sorted)
        {
            bool isLight = info.ImageType == null || info.ImageType.Trim().Equals("LIGHT", StringComparison.OrdinalIgnoreCase)
                           || info.ImageType.Contains("Light", StringComparison.OrdinalIgnoreCase);
            var start = info.ObservationTimeUtc;
            var end = start.AddSeconds(info.ExposureSec ?? 0);
            double? gap = seg < 0 ? null : (start - prevEnd).TotalSeconds;
            double limit = Math.Max(opt.MinGapSec, opt.GapFactor * (info.ExposureSec ?? 0));
            if (seg < 0 || gap > limit)
            {
                if (seg >= 0) segments.Add(new CatalogSegment(seg, segStart, segEnd, segCount));
                seg++;
                segStart = start;
                segCount = 0;
            }
            segCount++;
            segEnd = end > segEnd || segCount == 1 ? end : segEnd;
            prevEnd = end;
            frames.Add(new CatalogFrame(info, seg, gap, isLight, err));
        }
        if (seg >= 0) segments.Add(new CatalogSegment(seg, segStart, segEnd, segCount));
        return new FrameCatalog(frames, segments);
    }
}
