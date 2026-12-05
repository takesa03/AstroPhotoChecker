using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.App.Services;

public static class AppPaths
{
    // %AppData% はパッケージ仮想化の対象になり実体が変わることがあるため、
    // TimelapseChecker と同様に exe と同じ場所の settings/ に保存する（Git 管理外）。
    public static string SettingsDirectory
    {
        get
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "settings");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>解析結果の保存先（撮影フォルダごと）。撮影情報に観測地が入ることがあるので settings の下に置く。消しても読み直すだけ。</summary>
    public static string AnalysisCacheDirectory => Path.Combine(SettingsDirectory, "cache", "analysis");

    /// <summary>観測地（個人情報）。アプリの設定とは別ファイルにする。</summary>
    public static string SiteFile => Path.Combine(SettingsDirectory, "site.json");

    /// <summary>撮影ソフトのヘッダー対応表の上書き（任意）。</summary>
    public static string HeaderMapFile => Path.Combine(SettingsDirectory, "header_map.json");
    public static string CameraSensorsFile => Path.Combine(SettingsDirectory, "camera_sensors.json");
}

/// <summary>アプリの設定（settings/app_settings.json）。観測地はここに入れない。</summary>
public class AppSettings
{
    /// <summary>監視する撮影フォルダ（N.I.N.A の PC の共有フォルダなど）。</summary>
    public string WatchFolder { get; set; } = "";
    /// <summary>判定する拡張子（; 区切り）。</summary>
    public string Extensions { get; set; } = ".fits;.fit;.fts;.xisf;.tif;.tiff;.cr2;.cr3;.nef;.arw;.raf;.orf;.rw2;.dng";
    /// <summary>サブフォルダも監視する（N.I.N.A で対象・フィルターごとにフォルダを分けている場合）。</summary>
    public bool Recursive { get; set; } = true;
    /// <summary>監視開始時にフォルダ内の既存のフレームも判定する（途中から監視を始めたとき用）。</summary>
    public bool ProcessExistingFiles { get; set; } = true;
    /// <summary>フォルダを見に行く間隔（秒）。ネットワーク越しでは変更通知が抜けやすいので、こちらが主。</summary>
    public int PollSeconds { get; set; } = 3;
    /// <summary>
    /// ファイル名の日時のパターン（正規表現。名前付きグループ y または yy・M・d・h・m・s）。
    /// 空なら N.I.N.A（yyyy-MM-dd_HH-mm-ss）と StellaShot（yyMMdd_HHmm_）の既定の形を試す。
    /// 撮影時刻はヘッダーを優先し、ファイル名は照合と予備にだけ使う。
    /// </summary>
    public string FileNamePattern { get; set; } = "";
    /// <summary>判定結果を撮影フォルダの AstroPhotoChecker.frames.jsonl に記録する。</summary>
    public bool WriteJournal { get; set; } = true;
    /// <summary>推移グラフの横軸の範囲（"1h"・"3h"・"all"）。</summary>
    public string GraphRange { get; set; } = "all";
    /// <summary>大きなグラフに出す指標（FrameEvaluator のキー）。</summary>
    public string GraphMetric { get; set; } = "fwhm";
    /// <summary>配信用レイアウトのアコーディオンで開いている部分（情報・拡大グラフ・指標・リスト）。</summary>
    public bool StreamInfoOpen { get; set; } = true;
    public bool StreamMainChartOpen { get; set; } = false;
    public bool StreamStripsOpen { get; set; } = true;
    public bool StreamHistoryOpen { get; set; } = true;
    /// <summary>配信用レイアウトの映像（プレビュー）の高さ（境界のドラッグで変える）。</summary>
    public double StreamPreviewHeight { get; set; } = 420;

    /// <summary>N.I.N.A の Advanced API プラグインにつなぐ（読むだけ。保存の知らせですぐ判定し、ディザーなどを記録する）。</summary>
    public bool NinaEnabled { get; set; } = false;
    /// <summary>N.I.N.A の PC の名前か IP アドレス。</summary>
    public string NinaHost { get; set; } = "";
    public int NinaPort { get; set; } = 1888;

    /// <summary>ASTAP でプレートソルブする（基準フレームと N 枚ごと）。</summary>
    public bool SolveEnabled { get; set; } = true;
    public string AstapPath { get; set; } = AstroPhotoChecker.Astrometry.AstapSolver.DefaultPath;
    /// <summary>基準フレームのほかに、何枚ごとに解くか（0 なら基準フレームだけ）。</summary>
    public int SolveEveryFrames { get; set; } = 10;
    /// <summary>ヘッダーの架台の向きから探す範囲（度）。</summary>
    public double SolveRadiusDeg { get; set; } = 10;

    /// <summary>警告のフレームを判定直後に除外フォルダへ移す（撮影中は撮影ソフトとの兼ね合いがあるので既定はオフ）。</summary>
    public bool AutoReject { get; set; } = false;
    /// <summary>除外フォルダを理由別のサブフォルダに分ける（_rejected/guiding など）。</summary>
    public bool RejectByCategory { get; set; } = true;
    /// <summary>一緒に移す付随ファイルの拡張子（; 区切り）。</summary>
    public string SidecarExtensions { get; set; } = ".wcs;.ini;.xmp;.CameraSettings.txt;.metadata.json";
    /// <summary>相対的にスコアが低いフレームを除外の候補にする（中央値 − k × MAD 未満）。</summary>
    public bool RejectRelativeLowScore { get; set; } = true;
    public double RejectLowScoreK { get; set; } = 3.0;

    public AstroPhotoChecker.Core.Storage.FrameMover CreateMover(string folder)
        => new(folder, SidecarExtensions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    public bool AutoStart { get; set; } = false;

    public bool SoundEnabled { get; set; } = true;
    public bool SoundOnCaution { get; set; } = false;
    public string SoundFilePath { get; set; } = "";
    public int RepeatSeconds { get; set; } = 10;
    /// <summary>警告音を鳴らすデバイス（空なら既定のデバイス）。配信に乗せたくなければ、配信に使わないデバイスを選ぶ。</summary>
    public string AlarmDevice { get; set; } = "";
    /// <summary>警告音の音量（0〜1）。</summary>
    public double AlarmVolume { get; set; } = 1.0;

    /// <summary>配信用レイアウトで起動する。</summary>
    public bool StreamLayout { get; set; } = false;
    /// <summary>配信用レイアウトのウィンドウの幅・高さ・位置（物理ピクセル）。配信画面でこの PC の画面が映る範囲に合わせる。高さ 0 は作業領域いっぱい、位置が負なら水平中央・上端。</summary>
    public int StreamWindowWidth { get; set; } = 646;
    public int StreamWindowHeight { get; set; } = 1032;
    public int StreamWindowLeft { get; set; } = -1;
    public int StreamWindowTop { get; set; } = -1;
    /// <summary>配信用レイアウトの文字の大きさの倍率。</summary>
    public double StreamFontScale { get; set; } = 1.0;

    /// <summary>拡大ウィンドウを表示するモニター（0 から。範囲外ならメインウィンドウと同じモニター）。</summary>
    public int EnlargeMonitorIndex { get; set; } = -1;
    /// <summary>拡大ウィンドウで検出した星の印を表示する。</summary>
    public bool EnlargeShowStars { get; set; } = false;
    /// <summary>拡大ウィンドウで検出した線（人工衛星・飛行機・流星）を表示する。</summary>
    public bool EnlargeShowLines { get; set; } = true;
    /// <summary>拡大ウィンドウで写野の天体（アノテーション）を表示する。</summary>
    public bool EnlargeShowObjects { get; set; } = true;

    /// <summary>天体のカタログ（ASTAP に付いている deep_sky.csv）の場所。</summary>
    public string CatalogPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AstapPath) ?? "", "deep_sky.csv");
    /// <summary>拡大ウィンドウでファイル名・時刻・判定を表示する。</summary>
    public bool EnlargeShowInfo { get; set; } = true;

    /// <summary>表示用ストレッチ（判定には影響しない）。</summary>
    public StretchMode StretchMode { get; set; } = StretchMode.Auto;
    public bool StretchLinked { get; set; } = false;
    /// <summary>オートホワイトバランス（背景を灰色に、星の平均を白に。RGB 同じより優先）。</summary>
    public bool StretchAutoWhiteBalance { get; set; } = false;
    public double StretchTarget { get; set; } = 0.25;
    /// <summary>基準画像と同じストレッチの値で表示する（背景の明るさの違いが見える）。</summary>
    public bool StretchSameAsReference { get; set; } = false;

    public CheckThresholds Thresholds { get; set; } = new();

    public StretchSettings ToStretchSettings() => StretchSettings.FromBrightness(StretchMode, StretchTarget, StretchLinked, StretchAutoWhiteBalance);
}

public class WindowSettings
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 900;
    public bool Maximized { get; set; }
    public double HistoryHeight { get; set; } = 220;
    /// <summary>標準レイアウトの左側（状態・プレビュー）の幅。</summary>
    public double LeftWidth { get; set; } = 480;
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static string AppFile => Path.Combine(AppPaths.SettingsDirectory, "app_settings.json");
    private static string WindowFile => Path.Combine(AppPaths.SettingsDirectory, "window_settings.json");

    public static AppSettings LoadApp() => Load<AppSettings>(AppFile);
    public static void SaveApp(AppSettings s) => Save(AppFile, s);
    public static WindowSettings LoadWindow() => Load<WindowSettings>(WindowFile);
    public static void SaveWindow(WindowSettings s) => Save(WindowFile, s);

    private static T Load<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れた設定は既定値で起動し、元のファイルは残しておく
            try { File.Copy(path, path + ".broken", true); } catch (IOException) { }
        }
        return new T();
    }

    private static void Save<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, true);
    }
}
