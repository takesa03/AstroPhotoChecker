using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AstroPhotoChecker.Core.Nina;

/// <summary>N.I.N.A が画像を保存したときの情報（Advanced API v2 の IMAGE-SAVE）。</summary>
public sealed record NinaImageSaved
{
    /// <summary>ファイル名（フォルダは含まない）。</summary>
    public required string FileName { get; init; }
    /// <summary>LIGHT・DARK・FLAT・BIAS・SNAPSHOT。</summary>
    public string? ImageType { get; init; }
    /// <summary>N.I.N.A の Date（時差つき。露出の終わりか保存の時刻）。</summary>
    public DateTimeOffset? Date { get; init; }
    public double? ExposureSec { get; init; }
    public string? Filter { get; init; }
    public string? TargetName { get; init; }
    public double? Stars { get; init; }
    public double? Hfr { get; init; }
    public double? HfrStDev { get; init; }
    /// <summary>ガイドの RMS の合計（px、″）。RmsText "Tot: 0.45 (0.62")" から。</summary>
    public double? RmsTotalPx { get; init; }
    public double? RmsTotalArcsec { get; init; }
    public double? TemperatureC { get; init; }

    public bool IsLight => ImageType == null || ImageType.Equals("LIGHT", StringComparison.OrdinalIgnoreCase);
}

/// <summary>N.I.N.A のイベント（受け取った時刻つき）。</summary>
public sealed record NinaEvent(string Name, DateTime ReceivedUtc, NinaImageSaved? Image = null)
{
    /// <summary>判定の説明に使うイベントか（ディザー・ガイドの停止・子午線反転・オートフォーカスなど）。</summary>
    public bool IsNotable => NinaEvents.Describe(Name) != null;
}

/// <summary>Advanced API v2 の WebSocket のメッセージの読み取り。</summary>
public static partial class NinaEvents
{
    public const string ImageSave = "IMAGE-SAVE";
    public const string GuiderDither = "GUIDER-DITHER";
    public const string GuiderStart = "GUIDER-START";
    public const string GuiderStop = "GUIDER-STOP";
    public const string BeforeFlip = "MOUNT-BEFORE-FLIP";
    public const string AfterFlip = "MOUNT-AFTER-FLIP";
    public const string AutofocusStarting = "AUTOFOCUS-STARTING";
    public const string AutofocusFinished = "AUTOFOCUS-FINISHED";
    public const string SequenceStarting = "SEQUENCE-STARTING";
    public const string SequenceFinished = "SEQUENCE-FINISHED";

    /// <summary>画面・記録に出すイベントの説明（出さないものは null）。</summary>
    public static string? Describe(string name) => name switch
    {
        GuiderDither => "ディザー",
        GuiderStart => "ガイド開始",
        GuiderStop => "ガイド停止",
        BeforeFlip => "子午線反転の開始",
        AfterFlip => "子午線反転の終了",
        AutofocusStarting => "オートフォーカス開始",
        AutofocusFinished => "オートフォーカス終了",
        "ERROR-AF" => "オートフォーカスの失敗",
        "ERROR-PLATESOLVE" => "プレートソルブの失敗",
        SequenceStarting => "シーケンス開始",
        SequenceFinished => "シーケンス終了",
        "SEQUENCE-ENTITY-FAILED" => "シーケンスの項目の失敗",
        "MOUNT-PARKED" => "架台のパーク",
        "SAFETY-CHANGED" => "安全モニターの変化",
        "CAMERA-DOWNLOAD-TIMEOUT" => "カメラのダウンロードのタイムアウト",
        _ => null,
    };

    /// <summary>1 つのメッセージを読む（読めなければ null）。</summary>
    public static NinaEvent? Parse(string json, DateTime receivedUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Response", out var resp) || resp.ValueKind != JsonValueKind.Object) return null;
            if (!resp.TryGetProperty("Event", out var ev) || ev.GetString() is not { Length: > 0 } name) return null;
            NinaImageSaved? img = null;
            if (name == ImageSave && resp.TryGetProperty("ImageStatistics", out var st) && st.ValueKind == JsonValueKind.Object)
                img = ParseImage(st);
            return new NinaEvent(name, receivedUtc, img);
        }
        catch (JsonException) { return null; }
    }

    private static NinaImageSaved? ParseImage(JsonElement st)
    {
        string? S(string k) => st.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double? N(string k)
        {
            if (!st.TryGetProperty(k, out var v)) return null;
            double d;
            if (v.ValueKind == JsonValueKind.Number) d = v.GetDouble();
            else if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) d = p;
            else return null;
            return double.IsNaN(d) || double.IsInfinity(d) ? null : d;
        }
        var file = S("Filename");
        if (string.IsNullOrWhiteSpace(file)) return null;
        DateTimeOffset? date = DateTimeOffset.TryParse(S("Date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;
        var (rmsPx, rmsArc) = ParseRms(S("RmsText"));
        return new NinaImageSaved
        {
            // 念のためフォルダが付いていても名前だけにする
            FileName = Path.GetFileName(file.Replace('/', '\\')),
            ImageType = S("ImageType"),
            Date = date,
            ExposureSec = N("ExposureTime"),
            Filter = S("Filter"),
            TargetName = S("TargetName"),
            Stars = N("Stars"),
            Hfr = N("HFR") is > 0 and var h ? h : null,
            HfrStDev = N("HFRStDev"),
            RmsTotalPx = rmsPx,
            RmsTotalArcsec = rmsArc,
            TemperatureC = N("Temperature"),
        };
    }

    /// <summary>"Tot: 0.45 (0.62")" → (0.45, 0.62)。ガイドしていないとき（0）は null。</summary>
    internal static (double? Px, double? Arcsec) ParseRms(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var m = RmsRegex().Match(text);
        if (!m.Success) return (null, null);
        double px = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        double? arc = m.Groups[2].Success ? double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        if (px == 0 && (arc ?? 0) == 0) return (null, null);
        return (px, arc);
    }

    [GeneratedRegex(@"Tot:\s*([0-9.]+)(?:\s*\(\s*([0-9.]+))?")]
    private static partial Regex RmsRegex();
}

/// <summary>
/// 受け取ったイベントの記録。フレームの露出中に何が起きたか（ディザー・ガイド停止・子午線反転など）を調べる。
/// </summary>
public sealed class NinaEventLog
{
    private readonly List<NinaEvent> _events = [];
    private readonly Dictionary<string, NinaImageSaved> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    /// <summary>覚えておく時間。</summary>
    public TimeSpan Keep { get; init; } = TimeSpan.FromHours(24);

    public void Add(NinaEvent e)
    {
        lock (_gate)
        {
            _events.Add(e);
            if (e.Image != null) _images[e.Image.FileName] = e.Image;
            var limit = e.ReceivedUtc - Keep;
            if (_events.Count > 0 && _events[0].ReceivedUtc < limit) _events.RemoveAll(x => x.ReceivedUtc < limit);
        }
    }

    /// <summary>ファイル名で保存の情報を探す。</summary>
    public NinaImageSaved? ImageOf(string fileName)
    {
        lock (_gate) return _images.GetValueOrDefault(Path.GetFileName(fileName));
    }

    /// <summary>
    /// 露出の間（開始〜終了、前後に余裕）に起きた、説明に使うイベント。
    /// 受け取った時刻はこの PC の時計なので、N.I.N.A の PC と時計がずれていると外れる（余裕で吸収）。
    /// </summary>
    public IReadOnlyList<NinaEvent> During(DateTime startUtc, double exposureSec, double marginSec = 5)
    {
        var from = startUtc.AddSeconds(-marginSec);
        var to = startUtc.AddSeconds(exposureSec + marginSec);
        lock (_gate) return _events.Where(e => e.IsNotable && e.ReceivedUtc >= from && e.ReceivedUtc <= to).ToList();
    }

    /// <summary>フレームの記録に加える数値（N.I.N.A の計測と、露出中のイベント）。</summary>
    public Dictionary<string, double?> MetricsFor(string fileName, DateTime startUtc, double exposureSec)
    {
        var m = new Dictionary<string, double?>();
        if (ImageOf(fileName) is { } img)
        {
            m["nina.stars"] = img.Stars;
            m["nina.hfrPx"] = img.Hfr;
            m["nina.rmsTotalPx"] = img.RmsTotalPx;
            m["nina.rmsTotalArcsec"] = img.RmsTotalArcsec;
        }
        var during = During(startUtc, exposureSec);
        if (during.Count > 0)
        {
            m["nina.dither"] = during.Count(e => e.Name == NinaEvents.GuiderDither);
            m["nina.guiderStop"] = during.Count(e => e.Name == NinaEvents.GuiderStop);
            m["nina.flip"] = during.Count(e => e.Name is NinaEvents.BeforeFlip or NinaEvents.AfterFlip);
            m["nina.autofocus"] = during.Count(e => e.Name is NinaEvents.AutofocusStarting or NinaEvents.AutofocusFinished);
        }
        return m;
    }
}
