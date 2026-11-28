using System.Globalization;
using System.Net;
using System.Text;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.Core.Storage;

/// <summary>
/// セッションのレポート（1 ファイルの HTML、外部のスクリプト・画像なし）。
/// 枚数・総露出・判定の内訳・指標の推移のグラフ・フレームごとの一覧。フォルダのパスや観測地は載せない。
/// </summary>
public static class SessionReport
{
    private static readonly TimeZoneInfo Jst = FindJst();

    private static TimeZoneInfo FindJst()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST"); }
    }

    internal static DateTime ToJst(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Jst);

    public static void Write(string path, string title, IReadOnlyList<FrameRecord> records, IReadOnlyList<FileAction> rejected, ExportOptions? options = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var list = records.OrderBy(r => r.ObservationTimeUtc).ToList();
        var accepted = Exporters.Accepted(list, rejected, options);
        var acceptedSet = new HashSet<string>(accepted.Select(r => r.File), StringComparer.OrdinalIgnoreCase);
        var rejectedSet = new HashSet<string>(rejected.Select(a => a.File), StringComparer.OrdinalIgnoreCase);
        double Exp(FrameRecord r) => double.TryParse(r.Capture.GetValueOrDefault("exposureSec"), NumberStyles.Float, inv, out var e) ? e : 0;
        string H(string? s) => WebUtility.HtmlEncode(s ?? "");

        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ja\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append($"<title>{H(title)}</title><style>{Css}</style></head><body><main>");
        sb.Append($"<h1>{H(title)}</h1>");
        if (list.Count > 0)
            sb.Append($"<p class=\"sub\">{ToJst(list[0].ObservationTimeUtc):yyyy-MM-dd HH:mm} 〜 {ToJst(list[^1].ObservationTimeUtc):HH:mm} JST・作成 {ToJst(DateTime.UtcNow):yyyy-MM-dd HH:mm} JST</p>");

        // 概要
        int warn = list.Count(r => r.Level == 2), caution = list.Count(r => r.Level == 1);
        double expAll = list.Sum(Exp), expOk = accepted.Sum(Exp);
        sb.Append("<section class=\"tiles\">");
        Tile(sb, "撮影", $"{list.Count} 枚", $"総露出 {expAll / 60:0} 分");
        Tile(sb, "採用", $"{accepted.Count} 枚", $"総露出 {expOk / 60:0} 分");
        Tile(sb, "注意・警告", $"{caution} / {warn}", $"除外フォルダ {rejectedSet.Count} 枚");
        var fw = list.Select(r => r.Metrics.GetValueOrDefault("stars.fwhmArcsec")).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (fw.Count > 0) Tile(sb, "FWHM（中央値）", $"{Median(fw):0.00}″", $"最小 {fw.Min():0.00}″");
        var fl = list.Select(r => r.Metrics.GetValueOrDefault("optics.effectiveFocalMm")).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (fl.Count > 0) Tile(sb, "実効焦点距離", $"{Median(fl):0} mm", $"プレートソルブ {fl.Count} 枚");
        sb.Append("</section>");

        // 理由の内訳
        var cats = list.SelectMany(r => r.Categories).GroupBy(c => c).OrderByDescending(g => g.Count()).ToList();
        if (cats.Count > 0)
        {
            sb.Append("<h2>理由の内訳</h2><ul class=\"cats\">");
            foreach (var g in cats) sb.Append($"<li>{H(ReasonCategory.Display(g.Key))}<b>{g.Count()}</b></li>");
            sb.Append("</ul>");
        }

        // グラフ
        sb.Append("<h2>指標の推移</h2><div class=\"charts\">");
        Chart(sb, list, "総合スコア", r => r.Metrics.GetValueOrDefault("score"));
        Chart(sb, list, "FWHM（″、無ければ px）", r => r.Metrics.GetValueOrDefault("stars.fwhmArcsec") ?? r.Metrics.GetValueOrDefault("stars.fwhmPx"));
        Chart(sb, list, "星の数", r => r.Metrics.GetValueOrDefault("stars.count"));
        Chart(sb, list, "背景の明るさ（%）", r => r.Metrics.GetValueOrDefault("background.level") * 100);
        Chart(sb, list, "星の伸び", r => r.Metrics.GetValueOrDefault("stars.elongation"));
        Chart(sb, list, "位置のずれ（px、位置の基準から）", r =>
            r.Metrics.GetValueOrDefault("drift.dxPx") is { } x && r.Metrics.GetValueOrDefault("drift.dyPx") is { } y ? Math.Sqrt(x * x + y * y) : null);
        sb.Append("</div><p class=\"legend\"><span class=\"d n\"></span>正常 <span class=\"d c\"></span>注意 <span class=\"d w\"></span>警告</p>");

        // フレームの一覧
        sb.Append("<h2>フレーム</h2><div class=\"scroll\"><table><thead><tr><th>時刻</th><th>判定</th><th>スコア</th><th>グループ</th><th>FWHM</th><th>星</th><th>伸び</th><th>背景</th><th>理由</th><th>ファイル</th></tr></thead><tbody>");
        foreach (var r in list)
        {
            var m = r.Metrics;
            string level = r.IsReference ? "基準" : r.Level switch { 2 => "警告", 1 => "注意", _ => "正常" };
            string cls = r.Level switch { 2 => "w", 1 => "c", _ => "n" };
            string state = rejectedSet.Contains(r.File) ? "<span class=\"tag\">退避済み</span>" : acceptedSet.Contains(r.File) ? "" : "<span class=\"tag\">不採用</span>";
            string fwhm = m.GetValueOrDefault("stars.fwhmArcsec") is { } fa ? $"{fa:0.00}″" : m.GetValueOrDefault("stars.fwhmPx") is { } fp ? $"{fp:0.0}px" : "";
            sb.Append($"<tr><td>{ToJst(r.ObservationTimeUtc):HH:mm:ss}</td><td><span class=\"lv {cls}\">{level}</span>{state}</td>")
              .Append($"<td class=\"num\">{m.GetValueOrDefault("score"):0}</td><td>{H(r.FilterGroup)}</td><td class=\"num\">{fwhm}</td>")
              .Append($"<td class=\"num\">{m.GetValueOrDefault("stars.count"):0}</td><td class=\"num\">{m.GetValueOrDefault("stars.elongation"):0.00}</td>")
              .Append($"<td class=\"num\">{m.GetValueOrDefault("background.level") * 100:0.0}%</td>")
              .Append($"<td>{H(string.Join(" / ", r.Reasons.Where(x => x != "基準フレーム")))}</td><td class=\"file\">{H(Path.GetFileName(r.File))}</td></tr>");
        }
        sb.Append("</tbody></table></div>");

        // 写野の天体（プレートソルブしたフレームから）
        var objs = list.Where(r => r.Objects is { Count: > 0 }).SelectMany(r => r.Objects!).GroupBy(o => o.Name).Select(g => g.First()).ToList();
        if (objs.Count > 0)
        {
            sb.Append("<h2>写野の天体</h2><ul class=\"cats\">");
            foreach (var o in objs.Take(40)) sb.Append($"<li>{H(string.Join("・", o.Names.Take(3)))}</li>");
            sb.Append("</ul>");
        }

        sb.Append("<p class=\"foot\">AstroPhotoChecker のセッションのレポート。判定は基準フレームに対する比による。</p></main></body></html>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void Tile(StringBuilder sb, string label, string value, string sub)
        => sb.Append($"<div class=\"tile\"><div class=\"k\">{WebUtility.HtmlEncode(label)}</div><div class=\"v\">{WebUtility.HtmlEncode(value)}</div><div class=\"s\">{WebUtility.HtmlEncode(sub)}</div></div>");

    /// <summary>折れ線と、判定の色の点（SVG）。</summary>
    private static void Chart(StringBuilder sb, IReadOnlyList<FrameRecord> list, string title, Func<FrameRecord, double?> value)
    {
        var inv = CultureInfo.InvariantCulture;
        var pts = list.Select(r => (r, v: value(r))).Where(p => p.v.HasValue && !double.IsNaN(p.v.Value)).Select(p => (p.r, v: p.v!.Value)).ToList();
        if (pts.Count < 2) return;
        const double W = 560, Hh = 150, L = 44, R = 10, T = 10, B = 22;
        double t0 = pts.Min(p => p.r.ObservationTimeUtc.Ticks), t1 = pts.Max(p => p.r.ObservationTimeUtc.Ticks);
        double v0 = pts.Min(p => p.v), v1 = pts.Max(p => p.v);
        if (v1 - v0 < 1e-9) { v0 -= 1; v1 += 1; }
        double pad = (v1 - v0) * 0.08; v0 -= pad; v1 += pad;
        double X(long t) => L + (t1 > t0 ? (t - t0) / (t1 - t0) : 0.5) * (W - L - R);
        double Y(double v) => T + (1 - (v - v0) / (v1 - v0)) * (Hh - T - B);
        sb.Append($"<figure><figcaption>{WebUtility.HtmlEncode(title)}</figcaption><svg viewBox=\"0 0 {W} {Hh}\" role=\"img\">");
        for (int i = 0; i <= 3; i++)
        {
            double v = v0 + (v1 - v0) * i / 3, y = Y(v);
            sb.Append($"<line class=\"g\" x1=\"{L}\" x2=\"{W - R}\" y1=\"{y.ToString("0.#", inv)}\" y2=\"{y.ToString("0.#", inv)}\"/>")
              .Append($"<text class=\"ax\" x=\"{L - 6}\" y=\"{(y + 4).ToString("0.#", inv)}\" text-anchor=\"end\">{Fmt(v)}</text>");
        }
        sb.Append($"<text class=\"ax\" x=\"{L}\" y=\"{Hh - 6}\">{ToJst(new DateTime((long)t0, DateTimeKind.Utc)):HH:mm}</text>")
          .Append($"<text class=\"ax\" x=\"{W - R}\" y=\"{Hh - 6}\" text-anchor=\"end\">{ToJst(new DateTime((long)t1, DateTimeKind.Utc)):HH:mm}</text>");
        sb.Append("<polyline class=\"ln\" points=\"")
          .Append(string.Join(" ", pts.Select(p => $"{X(p.r.ObservationTimeUtc.Ticks).ToString("0.#", inv)},{Y(p.v).ToString("0.#", inv)}")))
          .Append("\"/>");
        foreach (var (r, v) in pts)
        {
            string cls = r.Level switch { 2 => "w", 1 => "c", _ => "n" };
            sb.Append($"<circle class=\"{cls}\" r=\"3\" cx=\"{X(r.ObservationTimeUtc.Ticks).ToString("0.#", inv)}\" cy=\"{Y(v).ToString("0.#", inv)}\"><title>{ToJst(r.ObservationTimeUtc):HH:mm:ss} {Fmt(v)}</title></circle>");
        }
        sb.Append("</svg></figure>");
    }

    private static string Fmt(double v) => Math.Abs(v) >= 100 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);

    internal static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    internal const string Css = """
        :root{--bg:#f7f7f5;--fg:#1d1d1f;--mut:#6b6b70;--card:#fff;--line:#e3e3e0;--acc:#2f7fd0;--n:#2e7d32;--c:#c77800;--w:#c62828}
        @media (prefers-color-scheme:dark){:root{--bg:#1e1e1e;--fg:#dcdcdc;--mut:#9d9d9d;--card:#252526;--line:#3f3f46;--acc:#378add}}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.6 "Segoe UI","Yu Gothic UI","Meiryo",sans-serif}
        main{max-width:1100px;margin:0 auto;padding:24px 16px}h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 10px}
        .sub,.foot,.legend{color:var(--mut)}.foot{margin-top:28px;font-size:12px}
        .tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:10px;margin-top:16px}
        .tile{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:10px 12px}.k{color:var(--mut);font-size:12px}.v{font-size:22px;font-weight:600}.s{color:var(--mut);font-size:12px}
        .cats{list-style:none;padding:0;display:flex;flex-wrap:wrap;gap:6px}.cats li{background:var(--card);border:1px solid var(--line);border-radius:999px;padding:2px 10px}.cats b{margin-left:6px}
        .charts{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:10px}
        figure{margin:0;background:var(--card);border:1px solid var(--line);border-radius:8px;padding:8px}figcaption{color:var(--mut);font-size:12px}
        svg{width:100%;height:auto}.g{stroke:var(--line)}.ax{fill:var(--mut);font-size:10px}.ln{fill:none;stroke:var(--acc);stroke-width:1.5}
        circle.n{fill:var(--n)}circle.c{fill:var(--c)}circle.w{fill:var(--w)}
        .legend .d{display:inline-block;width:9px;height:9px;border-radius:50%;margin:0 4px 0 10px}.d.n{background:var(--n)}.d.c{background:var(--c)}.d.w{background:var(--w)}
        .scroll{overflow-x:auto}table{border-collapse:collapse;width:100%;background:var(--card);font-size:13px}
        th,td{border-bottom:1px solid var(--line);padding:5px 8px;text-align:left;vertical-align:top}th{color:var(--mut);font-weight:600;white-space:nowrap}
        .num{text-align:right;white-space:nowrap}.file{color:var(--mut);font-size:12px;word-break:break-all}
        .lv{display:inline-block;min-width:36px;text-align:center;border-radius:4px;color:#fff;padding:0 6px}.lv.n{background:var(--n)}.lv.c{background:var(--c)}.lv.w{background:var(--w)}
        .tag{margin-left:6px;font-size:11px;color:var(--mut);border:1px solid var(--line);border-radius:4px;padding:0 4px}
        """;
}
