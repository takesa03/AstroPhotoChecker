using System.Diagnostics;
using System.Globalization;
using AstroPhotoChecker.Astrometry;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Session;
using AstroPhotoChecker.Core.Storage;
using AstroPhotoChecker.Core.Synthetic;

// AstroPhotoChecker の検証用 CLI（apc）。元画像には書き込まない。
// 観測地（緯度経度）は --show-site を付けない限り表示しない。
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintUsage();
    return 0;
}

var cmd = args[0];
var rest = args.Skip(1).ToList();
bool Flag(string name) => rest.Remove(name);
string? Opt(string name)
{
    int i = rest.IndexOf(name);
    if (i < 0 || i + 1 >= rest.Count) return null;
    var v = rest[i + 1];
    rest.RemoveRange(i, 2);
    return v;
}

try
{
    return cmd switch
    {
        "info" => Info(),
        "scan" => Scan(),
        "preview" => Preview(),
        "synth" => Synth(),
        "complete" => Complete(),
        "check" => Check(),
        "reject" => Reject(),
        "restore" => Restore(),
        "solve" => Solve(),
        "annotate" => Annotate(),
        "export" => Export(),
        "compare" => Compare(),
        "nina-probe" => NinaProbeCmd(),
        _ => Unknown(),
    };
}
catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"エラー: {e.Message}");
    return 2;
}

int Unknown()
{
    Console.Error.WriteLine($"不明なコマンド: {cmd}");
    PrintUsage();
    return 1;
}

void PrintUsage()
{
    Console.WriteLine("""
        usage: apc <command> [options]

          info <file>...                 ヘッダー・撮影情報・画素の統計を表示
               [--show-site]             観測地（緯度経度）も表示する（既定は伏せる）
               [--all-cards]             ヘッダーの全項目を表示
          scan <folder> [-r]             フォルダのフレームを撮影時刻順に一覧（区切り・フィルターのグループ）
               [--gap-factor 2] [--min-gap 120] [--pattern <regex>]
          preview <file> -o <out.png>    ストレッチしたプレビューを書き出す（元画像は変更しない）
               [--mode auto|linear|asinh] [--linked] [--awb] [--width 1600] [--target 0.25]
          synth -o <folder> [--size 1600x1072] [--bayer RGGB]
                                         合成星野画像のセット（正常・流れ・二重像・ずれ・衛星・雲）を作る
          complete <file>...             ファイルが最後まで書き込まれているかを確認
          check <folder> [-r]            撮影時刻順に星を計測して判定し、記録（frames.jsonl・CSV）を書く
               [--no-write]              記録を書かない
               [--out <dir>]             記録の出力先（既定は撮影フォルダ）
               [--reference <file>]      基準フレームを指定する（既定は各グループの最初のフレーム）
               [--best-of <N>]           各グループの最初の N 枚から最良のフレームを基準にする（撮影後の一括判定用）
               [--stars]                 星ごとの計測値も表示する（1枚目のみ）
          reject <folder>                check の記録（frames.jsonl）から除外の候補を選び、_rejected へ移す
               [--dry-run]               移す予定を表示するだけ
               [--by-category]           理由別のサブフォルダに分ける（_rejected/guiding など）
               [--k 3] [--no-relative]   相対的にスコアが低いものの目安（中央値 − k×MAD）／使わない
               [--min-score <N>]         スコアが N 未満も除外
          restore <folder> [--all | <相対パス>...]  除外フォルダから元の場所に戻す（引数なしは一覧）
          solve <file|folder>... [--astap <path>] [--radius 10]
                                         ASTAP でプレートソルブし、写野の中心・画素スケール・回転・実効焦点距離を表示
               [--objects]               写野に入っている天体も表示（ASTAP の deep_sky.csv を使う）
          export <folder> --format dss|list|weights|report -o <out>
                                         check の記録から採用フレーム（警告・退避済みを除く）を書き出す
          compare <folder>... [--analyze] [-o out.html|out.csv] [--title 題名]   セッションの比較（記録が無ければ --analyze でその場で判定。何も書かない）
          nina-probe [<N.I.N.A の PC>] [--port 1888] [--seconds 300] [-o 結果.txt]   N.I.N.A の Advanced API への接続を確かめ、イベントを表示（読むだけ）
               [--no-caution]            注意のフレームも除く
               [--min-score <N>]         スコアが N 未満も除く
               [--group <名前>]          フィルターのグループで絞る
          annotate <file> -o <out.jpg> [--width 2000]
                                         プレートソルブして、天体の名前を描き込んだ画像を書き出す（元画像は変更しない）
        """);
}

int Info()
{
    bool showSite = Flag("--show-site");
    bool allCards = Flag("--all-cards");
    var reader = new CaptureInfoReader();
    foreach (var path in rest)
    {
        var sw = Stopwatch.StartNew();
        var img = ImageLoader.Load(path);
        var loadMs = sw.ElapsedMilliseconds;
        var info = reader.Read(img);
        Console.WriteLine($"== {Path.GetFileName(path)}  ({img.Format}, 読み込み {loadMs} ms)");
        Console.WriteLine($"  画像          {img.Image.Width}×{img.Image.Height} ch={img.Image.Channels} white={img.Image.WhiteLevel} bayer={img.Image.Bayer}");
        Console.WriteLine($"  撮影ソフト    {info.Software ?? "-"}（対応表: {info.SoftwareProfile ?? "既定"}）");
        Console.WriteLine($"  種類          {info.ImageType ?? "-"}");
        Console.WriteLine($"  撮影時刻(UTC) {info.ObservationTimeUtc:yyyy-MM-dd HH:mm:ss.fff}（{info.TimeSource}）  中間 {info.MidTimeUtc:HH:mm:ss}");
        Console.WriteLine($"  現地時刻      {info.LocalTime:yyyy-MM-dd HH:mm:ss}  ファイル名 {info.FileNameTime:yyyy-MM-dd HH:mm:ss}  差 {Fmt(info.FileNameTimeDiffSec, "F1")} s");
        Console.WriteLine($"  露出          {Fmt(info.ExposureSec)} s  Gain {Fmt(info.Gain)}  Offset {Fmt(info.Offset)}  温度 {Fmt(info.SensorTempC)}℃（設定 {Fmt(info.SetTempC)}）  {info.ReadoutMode}");
        Console.WriteLine($"  カメラ        {info.Camera ?? "-"}  画素 {Fmt(info.PixelSizeXUm)} µm  bin {info.BinX}×{info.BinY}  フィルター {info.Filter ?? "-"} → グループ {info.FilterGroup}");
        Console.WriteLine($"  光学系        {info.Telescope ?? "-"}  {Fmt(info.FocalLengthMm)} mm  F{Fmt(info.FocalRatio)}  画素スケール {Fmt(info.NominalPixelScaleArcsec, "F3")}\"/px");
        if (info.NominalPixelScaleArcsec is { } scale && info.EffectivePixelSizeUm is { } pix && info.FocalLengthMm is { } fl)
            Console.WriteLine($"  画角          {Optics.FieldOfViewDeg(img.Image.Width, pix, fl):F3}° × {Optics.FieldOfViewDeg(img.Image.Height, pix, fl):F3}°");
        Console.WriteLine($"  対象          {info.Object ?? "-"}  RA {Fmt(info.ObjectRaDeg, "F4")}°  Dec {Fmt(info.ObjectDecDeg, "F4")}°  回転 {Fmt(info.ObjectRotationDeg)}°");
        Console.WriteLine($"  架台          RA {Fmt(info.MountRaDeg, "F4")}°  Dec {Fmt(info.MountDecDeg, "F4")}°  高度 {Fmt(info.AltitudeDeg, "F1")}°  方位 {Fmt(info.AzimuthDeg, "F1")}°  エアマス {Fmt(info.Airmass, "F3")}  {info.PierSide}");
        Console.WriteLine($"  フォーカス    位置 {Fmt(info.FocusPosition)}  温度 {Fmt(info.FocusTempC)}℃");
        Console.WriteLine($"  観測地        {(info.HeaderSite == null ? "-" : showSite ? $"{info.HeaderSite.LatitudeDeg:F5}, {info.HeaderSite.LongitudeDeg:F5}, {info.HeaderSite.ElevationM}m" : "(ヘッダーにあり・伏せています。--show-site で表示)")}");

        var disp = Debayer.ForDisplay(img.Image);
        var stats = Stretch.ChannelStats(disp);
        var names = disp.Channels == 3 ? new[] { "R", "G", "B" } : new[] { "L" };
        for (int c = 0; c < stats.Length; c++)
            Console.WriteLine($"  統計 {names[c]}        中央値 {stats[c].Median * disp.WhiteLevel,8:F1}  MAD {stats[c].Mad * disp.WhiteLevel,7:F1}");

        if (allCards)
        {
            foreach (var c in img.Header.Cards)
            {
                bool sensitive = c.Key is "SITELAT" or "SITELONG" or "SITEELEV" or "OBSLAT" or "OBSLONG" or "LAT-OBS" or "LONG-OBS" or "ALT-OBS";
                Console.WriteLine($"    {c.Key,-8} = {(sensitive && !showSite ? "(伏せています)" : c.Value)}");
            }
        }
    }
    return 0;
}

int Scan()
{
    bool recursive = Flag("-r");
    var opt = new CatalogOptions
    {
        Recursive = recursive,
        GapFactor = double.Parse(Opt("--gap-factor") ?? "2"),
        MinGapSec = double.Parse(Opt("--min-gap") ?? "120"),
        FileNamePattern = Opt("--pattern"),
    };
    if (rest.Count != 1) { Console.Error.WriteLine("フォルダを1つ指定してください"); return 1; }
    var sw = Stopwatch.StartNew();
    var cat = FrameCatalog.Scan(rest[0], opt);
    Console.WriteLine($"{cat.Frames.Count} ファイル（{sw.ElapsedMilliseconds} ms）、区切り {cat.Segments.Count}");
    int prevSeg = -1;
    foreach (var f in cat.Frames)
    {
        if (f.Segment != prevSeg)
        {
            var s = cat.Segments[f.Segment];
            Console.WriteLine($"-- 区切り {s.Index}: {s.StartUtc:yyyy-MM-dd HH:mm:ss} 〜 {s.EndUtc:HH:mm:ss} UTC  {s.Count} 枚");
            prevSeg = f.Segment;
        }
        var i = f.Info;
        string warn = i.FileNameTimeDiffSec is { } d && Math.Abs(d) > 5 ? $" ※ファイル名と時刻が {d:F0} s ずれ" : "";
        Console.WriteLine($"  {i.ObservationTimeUtc:HH:mm:ss} {i.TimeSource,-13} 空き {Fmt(f.GapBeforeSec, "F0"),5}s  {i.FilterGroup,-8} {Fmt(i.ExposureSec),6}s  {(f.IsLight ? "" : $"[{i.ImageType}] ")}{Path.GetFileName(f.Path)}{(f.Error != null ? $"  読めない: {f.Error}" : "")}{warn}");
    }
    foreach (var (g, frames) in cat.ByFilterGroup())
        Console.WriteLine($"グループ {g}: {frames.Count} 枚、総露出 {frames.Sum(x => x.Info.ExposureSec ?? 0) / 60:F1} 分");
    return 0;
}

int Preview()
{
    var outPath = Opt("-o") ?? throw new ArgumentException("-o <出力ファイル> が必要です");
    var mode = (Opt("--mode") ?? "auto") switch
    {
        "linear" => StretchMode.Linear,
        "asinh" => StretchMode.Asinh,
        _ => StretchMode.Auto,
    };
    int width = int.Parse(Opt("--width") ?? "1600");
    double target = double.Parse(Opt("--target") ?? "0.25");
    bool linked = Flag("--linked");
    bool awb = Flag("--awb");
    if (rest.Count != 1) { Console.Error.WriteLine("ファイルを1つ指定してください"); return 1; }
    var src = Path.GetFullPath(rest[0]);
    var dst = Path.GetFullPath(outPath);
    if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("出力先が元画像と同じです");

    var sw = Stopwatch.StartNew();
    var img = ImageLoader.Load(src);
    var settings = new StretchSettings { Mode = mode, Linked = linked, AutoWhiteBalance = awb, TargetBackground = target };
    var ext = Path.GetExtension(dst).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
    var res = PreviewRenderer.Render(img.Image, settings, width, format: ext);
    File.WriteAllBytes(dst, res.Encoded);
    Console.WriteLine($"{Path.GetFileName(dst)}: {res.Width}×{res.Height}（{sw.ElapsedMilliseconds} ms）");
    for (int c = 0; c < res.Params.Length; c++)
        Console.WriteLine($"  ch{c}: 黒点 {res.Params[c].Shadows:F5}  中間 {res.Params[c].Midtone:F5}  白点 {res.Params[c].Highlights:F3}");
    return 0;
}

int Synth()
{
    var outDir = Opt("-o") ?? throw new ArgumentException("-o <出力フォルダ> が必要です");
    var size = (Opt("--size") ?? "1600x1072").Split('x');
    var bayer = BayerInfo.Parse(Opt("--bayer"));
    Directory.CreateDirectory(outDir);
    var baseOpt = new SyntheticOptions { Width = int.Parse(size[0]), Height = int.Parse(size[1]), Bayer = bayer };
    var t0 = new DateTime(2026, 7, 10, 13, 0, 0, DateTimeKind.Utc);
    var cases = new (string Name, SyntheticOptions Opt)[]
    {
        ("normal_a", baseOpt with { NoiseSeed = 1 }),
        ("normal_b_dither", baseOpt with { NoiseSeed = 2, ShiftX = 7.3, ShiftY = -4.1 }),
        ("trail", baseOpt with { NoiseSeed = 3, TrailLengthPx = 8, TrailAngleDeg = 90 }),
        ("double", baseOpt with { NoiseSeed = 4, DoubleOffsetX = 0, DoubleOffsetY = 8, DoubleFraction = 0.4 }),
        ("drift_rotate", baseOpt with { NoiseSeed = 5, ShiftX = 60, ShiftY = 25, RotationDeg = 0.5 }),
        ("satellite", baseOpt with { NoiseSeed = 6, Line = (0, 100, baseOpt.Width, baseOpt.Height - 200, 1500, 2.5) }),
        ("cloud", baseOpt with { NoiseSeed = 7, Transmission = 0.4, Background = 3000, BackgroundGradient = 800 }),
        ("defocus", baseOpt with { NoiseSeed = 8, FwhmPx = 6.0 }),
    };
    for (int i = 0; i < cases.Length; i++)
    {
        var (name, o) = cases[i];
        var (img, stars) = SyntheticStarField.Generate(o);
        var time = t0.AddSeconds(i * 181);
        var path = Path.Combine(outDir, $"{time.ToLocalTime():yyyy-MM-dd_HH-mm-ss}_SYNTH_{i:0000}_{name}.fits");
        if (File.Exists(path)) { Console.WriteLine($"既にあるので飛ばします: {Path.GetFileName(path)}"); continue; }
        FitsWriter.Write16(path, img,
        [
            ("IMAGETYP", "LIGHT", null),
            ("EXPTIME", 180.0, "[s]"),
            ("DATE-OBS", time.ToString("yyyy-MM-ddTHH:mm:ss.fff"), "UTC"),
            ("INSTRUME", "SYNTHETIC", null),
            ("XPIXSZ", 3.76, "[um]"),
            ("YPIXSZ", 3.76, "[um]"),
            ("FOCALLEN", 1218.0, "[mm]"),
            ("SWCREATE", "AstroPhotoChecker synth", null),
        ]);
        Console.WriteLine($"{Path.GetFileName(path)}: 星 {stars.Count} 個");
    }
    return 0;
}

int Complete()
{
    foreach (var p in rest)
        Console.WriteLine($"{(ImageLoader.IsComplete(p) ? "完了  " : "未完了")}  {Path.GetFileName(p)}");
    return 0;
}

int Check()
{
    bool recursive = Flag("-r");
    bool noWrite = Flag("--no-write");
    bool showStars = Flag("--stars");
    var refPath = Opt("--reference");
    int bestOf = int.Parse(Opt("--best-of") ?? "0");
    var outDir = Opt("--out");
    if (rest.Count != 1) { Console.Error.WriteLine("フォルダを1つ指定してください"); return 1; }
    var folder = rest[0];
    var cat = FrameCatalog.Scan(folder, new CatalogOptions { Recursive = recursive });
    var analyzer = new FrameAnalyzer();
    var evaluator = new FrameEvaluator();
    var journal = new FrameJournal(outDir ?? folder);

    if (refPath != null)
    {
        var ra = analyzer.Analyze(refPath);
        evaluator.SetReference(ra);
        Console.WriteLine($"基準: {Path.GetFileName(refPath)}（{ra.Capture.FilterGroup}）");
    }

    var cache = new Dictionary<string, FrameAnalysis>(StringComparer.OrdinalIgnoreCase);
    FrameAnalysis AnalyzeCached(string p) => cache.TryGetValue(p, out var x) ? x : cache[p] = analyzer.Analyze(p);
    if (bestOf > 0 && refPath == null)
    {
        foreach (var (group, frames) in cat.ByFilterGroup())
        {
            var best = FrameEvaluator.ChooseBestReference(frames.Take(bestOf).Select(f => AnalyzeCached(f.Path)));
            if (best == null) continue;
            evaluator.SetReference(best);
            Console.WriteLine($"基準（{group}、最初の {bestOf} 枚から選択）: {Path.GetFileName(best.FilePath)}");
        }
    }

    Console.WriteLine($"{cat.Frames.Count} ファイル、区切り {cat.Segments.Count}");
    Console.WriteLine("時刻(UTC)  判定  区 グループ  星数  計測 FWHM(px)  (\")   HFR  離心率 伸び そろい 向き   背景    星の明るさ 時間 ファイル / 理由");
    var records = new List<FrameRecord>();
    int abnormal = 0;
    bool first = true;
    foreach (var f in cat.Frames)
    {
        if (!f.IsLight || f.Error != null) continue;
        var a = AnalyzeCached(f.Path);
        var refNow = evaluator.ReferenceOf(a.Capture.FilterGroup);
        var r = refNow != null && string.Equals(refNow.FilePath, a.FilePath, StringComparison.OrdinalIgnoreCase)
            ? new EvaluationResult { Level = CheckLevel.Normal, Reasons = ["基準フレーム"], FilterGroup = a.Capture.FilterGroup, IsReference = true, ReferenceFile = a.FilePath,
                                     RatioToReference = new Dictionary<string, double>(), RatioToRecent = new Dictionary<string, double>() }
            : evaluator.Evaluate(a);
        if (r.Level != CheckLevel.Normal) abnormal++;
        var rec = journal.CreateRecord(a, r, f.Segment);
        records.Add(rec);
        if (!noWrite) journal.Append(rec);
        string lv = r.IsReference ? (r.Level == CheckLevel.Normal ? "基準" : "基準!") : r.Level switch { CheckLevel.Warning => "警告", CheckLevel.Caution => "注意", _ => "正常" };
        Console.WriteLine($"{a.Capture.ObservationTimeUtc:HH:mm:ss}  {lv}  {f.Segment,2} {r.FilterGroup,-8} {a.StarCount,5} {a.MeasuredCount,4} {a.FwhmPx,6:F2} ({Fmt(a.FwhmArcsec, "F2"),5}) {a.HfrPx,5:F2}  {a.Eccentricity,4:F2}  {a.Elongation,4:F2} {a.AngleConsistency,4:F2} {a.MeanAngleDeg,5:F0}° {a.Background,7:F4} {a.MedianFlux,8:F4} {a.ElapsedMs,5}ms {Path.GetFileName(a.FilePath)}");
        var shown = r.Reasons.Where(x => x != "基準フレーム").ToList();
        if (shown.Count > 0) Console.WriteLine($"           └ {string.Join(" / ", shown)}");
        if (r.Position is { Matched: true } pos)
            Console.WriteLine($"           位置: ずれ ({pos.DxPx:+0.0;-0.0}, {pos.DyPx:+0.0;-0.0}) px  回転 {pos.RotationDeg:+0.00;-0.00}°{(pos.MeridianFlipped ? "（反転後）" : "")}  重なり {pos.Overlap:P0}  対応 {pos.MatchedStars}  透明度 {pos.MatchedFluxRatio:F2}  ドリフト {Fmt(double.IsNaN(pos.DriftRatePxPerMin) ? null : pos.DriftRatePxPerMin, "F2")} px/分  移動 {Fmt(double.IsNaN(pos.StepPx) ? null : pos.StepPx, "F1")} px");
        else if (r.Position is { Matched: false })
            Console.WriteLine("           位置: 星の対応づけに失敗");
        foreach (var l in a.Lines)
            Console.WriteLine($"           線: {l.KindText}  長さ {l.LengthPx:F0} px  幅 {l.WidthPx:F0} px  向き {l.AngleDeg:F0}°  明るさ {l.Snr:F1}σ  ばらつき {l.Variation:F2}  点滅 {l.BlinkStrength:F2}  ({l.X0:F0},{l.Y0:F0})-({l.X1:F0},{l.Y1:F0}){(l.CrossesFrame ? "  画面を横切る" : "")}{(l.HasParallel ? "  平行な線あり" : "")}");
        var d = a.DoubleImage;
        if (d.StarsUsed > 0)
            Console.WriteLine($"           二重像: {(d.Detected ? "あり" : "なし")}  間隔 {d.SeparationPx:F1} px  向き {d.AngleDeg:F0}°  明るさの比 {d.SecondaryRatio:F2}  谷 {d.DipDepth:F2}");
        if (showStars && first)
        {
            foreach (var s in a.Stars.Take(30))
                Console.WriteLine($"    star x={s.X,7:F1} y={s.Y,7:F1} flux={s.Flux,9:F0} fwhm={s.FwhmMajor:F2}/{s.FwhmMinor:F2} beta={s.Beta:F2} angle={s.AngleDeg,4:F0} hfr={s.Hfr:F2} snr={s.Snr:F0} fit={s.Fitted}");
        }
        first = false;
    }
    Console.WriteLine($"判定 {records.Count} 枚中、注意・警告 {abnormal} 枚");
    if (!noWrite)
    {
        var csv = Path.Combine(journal.Folder, "AstroPhotoChecker.frames.csv");
        FrameJournal.ExportCsv(journal.ReadLatest(), csv);
        Console.WriteLine($"記録: {FrameJournal.FileName}、{Path.GetFileName(csv)}");
    }
    return 0;
}

int Reject()
{
    bool dry = Flag("--dry-run");
    bool byCat = Flag("--by-category");
    bool noRel = Flag("--no-relative");
    double k = double.Parse(Opt("--k") ?? "3");
    double minScore = double.Parse(Opt("--min-score") ?? "0");
    if (rest.Count != 1) { Console.Error.WriteLine("フォルダを1つ指定してください"); return 1; }
    var journal = new FrameJournal(rest[0]);
    var records = journal.ReadLatest();
    if (records.Count == 0) { Console.Error.WriteLine($"記録がありません。先に apc check {rest[0]} を実行してください"); return 1; }
    var mover = new FrameMover(rest[0]);
    // 既に除外フォルダにあるものは対象外
    var already = mover.CurrentlyRejected().Select(a => a.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var plan = RejectionPlanner.Plan(records.Where(r => !already.Contains(r.File)),
        new RejectionOptions { RejectRelativeLowScore = !noRel, LowScoreK = k, MinScore = minScore });
    Console.WriteLine($"記録 {records.Count} 枚中、除外の候補 {plan.Count} 枚{(dry ? "（ドライラン：移しません）" : "")}");
    int moved = 0;
    foreach (var c in plan)
    {
        var res = mover.Reject(c.File, c.Category, byCat, c.Why, dry);
        if (res.Done) moved++;
        Console.WriteLine($"  [{ReasonCategory.Display(c.Category)}] スコア {c.Score,5:F1}  {c.File}");
        Console.WriteLine($"      {c.Why}");
        Console.WriteLine($"      → {res.Message}{(res.Sidecars.Count > 0 ? $"（付随: {string.Join(", ", res.Sidecars)}）" : "")}");
    }
    if (!dry) Console.WriteLine($"{moved} 枚を移しました。元に戻すには: apc restore {rest[0]} --all");
    return 0;
}

int Restore()
{
    bool all = Flag("--all");
    if (rest.Count < 1) { Console.Error.WriteLine("フォルダを指定してください"); return 1; }
    var mover = new FrameMover(rest[0]);
    var files = rest.Skip(1).ToList();
    var current = mover.CurrentlyRejected();
    if (!all && files.Count == 0)
    {
        Console.WriteLine($"除外フォルダにあるファイル {current.Count} 枚:");
        foreach (var a in current) Console.WriteLine($"  {a.TimeUtc.ToLocalTime():MM-dd HH:mm}  [{ReasonCategory.Display(a.Category ?? "")}] {a.File}  ←  {a.To}");
        return 0;
    }
    foreach (var f in all ? current.Select(a => a.File).ToList() : files)
    {
        var res = mover.Restore(f);
        Console.WriteLine($"  {f}: {res.Message}");
    }
    return 0;
}

int Solve()
{
    bool objects = Flag("--objects");
    var solver = new AstapSolver
    {
        ExePath = Opt("--astap") ?? AstapSolver.DefaultPath,
        SearchRadiusDeg = double.Parse(Opt("--radius") ?? "10"),
    };
    var catalog = objects ? DeepSkyCatalog.Load(Path.Combine(Path.GetDirectoryName(solver.ExePath)!, "deep_sky.csv")) : null;
    if (objects && catalog == null) Console.Error.WriteLine("deep_sky.csv が見つからないので天体は表示しません");
    if (!solver.IsAvailable) { Console.Error.WriteLine($"ASTAP が見つかりません: {solver.ExePath}（--astap で指定）"); return 1; }
    var reader = new CaptureInfoReader();
    var files = rest.SelectMany(p => Directory.Exists(p)
        ? FrameCatalog.Scan(p).Frames.Where(f => f.IsLight && f.Error == null).Select(f => f.Path)
        : [p]).ToList();
    foreach (var f in files)
    {
        // RAW は画像の大きさが分からないと画素サイズが求まらないので、画像も読む
        var c = RawLoader.IsRaw(f) ? reader.Read(ImageLoader.Load(f)) : reader.ReadFromFile(f);
        var r = solver.SolveAsync(f, c).GetAwaiter().GetResult();
        Console.WriteLine($"== {Path.GetFileName(f)}（{r.ElapsedMs} ms）");
        if (!r.Success) { Console.WriteLine($"  失敗: {r.Message}"); continue; }
        if (r.Message.StartsWith("画角を自動")) Console.WriteLine($"  注意      {r.Message}");
        Console.WriteLine($"  中心      RA {Sky.FormatRa(r.CenterRaDeg!.Value)}  Dec {Sky.FormatDec(r.CenterDecDeg!.Value)}");
        Console.WriteLine($"  画素      {r.PixelScaleArcsec:F4}\"/px（公称 {Fmt(c.NominalPixelScaleArcsec, "F4")}\"/px）");
        Console.WriteLine($"  回転      {r.RotationDeg:F2}°{(r.Flipped == true ? "（鏡像）" : "")}");
        Console.WriteLine($"  画角      {r.FieldWidthDeg:F3}° × {r.FieldHeightDeg:F3}°");
        if (r.EffectiveFocalLengthMm(c) is { } fl)
            Console.WriteLine($"  焦点距離  実効 {fl:F1} mm（公称 {Fmt(c.FocalLengthMm, "F0")} mm、{(c.FocalLengthMm is > 0 ? $"{(fl / c.FocalLengthMm.Value - 1) * 100:+0.0;-0.0}%" : "-")}）  F{(c.FocalRatio is > 0 && c.FocalLengthMm is > 0 ? (fl / (c.FocalLengthMm!.Value / c.FocalRatio!.Value)).ToString("F2") : "-")}");
        if (catalog != null)
        {
            var list = Annotator.Find(r.Wcs!, catalog);
            Console.WriteLine($"  天体      {list.Count} 個");
            foreach (var an in list)
                Console.WriteLine($"    {an.Object.Kind,-9} {an.Object.DisplayName}  ({an.X:F0}, {an.Y:F0}) px  {(an.Object.MajorArcmin > 0 ? $"{an.Object.MajorArcmin:0.#}′" : "")}");
        }
        if (c.MountRaDeg is { } mra && c.MountDecDeg is { } mdec)
        {
            double dra = (r.CenterRaDeg!.Value - mra) * Math.Cos(mdec * Math.PI / 180) * 3600, ddec = (r.CenterDecDeg!.Value - mdec) * 3600;
            Console.WriteLine($"  架台との差 RA {dra:+0;-0}\"  Dec {ddec:+0;-0}\"");
        }
    }
    return 0;
}

int Annotate()
{
    var outPath = Opt("-o") ?? throw new ArgumentException("-o <出力ファイル> が必要です");
    int width = int.Parse(Opt("--width") ?? "2000");
    if (rest.Count != 1) { Console.Error.WriteLine("ファイルを1つ指定してください"); return 1; }
    var src = Path.GetFullPath(rest[0]);
    if (string.Equals(src, Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("出力先が元画像と同じです");
    var solver = new AstapSolver();
    var catalog = DeepSkyCatalog.Load(Path.Combine(Path.GetDirectoryName(solver.ExePath)!, "deep_sky.csv"));
    if (!solver.IsAvailable || catalog == null) { Console.Error.WriteLine("ASTAP と deep_sky.csv が必要です"); return 1; }

    var c = new CaptureInfoReader().ReadFromFile(src);
    var r = solver.SolveAsync(src, c).GetAwaiter().GetResult();
    if (!r.Success) { Console.Error.WriteLine($"プレートソルブに失敗: {r.Message}"); return 1; }
    var img = ImageLoader.Load(src);
    var disp = Debayer.ForDisplay(img.Image);
    double scale = (double)disp.Width / img.Image.Width;   // スーパーピクセルなら 0.5
    var objects = Annotator.Find(r.Wcs!, catalog, scale);

    var settings = new StretchSettings();
    var bytes = Stretch.ToDisplay8(disp, Stretch.Resolve(disp, settings), settings);
    using var mat = new OpenCvSharp.Mat(disp.Height, disp.Width, disp.Channels == 3 ? OpenCvSharp.MatType.CV_8UC3 : OpenCvSharp.MatType.CV_8UC1);
    System.Runtime.InteropServices.Marshal.Copy(bytes, 0, mat.Data, bytes.Length);
    using var color = new OpenCvSharp.Mat();
    if (disp.Channels == 1) OpenCvSharp.Cv2.CvtColor(mat, color, OpenCvSharp.ColorConversionCodes.GRAY2BGR); else mat.CopyTo(color);
    double f = width > 0 && color.Width > width ? (double)width / color.Width : 1;
    using var small = new OpenCvSharp.Mat();
    OpenCvSharp.Cv2.Resize(color, small, new OpenCvSharp.Size((int)(color.Width * f), (int)(color.Height * f)), 0, 0, OpenCvSharp.InterpolationFlags.Area);
    var ink = new OpenCvSharp.Scalar(120, 220, 255);
    foreach (var a in objects)
    {
        var center = new OpenCvSharp.Point((int)(a.X * f), (int)(a.Y * f));
        if (a.MajorPx * f >= 6)
            OpenCvSharp.Cv2.Ellipse(small, center, new OpenCvSharp.Size(a.MajorPx * f / 2, a.MinorPx * f / 2), a.AngleDeg, 0, 360, ink, 1, OpenCvSharp.LineTypes.AntiAlias);
        else
            OpenCvSharp.Cv2.Circle(small, center, 6, ink, 1, OpenCvSharp.LineTypes.AntiAlias);
        // OpenCV の文字は英数字だけなので、名前の英数字の部分を描く（M31・NGC224 など）
        var label = new string(a.Name.Where(ch => ch < 128).ToArray()).Trim();
        if (label.Length > 0)
            OpenCvSharp.Cv2.PutText(small, label, new OpenCvSharp.Point(center.X + 8, center.Y - 8), OpenCvSharp.HersheyFonts.HersheySimplex, 0.5, ink, 1, OpenCvSharp.LineTypes.AntiAlias);
    }
    OpenCvSharp.Cv2.ImWrite(outPath, small);
    Console.WriteLine($"{Path.GetFileName(outPath)}: 天体 {objects.Count} 個（{string.Join("、", objects.Take(8).Select(o => o.Name))}{(objects.Count > 8 ? " …" : "")}）");
    return 0;
}

int NinaProbeCmd()
{
    int port = int.Parse(Opt("--port") ?? "1888");
    int seconds = int.Parse(Opt("--seconds") ?? "300");
    var outPath = Opt("-o");
    var host = rest.Count > 0 ? rest[0] : "localhost";
    return AstroPhotoChecker.Cli.NinaProbe.RunAsync(host, port, seconds, outPath).GetAwaiter().GetResult();
}

int Compare()
{
    // 記録（frames.jsonl）の無いフォルダは --analyze でその場で判定する（何も書かない）
    bool analyze = Flag("--analyze");
    var outPath = Opt("-o");
    var title = Opt("--title") ?? "セッションの比較";
    if (rest.Count == 0) { Console.Error.WriteLine("フォルダを1つ以上指定してください"); return 1; }
    var sessions = new List<SessionSummary>();
    foreach (var arg in rest)
    {
        var folder = Path.GetFullPath(arg);
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, '/'));
        IReadOnlyList<FrameRecord> records = new FrameJournal(folder).ReadLatest();
        if (records.Count == 0 && analyze) records = AnalyzeInMemory(folder);
        if (records.Count == 0) { Console.Error.WriteLine($"{name}: 記録がありません（--analyze でその場で判定、または apc check {arg} --out <フォルダ>）"); continue; }
        sessions.Add(SessionComparison.Summarize(name, records));
        Console.Error.WriteLine($"{name}: {records.Count} 枚");
    }
    if (sessions.Count == 0) return 1;
    Console.WriteLine("開始(JST)         枚数  正常   総露出  FWHM(\")  最小   (px)   星数   伸び  背景    焦点距離  カメラ / 対象 / セッション");
    foreach (var s in sessions.OrderBy(s => s.StartUtc))
    {
        var jst = TimeZoneInfo.ConvertTimeFromUtc(s.StartUtc, TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"));
        Console.WriteLine($"{jst:yyyy-MM-dd HH:mm}  {s.Frames,4}  {s.NormalRatio,4:P0}  {s.ExposureMin,5:0} 分  {Fmt(s.FwhmArcsec, "F2"),6}  {Fmt(s.BestFwhmArcsec, "F2"),5}  {Fmt(s.FwhmPx, "F2"),5}  {Fmt(s.Stars, "F0"),5}  {Fmt(s.Elongation, "F2"),4}  {Fmt(s.Background * 100, "F1"),5}%  {Fmt(s.EffectiveFocalMm ?? s.FocalLengthMm, "F0"),5} mm  {s.Camera} / {s.Object} / {s.Name}");
    }
    if (outPath != null)
    {
        if (outPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) SessionComparison.WriteCsv(outPath, sessions);
        else SessionComparison.WriteHtml(outPath, title, sessions);
        Console.WriteLine($"書き出し: {outPath}");
    }
    return 0;
}

/// <summary>フォルダのライトを撮影時刻の順に判定して記録を作る（ファイルには書かない）。</summary>
List<FrameRecord> AnalyzeInMemory(string folder)
{
    var cat = FrameCatalog.Scan(folder, new CatalogOptions());
    var analyzer = new FrameAnalyzer();
    var evaluator = new FrameEvaluator();
    var journal = new FrameJournal(folder);
    var list = new List<FrameRecord>();
    foreach (var f in cat.Frames)
    {
        if (!f.IsLight || f.Error != null) continue;
        var a = analyzer.Analyze(f.Path);
        var r = evaluator.Evaluate(a);
        list.Add(journal.CreateRecord(a, r, f.Segment));
    }
    return list;
}

int Export()
{
    var format = (Opt("--format") ?? "list").ToLowerInvariant();
    var outPath = Opt("-o") ?? throw new ArgumentException("-o <出力ファイル> が必要です");
    var opt = new ExportOptions
    {
        IncludeCaution = !Flag("--no-caution"),
        MinScore = double.Parse(Opt("--min-score") ?? "0"),
        FilterGroup = Opt("--group"),
    };
    if (rest.Count != 1) { Console.Error.WriteLine("フォルダを1つ指定してください"); return 1; }
    var folder = Path.GetFullPath(rest[0]);
    var records = new FrameJournal(folder).ReadLatest();
    if (records.Count == 0) { Console.Error.WriteLine($"記録がありません。先に apc check {rest[0]} を実行してください"); return 1; }
    var rejected = new FrameMover(folder).CurrentlyRejected();
    var accepted = Exporters.Accepted(records, rejected, opt);
    switch (format)
    {
        case "dss": Exporters.WriteDssList(outPath, folder, records, accepted); break;
        case "list": Exporters.WriteList(outPath, folder, accepted); break;
        case "weights": Exporters.WriteWeights(outPath, folder, accepted); break;
        case "report": SessionReport.Write(outPath, Path.GetFileName(folder.TrimEnd('\\', '/')), records, rejected, opt); break;
        default: Console.Error.WriteLine($"不明な形式: {format}（dss / list / weights / report）"); return 1;
    }
    Console.WriteLine($"{Path.GetFileName(outPath)}: 記録 {records.Count} 枚、採用 {accepted.Count} 枚、除外フォルダ {rejected.Count} 枚");
    return 0;
}

static string Fmt(double? v, string format = "G") => v is { } d ? d.ToString(format, CultureInfo.InvariantCulture) : "-";
