using System.Diagnostics;
using System.Globalization;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Session;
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
               [--mode auto|linear|asinh] [--linked] [--width 1600] [--target 0.25]
          synth -o <folder> [--size 1600x1072] [--bayer RGGB]
                                         合成星野画像のセット（正常・流れ・二重像・ずれ・衛星・雲）を作る
          complete <file>...             ファイルが最後まで書き込まれているかを確認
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
    if (rest.Count != 1) { Console.Error.WriteLine("ファイルを1つ指定してください"); return 1; }
    var src = Path.GetFullPath(rest[0]);
    var dst = Path.GetFullPath(outPath);
    if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("出力先が元画像と同じです");

    var sw = Stopwatch.StartNew();
    var img = ImageLoader.Load(src);
    var settings = new StretchSettings { Mode = mode, Linked = linked, TargetBackground = target };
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

static string Fmt(double? v, string format = "G") => v is { } d ? d.ToString(format, CultureInfo.InvariantCulture) : "-";
