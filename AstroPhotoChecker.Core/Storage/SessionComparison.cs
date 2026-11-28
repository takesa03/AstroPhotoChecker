using System.Globalization;
using System.Net;
using System.Text;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>1 セッション（1 フォルダの記録）の要約。</summary>
public sealed record SessionSummary
{
    public required string Name { get; init; }
    public required DateTime StartUtc { get; init; }
    public required DateTime EndUtc { get; init; }
    public string? Object { get; init; }
    public string? Camera { get; init; }
    public string? Telescope { get; init; }
    public double? FocalLengthMm { get; init; }
    public double? EffectiveFocalMm { get; init; }
    public string Groups { get; init; } = "";
    public int Frames { get; init; }
    public int Cautions { get; init; }
    public int Warnings { get; init; }
    public double ExposureMin { get; init; }
    public double? FwhmArcsec { get; init; }
    public double? BestFwhmArcsec { get; init; }
    public double? FwhmPx { get; init; }
    public double? Stars { get; init; }
    public double? Elongation { get; init; }
    public double? Background { get; init; }
    public double? Score { get; init; }
    public int Satellites { get; init; }
    public int Airplanes { get; init; }
    public int Meteors { get; init; }

    /// <summary>正常（注意・警告でない）の割合。</summary>
    public double NormalRatio => Frames == 0 ? 0 : (double)(Frames - Cautions - Warnings) / Frames;
}

/// <summary>
/// セッションの比較（計画書「今後」）。フォルダごとの判定の記録（frames.jsonl）を要約して並べる。
/// 観測地・パスは出さない。時刻は JST。
/// </summary>
public static class SessionComparison
{
    public static SessionSummary Summarize(string name, IReadOnlyList<FrameRecord> records)
    {
        var inv = CultureInfo.InvariantCulture;
        var list = records.Where(r => (r.Capture.GetValueOrDefault("imageType") ?? "LIGHT").Contains("LIGHT", StringComparison.OrdinalIgnoreCase))
                          .OrderBy(r => r.ObservationTimeUtc).ToList();
        if (list.Count == 0) list = records.OrderBy(r => r.ObservationTimeUtc).ToList();
        if (list.Count == 0) throw new ArgumentException("記録がありません", nameof(records));

        List<double> M(string key) => list.Select(r => r.Metrics.GetValueOrDefault(key)).Where(v => v is { } d && !double.IsNaN(d)).Select(v => v!.Value).ToList();
        double? Med(string key) { var v = M(key); return v.Count > 0 ? SessionReport.Median(v) : null; }
        string? Most(string key) => list.Select(r => r.Capture.GetValueOrDefault(key)).Where(s => !string.IsNullOrWhiteSpace(s))
                                        .GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        double? Num(string? s) => double.TryParse(s, NumberStyles.Float, inv, out var d) ? d : null;
        int Sum(string key) => (int)M(key).Sum();
        var fw = M("stars.fwhmArcsec");

        return new SessionSummary
        {
            Name = name,
            StartUtc = list[0].ObservationTimeUtc,
            EndUtc = list[^1].ObservationTimeUtc,
            Object = Most("object"),
            Camera = Most("camera"),
            Telescope = Most("telescope"),
            FocalLengthMm = Num(Most("focalLengthMm")),
            EffectiveFocalMm = Med("optics.effectiveFocalMm"),
            Groups = string.Join("・", list.Select(r => r.FilterGroup).Distinct()),
            Frames = list.Count,
            Cautions = list.Count(r => r.Level == 1),
            Warnings = list.Count(r => r.Level == 2),
            ExposureMin = list.Sum(r => Num(r.Capture.GetValueOrDefault("exposureSec")) ?? 0) / 60,
            FwhmArcsec = fw.Count > 0 ? SessionReport.Median(fw) : null,
            BestFwhmArcsec = fw.Count > 0 ? fw.Min() : null,
            FwhmPx = Med("stars.fwhmPx"),
            Stars = Med("stars.count"),
            Elongation = Med("stars.elongation"),
            Background = Med("background.level"),
            Score = Med("score"),
            Satellites = Sum("lines.satellite"),
            Airplanes = Sum("lines.airplane"),
            Meteors = Sum("lines.meteor"),
        };
    }

    public static void WriteCsv(string path, IReadOnlyList<SessionSummary> sessions)
    {
        var inv = CultureInfo.InvariantCulture;
        string F(double? v, string f = "0.###") => v?.ToString(f, inv) ?? "";
        string Q(string? s) => s == null ? "" : s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder();
        sb.AppendLine("name,startJst,endJst,object,camera,telescope,focalLengthMm,effectiveFocalMm,groups,frames,cautions,warnings,normalRatio,exposureMin,fwhmArcsec,bestFwhmArcsec,fwhmPx,stars,elongation,background,score,satellites,airplanes,meteors");
        foreach (var s in sessions.OrderBy(s => s.StartUtc))
            sb.AppendLine(string.Join(",", Q(s.Name),
                SessionReport.ToJst(s.StartUtc).ToString("yyyy-MM-dd HH:mm", inv), SessionReport.ToJst(s.EndUtc).ToString("yyyy-MM-dd HH:mm", inv),
                Q(s.Object), Q(s.Camera), Q(s.Telescope), F(s.FocalLengthMm), F(s.EffectiveFocalMm, "0.#"), Q(s.Groups),
                s.Frames, s.Cautions, s.Warnings, F(s.NormalRatio), F(s.ExposureMin, "0.#"),
                F(s.FwhmArcsec), F(s.BestFwhmArcsec), F(s.FwhmPx), F(s.Stars, "0"), F(s.Elongation), F(s.Background, "0.#####"), F(s.Score),
                s.Satellites, s.Airplanes, s.Meteors));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>1 ファイルの HTML（表と、正常の割合・FWHM の横棒）。</summary>
    public static void WriteHtml(string path, string title, IReadOnlyList<SessionSummary> sessions)
    {
        var inv = CultureInfo.InvariantCulture;
        string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        string F(double? v, string f) => v?.ToString(f, inv) ?? "-";
        var list = sessions.OrderBy(s => s.StartUtc).ToList();
        double maxFw = list.Count > 0 ? list.Max(s => s.FwhmArcsec ?? 0) : 0;

        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ja\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append($"<title>{H(title)}</title><style>{SessionReport.Css}{ExtraCss}</style></head><body><main>");
        sb.Append($"<h1>{H(title)}</h1><p class=\"sub\">{list.Count} セッション・作成 {SessionReport.ToJst(DateTime.UtcNow):yyyy-MM-dd HH:mm} JST</p>");
        sb.Append("<div class=\"wrap\"><table><thead><tr><th>開始（JST）</th><th>セッション</th><th>対象</th><th>カメラ</th><th>焦点距離</th><th>枚数</th><th>総露出</th>")
          .Append("<th>正常の割合</th><th>FWHM（中央値）</th><th>最小</th><th>星数</th><th>伸び</th><th>背景</th><th>線</th></tr></thead><tbody>");
        foreach (var s in list)
        {
            string focal = s.EffectiveFocalMm is { } ef ? $"{ef:0} mm（実効）" : s.FocalLengthMm is { } fl ? $"{fl:0} mm" : "-";
            double fwBar = maxFw > 0 && s.FwhmArcsec is { } fw ? fw / maxFw * 100 : 0;
            string lines = string.Join(" ", new[] { (s.Satellites, "衛星"), (s.Airplanes, "飛行機"), (s.Meteors, "流星") }
                                              .Where(x => x.Item1 > 0).Select(x => $"{x.Item2} {x.Item1}"));
            sb.Append($"<tr><td>{SessionReport.ToJst(s.StartUtc):yyyy-MM-dd HH:mm}</td><td>{H(s.Name)}</td><td>{H(s.Object)}</td><td>{H(s.Camera)}</td><td>{focal}</td>")
              .Append($"<td class=\"num\">{s.Frames}</td><td class=\"num\">{s.ExposureMin:0} 分</td>")
              .Append($"<td><div class=\"bar ok\" style=\"width:{(s.NormalRatio * 100).ToString("0", inv)}%\"></div>{(s.NormalRatio * 100).ToString("0", inv)}%（注意 {s.Cautions}・警告 {s.Warnings}）</td>")
              .Append($"<td><div class=\"bar fw\" style=\"width:{fwBar.ToString("0", inv)}%\"></div>{F(s.FwhmArcsec, "0.00")}″（{F(s.FwhmPx, "0.0")} px）</td>")
              .Append($"<td class=\"num\">{F(s.BestFwhmArcsec, "0.00")}″</td><td class=\"num\">{F(s.Stars, "0")}</td><td class=\"num\">{F(s.Elongation, "0.00")}</td>")
              .Append($"<td class=\"num\">{F(s.Background * 100, "0.0")}%</td><td>{H(lines)}</td></tr>");
        }
        sb.Append("</tbody></table></div>");
        sb.Append("<p class=\"sub\">FWHM は角度（″）で比べる（焦点距離・カメラが違うと画素では比べられない）。背景の明るさはカメラ・露出で変わるので、同じ機材どうしで比べる。</p>");
        sb.Append("</main></body></html>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private const string ExtraCss = """
        .wrap{overflow-x:auto} td .bar{height:4px;border-radius:2px;margin-bottom:3px;max-width:100%}
        .bar.ok{background:#4caf50} .bar.fw{background:#5b8def} td.num{text-align:right;font-variant-numeric:tabular-nums}
        """;
}
