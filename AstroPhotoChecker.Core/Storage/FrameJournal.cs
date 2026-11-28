using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>
/// フレームごとの記録（AstroPhotoChecker.frames.jsonl の1行）。
/// 指標は名前空間つきのキー（"stars.fwhmPx" など）で持ち、判定を追加してもスキーマを変えずに済むようにする。
/// 観測地（緯度経度）はここには書かない。
/// </summary>
public sealed record FrameRecord
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    /// <summary>記録したフォルダからの相対パス（フォルダごと移動しても使えるように）。</summary>
    public required string File { get; init; }
    public required DateTime ObservationTimeUtc { get; init; }
    public required DateTime RecordedUtc { get; init; }
    public required string FilterGroup { get; init; }
    public int? Segment { get; init; }
    public required int Level { get; init; }
    public required IReadOnlyList<string> Reasons { get; init; }
    public bool IsReference { get; init; }
    /// <summary>理由の分類（退避するときのサブフォルダ名）。</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];
    public string? Reference { get; init; }
    public required IReadOnlyDictionary<string, string?> Capture { get; init; }
    public required IReadOnlyDictionary<string, double?> Metrics { get; init; }
    /// <summary>写野に入っている天体（プレートソルブしたフレームだけ）。</summary>
    public IReadOnlyList<ObjectRecord>? Objects { get; init; }
}

/// <summary>写野に入っている天体（アノテーション）の記録。座標はセンサーの画素（0 始まり・上の行から）。</summary>
public sealed record ObjectRecord(string Name, IReadOnlyList<string> Names, string Kind, double RaDeg, double DecDeg, double X, double Y, double SizeArcmin);

/// <summary>
/// フレームの記録を撮影フォルダの JSONL に追記する。同じフレームを再判定したら新しい行を足し、
/// 読み込み時は最後の行を使う。元の画像ファイルには触れない。
/// </summary>
public sealed class FrameJournal
{
    public const string FileName = "AstroPhotoChecker.frames.jsonl";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語をそのまま書く
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly object _gate = new();

    public FrameJournal(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }
    public string JournalPath => Path.Combine(Folder, FileName);

    public string MakeRelative(string path)
    {
        var rel = Path.GetRelativePath(Folder, Path.GetFullPath(path));
        return rel.Replace('\\', '/');
    }

    public string Resolve(string relative) => Path.GetFullPath(Path.Combine(Folder, relative));

    /// <param name="extraMetrics">ほかの処理（プレートソルブなど）の指標。同じ名前は上書きする。</param>
    public FrameRecord CreateRecord(FrameAnalysis a, EvaluationResult r, int? segment = null, IReadOnlyDictionary<string, double?>? extraMetrics = null,
                                    IReadOnlyList<ObjectRecord>? objects = null)
    {
        var rec = CreateRecordCore(a, r, segment);
        if (objects != null) rec = rec with { Objects = objects };
        if (extraMetrics == null || extraMetrics.Count == 0) return rec;
        var m = new Dictionary<string, double?>(rec.Metrics);
        foreach (var (k, v) in extraMetrics) m[k] = v is { } d && (double.IsNaN(d) || double.IsInfinity(d)) ? null : v;
        return rec with { Metrics = m };
    }

    private FrameRecord CreateRecordCore(FrameAnalysis a, EvaluationResult r, int? segment)
    {
        var c = a.Capture;
        string? F(double? v) => v?.ToString("R", CultureInfo.InvariantCulture);
        return new FrameRecord
        {
            File = MakeRelative(a.FilePath),
            ObservationTimeUtc = c.ObservationTimeUtc,
            RecordedUtc = DateTime.UtcNow,
            FilterGroup = r.FilterGroup,
            Segment = segment,
            Level = (int)r.Level,
            Reasons = r.Reasons,
            IsReference = r.IsReference,
            Categories = r.Categories,
            Reference = r.ReferenceFile == null ? null : MakeRelative(r.ReferenceFile),
            Capture = new Dictionary<string, string?>
            {
                ["software"] = c.Software,
                ["imageType"] = c.ImageType,
                ["timeSource"] = c.TimeSource.ToString(),
                ["exposureSec"] = F(c.ExposureSec),
                ["gain"] = F(c.Gain),
                ["offset"] = F(c.Offset),
                ["sensorTempC"] = F(c.SensorTempC),
                ["filter"] = c.Filter,
                ["camera"] = c.Camera,
                ["telescope"] = c.Telescope,
                ["focalLengthMm"] = F(c.FocalLengthMm),
                ["pixelSizeUm"] = F(c.PixelSizeXUm),
                ["bin"] = c.BinX.ToString(CultureInfo.InvariantCulture),
                ["object"] = c.Object,
                ["mountRaDeg"] = F(c.MountRaDeg),
                ["mountDecDeg"] = F(c.MountDecDeg),
                ["altitudeDeg"] = F(c.AltitudeDeg),
                ["airmass"] = F(c.Airmass),
                ["pierSide"] = c.PierSide,
            },
            Metrics = new Dictionary<string, double?>
            {
                ["stars.count"] = a.StarCount,
                ["stars.measured"] = a.MeasuredCount,
                ["stars.saturated"] = a.SaturatedCount,
                ["stars.fwhmPx"] = Num(a.FwhmPx),
                ["stars.fwhmMinorPx"] = Num(a.FwhmMinorPx),
                ["stars.fwhmArcsec"] = a.FwhmArcsec is { } fa ? Num(fa) : null,
                ["stars.hfrPx"] = Num(a.HfrPx),
                ["stars.eccentricity"] = Num(a.Eccentricity),
                ["stars.elongation"] = Num(a.Elongation),
                ["stars.angleConsistency"] = Num(a.AngleConsistency),
                ["stars.meanAngleDeg"] = Num(a.MeanAngleDeg),
                ["stars.medianFlux"] = Num(a.MedianFlux),
                ["stars.medianSnr"] = Num(a.MedianSnr),
                ["background.level"] = Num(a.Background),
                ["background.noise"] = Num(a.Noise),
                ["background.gradient"] = Num(a.BackgroundGradient),
                ["background.gradientAngleDeg"] = Num(a.BackgroundGradientAngleDeg),
                ["optics.pixelScaleArcsec"] = c.NominalPixelScaleArcsec,
                ["ratio.fwhm"] = Num(r.RatioToReference.GetValueOrDefault(FrameEvaluator.Fwhm, double.NaN)),
                ["ratio.starCount"] = Num(r.RatioToReference.GetValueOrDefault(FrameEvaluator.StarCount, double.NaN)),
                ["ratio.flux"] = Num(r.RatioToReference.GetValueOrDefault(FrameEvaluator.Flux, double.NaN)),
                ["ratio.background"] = Num(r.RatioToReference.GetValueOrDefault(FrameEvaluator.Background, double.NaN)),
                ["ratio.elongation"] = Num(r.RatioToReference.GetValueOrDefault(FrameEvaluator.Elongation, double.NaN)),
                ["analysis.elapsedMs"] = a.ElapsedMs,
                ["score"] = double.IsNaN(r.Score) ? null : r.Score,
                ["lines.count"] = a.Lines.Count,
                ["lines.satellite"] = a.Lines.Count(l => l.Kind == LineKind.Satellite),
                ["lines.airplane"] = a.Lines.Count(l => l.Kind == LineKind.Airplane),
                ["lines.meteor"] = a.Lines.Count(l => l.Kind == LineKind.Meteor),
                ["lines.unknown"] = a.Lines.Count(l => l.Kind == LineKind.Unknown),
                ["double.detected"] = a.DoubleImage.Detected ? 1 : 0,
                ["double.separationPx"] = a.DoubleImage.StarsUsed > 0 ? Num(a.DoubleImage.SeparationPx) : null,
                ["double.angleDeg"] = a.DoubleImage.StarsUsed > 0 ? Num(a.DoubleImage.AngleDeg) : null,
                ["double.secondaryRatio"] = a.DoubleImage.StarsUsed > 0 ? Num(a.DoubleImage.SecondaryRatio) : null,
                ["double.dipDepth"] = a.DoubleImage.StarsUsed > 0 ? Num(a.DoubleImage.DipDepth) : null,
                ["pos.matched"] = r.Position is { } p0 ? (p0.Matched ? 1 : 0) : null,
                ["pos.matchedStars"] = r.Position?.MatchedStars,
                ["pos.dxPx"] = r.Position is { Matched: true } p1 ? Num(p1.DxPx) : null,
                ["pos.dyPx"] = r.Position is { Matched: true } p2 ? Num(p2.DyPx) : null,
                ["pos.rotationDeg"] = r.Position is { Matched: true } p3 ? Num(p3.RotationDeg) : null,
                ["pos.meridianFlipped"] = r.Position is { Matched: true } p4 ? (p4.MeridianFlipped ? 1 : 0) : null,
                ["pos.overlap"] = r.Position is { Matched: true } p5 ? Num(p5.Overlap) : null,
                ["pos.matchedFluxRatio"] = r.Position is { Matched: true } p6 ? Num(p6.MatchedFluxRatio) : null,
                ["drift.dxPx"] = r.Position is { Matched: true } p7 ? Num(p7.DriftDxPx) : null,
                ["drift.dyPx"] = r.Position is { Matched: true } p8 ? Num(p8.DriftDyPx) : null,
                ["drift.ratePxPerMin"] = r.Position is { Matched: true } p9 ? Num(p9.DriftRatePxPerMin) : null,
                ["drift.stepPx"] = r.Position is { Matched: true } pa ? Num(pa.StepPx) : null,
            },
        };
    }

    private static double? Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : Math.Round(v, 6);

    public void Append(FrameRecord record)
    {
        var line = JsonSerializer.Serialize(record, JsonOptions);
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.AppendAllText(JournalPath, line + "\n", new UTF8Encoding(false));
        }
    }

    /// <summary>記録を読む（同じファイルは最後の行を使う）。壊れた行は飛ばす。</summary>
    public IReadOnlyList<FrameRecord> ReadLatest()
    {
        if (!System.IO.File.Exists(JournalPath)) return [];
        var map = new Dictionary<string, FrameRecord>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var line in System.IO.File.ReadLines(JournalPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            FrameRecord? r;
            try { r = JsonSerializer.Deserialize<FrameRecord>(line, JsonOptions); }
            catch (JsonException) { continue; }
            if (r == null) continue;
            if (!map.ContainsKey(r.File)) order.Add(r.File);
            map[r.File] = r;
        }
        return order.Select(f => map[f]).OrderBy(r => r.ObservationTimeUtc).ToList();
    }

    /// <summary>表計算ソフトで閾値を調整するための CSV（UTF-8 BOM 付き）。</summary>
    public static void ExportCsv(IEnumerable<FrameRecord> records, string path)
    {
        var list = records.ToList();
        var metricKeys = list.SelectMany(r => r.Metrics.Keys).Distinct().ToList();
        var captureKeys = list.SelectMany(r => r.Capture.Keys).Distinct().ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", new[] { "file", "timeUtc", "filterGroup", "segment", "level", "isReference", "reasons" }
            .Concat(captureKeys.Select(k => "capture." + k)).Concat(metricKeys)));
        foreach (var r in list)
        {
            var cells = new List<string>
            {
                Csv(r.File), r.ObservationTimeUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture), Csv(r.FilterGroup),
                r.Segment?.ToString(CultureInfo.InvariantCulture) ?? "", r.Level.ToString(CultureInfo.InvariantCulture),
                r.IsReference ? "1" : "0", Csv(string.Join(" / ", r.Reasons)),
            };
            cells.AddRange(captureKeys.Select(k => Csv(r.Capture.GetValueOrDefault(k))));
            cells.AddRange(metricKeys.Select(k => r.Metrics.GetValueOrDefault(k)?.ToString("R", CultureInfo.InvariantCulture) ?? ""));
            sb.AppendLine(string.Join(",", cells));
        }
        System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string Csv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
