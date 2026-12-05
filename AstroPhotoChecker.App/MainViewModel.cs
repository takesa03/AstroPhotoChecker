using AstroPhotoChecker.Core.Imaging;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AstroPhotoChecker.App.Services;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>画面に表示中のフレーム（拡大ウィンドウと共有する）。</summary>
public sealed record ShownFrame(BitmapSource Bitmap, FrameAnalysis? Analysis, EvaluationResult? Evaluation, bool IsLatest);

public partial class MainViewModel : ObservableObject, IDisposable
{

    private readonly AlarmPlayer _alarm = new();
    private FrameMonitor? _monitor;
    private ShownFrame? _latest;

    public MainViewModel()
    {
        Settings = SettingsStore.LoadApp();
        FolderText = Settings.WatchFolder;
        _alarm.Error += m => Ui(() => StatusMessage = m);
        InitializeGraph();
    }

    public AppSettings Settings { get; private set; }

    public ObservableCollection<HistoryItem> History { get; } = new();

    [ObservableProperty] private string folderText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StartStopText))] private bool isMonitoring;
    public string StartStopText => IsMonitoring ? "監視停止" : "監視開始";

    // 状態バナー
    [ObservableProperty] private CheckLevel? statusLevel;
    [ObservableProperty] private string statusTitle = "待機中";
    /// <summary>N.I.N.A との連携の状態（下段に小さく出す。連携していなければ空）。</summary>
    [ObservableProperty] private string ninaStatus = "";
    [ObservableProperty] private string ninaDetail = "";
    [ObservableProperty] private string statusReason = "撮影フォルダを指定して「監視開始」を押してください";
    [ObservableProperty] private bool alarmActive;
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty] private bool connected = true;
    [ObservableProperty] private int queueLength;

    // 撮影の情報（最新のフレーム）
    [ObservableProperty] private string objectText = "-";
    [ObservableProperty] private string filterText = "-";
    [ObservableProperty] private string exposureText = "-";
    [ObservableProperty] private string fwhmText = "-";
    [ObservableProperty] private string starsText = "-";
    [ObservableProperty] private string elongationText = "-";
    [ObservableProperty] private string backgroundText = "-";
    [ObservableProperty] private string altitudeText = "-";
    [ObservableProperty] private string positionText = "-";
    [ObservableProperty] private string fieldText = "-";

    /// <summary>プレートソルブの結果（フレームのパス → 結果）。アノテーションなどに使う。</summary>
    public Dictionary<string, AstroPhotoChecker.Astrometry.SolveResult> Solutions { get; } = new(StringComparer.OrdinalIgnoreCase);
    [ObservableProperty] private string countText = "0";
    [ObservableProperty] private string countDetailText = "";
    [ObservableProperty] private string totalExposureText = "";
    [ObservableProperty] private string referenceText = "-";
    /// <summary>N.I.N.A の計測（HFR・星数）とガイドの RMS（連携しているとき）。</summary>
    [ObservableProperty] private string ninaText = "-";

    // プレビュー
    [ObservableProperty] private ShownFrame? shown;
    [ObservableProperty] private string previewTitle = "最新";
    [ObservableProperty] private string previewTimeText = "";

    partial void OnShownChanged(ShownFrame? value)
        => PreviewTimeText = value?.Analysis is { } a ? $"{Jst.FromUtc(a.Capture.ObservationTimeUtc):HH:mm:ss} JST" : "";
    [ObservableProperty] private bool isViewingSelected;
    [ObservableProperty] private int newWhileSelected;
    [ObservableProperty] private HistoryItem? selectedHistory;

    private int _frames, _cautions, _warnings;
    private double _exposureAll, _exposureGood;

    partial void OnSelectedHistoryChanged(HistoryItem? value)
    {
        RequestGraphRefresh();   // 選んだ画像の縦線
        if (value == null) return;
        ShowHistoryItem(value);
    }

    [RelayCommand]
    private void StartStop()
    {
        if (IsMonitoring) StopMonitoring();
        else StartMonitoring();
    }

    public void StartMonitoring()
    {
        var folder = FolderText.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            StatusMessage = "撮影フォルダが見つかりません";
            return;
        }
        Settings.WatchFolder = folder;
        SettingsStore.SaveApp(Settings);

        History.Clear();
        ResetGraph();
        _frames = _cautions = _warnings = 0;
        _exposureAll = _exposureGood = 0;
        UpdateCounts();
        _latest = null;
        _latestItem = null;
        _lastFieldText = "-";
        Shown = null;
        ReturnToLatest();

        _monitor = new FrameMonitor(Settings);
        _monitor.FrameProcessed += r => Ui(() => OnFrame(r));
        _monitor.Message += m => Ui(() => StatusMessage = $"{Jst.Now:HH:mm:ss} {m}");
        _monitor.ConnectionChanged += ok => Ui(() =>
        {
            Connected = ok;
            if (!ok) SetBanner(CheckLevel.Caution, "データ待ち（接続なし）", "撮影フォルダに接続できません。復帰したら続きから処理します");
        });
        _monitor.QueueLengthChanged += n => Ui(() => QueueLength = n);
        NinaStatus = Settings.NinaEnabled ? "N.I.N.A 接続中…" : "";
        _monitor.NinaConnectionChanged += (ok, msg) => Ui(() => { NinaStatus = ok ? "N.I.N.A ●" : "N.I.N.A ×"; NinaDetail = msg; });
        _monitor.NinaEventReceived += (ev, text) => Ui(() =>
        {
            NinaDetail = $"{Jst.Now:HH:mm:ss} {text}";
            StatusMessage = $"{Jst.Now:HH:mm:ss} N.I.N.A：{text}";
        });
        _monitor.FrameSolved += (path, res) => Ui(() => OnSolved(path, res));
        _monitor.Start(folder);
        _lastFolder = _monitor.Folder;
        IsMonitoring = true;
        SetBanner(null, "監視中", "新しいフレームを待っています");
    }

    /// <summary>監視中（または最後に監視した）撮影フォルダ。</summary>
    public string? CurrentFolder => _lastFolder;
    private string? _lastFolder;

    /// <summary>判定履歴を、記録（FrameRecord）の形にする（除外の候補を選ぶため）。</summary>
    public IReadOnlyList<(HistoryItem Item, AstroPhotoChecker.Core.Storage.FrameRecord Record)> HistoryRecords(string folder)
    {
        var journal = new AstroPhotoChecker.Core.Storage.FrameJournal(folder);
        return History.Select(h => (h, journal.CreateRecord(h.Analysis, h.Evaluation))).ToList();
    }

    public void StopMonitoring()
    {
        _monitor?.Dispose();
        _monitor = null;
        IsMonitoring = false;
        StopAlarm();
        SetBanner(null, "停止中", "監視を停止しました");
    }

    private void OnFrame(FrameResult fr)
    {
        var a = fr.Analysis;
        var r = fr.Evaluation;
        var item = new HistoryItem(a, r) { NinaMetrics = fr.NinaMetrics };
        _latestItem = item;
        // 撮影の新しい順に並べる（N.I.N.A の知らせと追いつきが混ざっても順番が前後しないよう、撮影時刻で位置を決める）
        int at = 0;
        while (at < History.Count && History[at].LocalTime > item.LocalTime) at++;
        History.Insert(at, item);

        _frames++;
        if (r.Level == CheckLevel.Caution) _cautions++;
        if (r.Level == CheckLevel.Warning) _warnings++;
        double exp = a.Capture.ExposureSec ?? 0;
        _exposureAll += exp;
        if (r.Level != CheckLevel.Warning) _exposureGood += exp;
        UpdateCounts();
        // 履歴の画像を見ている間は、情報欄はその画像のまま（最新に戻すと最新の内容にする）
        if (!IsViewingSelected) ShowInfo(item, latest: true);
        RequestGraphRefresh();
        // 追いつき中の途中のフレームは表示用の画像がない（最後の 1 枚で表示する）
        if (fr.Display != null)
        {
            var bmp = ToBitmap(fr.Display);
            _latest = new ShownFrame(bmp, a, r, true);
            if (IsViewingSelected) NewWhileSelected++;
            else Shown = _latest;
        }

        var groupRef = _monitor?.ReferenceOf(r.FilterGroup);
        ReferenceText = groupRef == null ? "-" : $"{Path.GetFileName(groupRef.FilePath)}（{r.FilterGroup}）";
        RefreshReferenceMarks();

        // 既存フレームの判定中（追いつき中）は警告音を鳴らさない
        if (!IsViewingSelected) ShowBanner(item);
        if (!fr.IsCatchUp) MaybeAlarm(r.Level);

        // 自動退避（警告のフレーム、流星だけの警告は除く）
        if (Settings.AutoReject && !r.IsReference && r.Level == CheckLevel.Warning && CurrentFolder != null)
        {
            var cats = r.Categories.Where(c => c != ReasonCategory.Meteor).ToList();
            if (cats.Count > 0)
            {
                var mover = Settings.CreateMover(CurrentFolder);
                var rel = System.IO.Path.GetRelativePath(CurrentFolder, a.FilePath).Replace('\\', '/');
                var res = mover.Reject(rel, cats[0], Settings.RejectByCategory, item.Reasons);
                item.IsRejected = res.Done;
                StatusMessage = $"{Jst.Now:HH:mm:ss} 自動退避: {item.FileName}（{res.Message}）";
            }
        }
    }

    private void UpdateCounts()
    {
        CountText = _frames.ToString();
        CountDetailText = $"注意 {_cautions}  警告 {_warnings}";
        TotalExposureText = $"採用 {_exposureGood / 60:F0} 分 / 全 {_exposureAll / 60:F0} 分";
    }

    /// <summary>プレートソルブが終わって、天体の表示が変わるとき。</summary>
    public event Action? ObjectsChanged;

    private AstroPhotoChecker.Astrometry.DeepSkyCatalog? _catalog;
    private bool _catalogTried;
    private readonly Dictionary<string, IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation>> _annotationCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 表示中のフレームの天体（解析画像の座標）。プレートソルブしたフレームはその解から、解いていないフレームは
    /// グループの基準フレームの解と星の位置合わせの変換から求める。
    /// </summary>
    public IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation> AnnotationsFor(ShownFrame f)
    {
        if (f.Analysis is not { } a) return [];
        if (_annotationCache.TryGetValue(a.FilePath, out var cached)) return cached;
        if (!_catalogTried) { _catalogTried = true; _catalog = AstroPhotoChecker.Astrometry.DeepSkyCatalog.Load(Settings.CatalogPath); }
        if (_catalog == null) return [];
        double scale = 1.0 / a.BinFactor;
        IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation> result = [];
        if (Solutions.TryGetValue(a.FilePath, out var s) && s.Success)
            result = AstroPhotoChecker.Astrometry.Annotator.Find(s.Wcs!, _catalog, scale);
        else if (f.Evaluation?.ReferenceFile is { } refPath && Solutions.TryGetValue(refPath, out var rs) && rs.Success
                 && f.Evaluation.Position is { Matched: true, Transform: { } t })
        {
            result = AstroPhotoChecker.Astrometry.Annotator.Find(rs.Wcs!, _catalog, scale).Select(an =>
            {
                var (x, y) = t.Apply(an.X, an.Y);
                return an with { X = x, Y = y, MajorPx = an.MajorPx * t.Scale, MinorPx = an.MinorPx * t.Scale, AngleDeg = an.AngleDeg + t.RotationDeg };
            }).ToList();
        }
        else return [];   // まだ解けていない（あとで解けたら作り直す）
        _annotationCache[a.FilePath] = result;
        return result;
    }

    private void OnSolved(string path, AstroPhotoChecker.Astrometry.SolveResult res)
    {
        var name = Path.GetFileName(path);
        if (!res.Success)
        {
            StatusMessage = $"{Jst.Now:HH:mm:ss} プレートソルブ失敗: {name}（{res.Message}）";
            return;
        }
        Solutions[path] = res;
        _annotationCache.Clear();
        ObjectsChanged?.Invoke();
        var item = History.FirstOrDefault(h => string.Equals(h.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item != null) item.Solve = res;
        _lastFieldText = FormatField(res, item?.Analysis.Capture);
        // 最新を表示中なら最後に解けた写野、履歴の画像を見ているならその画像が解けたときだけ更新
        if (!IsViewingSelected) FieldText = _lastFieldText;
        else if (SelectedHistory == item && item != null) FieldText = _lastFieldText;
        StatusMessage = $"{Jst.Now:HH:mm:ss} プレートソルブ: {name}（{res.ElapsedMs} ms）";
    }

    private HistoryItem? _latestItem;
    private string _lastFieldText = "-";

    private static string FormatField(AstroPhotoChecker.Astrometry.SolveResult res, AstroPhotoChecker.Core.Capture.CaptureInfo? c)
    {
        var fl = c != null && res.EffectiveFocalLengthMm(c) is { } f ? $"  焦点距離 {f:F0} mm" : "";
        return $"{AstroPhotoChecker.Astrometry.Sky.FormatRa(res.CenterRaDeg!.Value)}  {AstroPhotoChecker.Astrometry.Sky.FormatDec(res.CenterDecDeg!.Value)}  " +
               $"{res.PixelScaleArcsec:F3}\"/px  北 {res.RotationDeg:F0}°{(res.Flipped == true ? "（鏡像）" : "")}{fl}";
    }

    /// <summary>判定の帯をそのフレームの判定にする。</summary>
    private void ShowBanner(HistoryItem item)
    {
        var r = item.Evaluation;
        var levelText = r.Level switch { CheckLevel.Warning => "警告", CheckLevel.Caution => "注意", _ => "正常" };
        var reasons = item.Reasons;
        SetBanner(r.Level, r.IsReference && r.Level == CheckLevel.Normal ? "正常（基準）" : levelText,
                  reasons.Length > 0 ? reasons : $"{item.TimeText} のフレームに問題はありません");
    }

    /// <summary>情報欄をそのフレームの内容にする。最新のときの写野は最後に解けたもの、履歴の画像はその画像の解。</summary>
    private void ShowInfo(HistoryItem item, bool latest)
    {
        ShowBanner(item);
        UpdateInfo(item.Analysis);
        UpdatePosition(item.Evaluation);
        NinaText = FormatNina(item.NinaMetrics);
        FieldText = latest ? _lastFieldText
                  : item.Solve is { Success: true } s ? FormatField(s, item.Analysis.Capture)
                  : "未ソルブ（右クリックで解けます）";
    }

    private void UpdatePosition(EvaluationResult r)
    {
        if (r.IsReference) { PositionText = "基準（ずれ 0）"; return; }
        if (r.Position is not { } p) { PositionText = "-"; return; }
        if (!p.Matched) { PositionText = "星の並びが基準と合わない"; return; }
        var drift = double.IsNaN(p.DriftRatePxPerMin) ? "" : $"  ドリフト {p.DriftRatePxPerMin:F1} px/分";
        var flip = p.MeridianFlipped ? "（子午線反転後）" : "";
        double rot = p.MeridianFlipped ? Math.IEEERemainder(p.RotationDeg - 180, 360) : Math.IEEERemainder(p.RotationDeg, 360);
        PositionText = $"ずれ {p.DxPx:+0;-0}, {p.DyPx:+0;-0} px  回転 {rot:+0.00;-0.00}°{flip}{drift}";
    }

    private static string FormatNina(IReadOnlyDictionary<string, double?>? m)
    {
        if (m == null || m.Count == 0) return "-";
        double? V(string k) => m.TryGetValue(k, out var v) ? v : null;
        var parts = new List<string>();
        if (V("nina.hfrPx") is { } hfr) parts.Add($"HFR {hfr:F2} px");
        if (V("nina.stars") is { } st) parts.Add($"星 {st:F0}");
        if (V("nina.rmsTotalArcsec") is { } ra) parts.Add($"ガイド RMS {ra:F2}″");
        else if (V("nina.rmsTotalPx") is { } rp) parts.Add($"ガイド RMS {rp:F2} px");
        var during = new List<string>();
        if (V("nina.dither") is > 0) during.Add("ディザー");
        if (V("nina.guiderStop") is > 0) during.Add("ガイド停止");
        if (V("nina.flip") is > 0) during.Add("子午線反転");
        if (V("nina.autofocus") is > 0) during.Add("オートフォーカス");
        if (during.Count > 0) parts.Add("露出中に" + string.Join("・", during));
        return parts.Count > 0 ? string.Join("  ", parts) : "-";
    }

    private void UpdateInfo(FrameAnalysis a)
    {
        var c = a.Capture;
        ObjectText = c.Object ?? (c.ObjectRaDeg is { } ra && c.ObjectDecDeg is { } dec ? $"RA {ra / 15:F2}h  Dec {dec:+0.0;-0.0}°" : "-");
        FilterText = c.FilterGroup;
        ExposureText = c.ExposureSec is { } e ? $"{e:0.#} s" + (c.Gain is { } g ? $"  Gain {g:0}" : "") + (c.SensorTempC is { } t ? $"  {t:0.0}℃" : "") : "-";
        FwhmText = a.FwhmArcsec is { } s ? $"{s:F2}\"（{a.FwhmPx:F1} px）" : $"{a.FwhmPx:F1} px";
        StarsText = $"{a.StarCount}";
        ElongationText = $"{a.Elongation:F2}（向きのそろい {a.AngleConsistency:F2}）";
        BackgroundText = $"{a.Background * 100:F1}%";
        AltitudeText = c.AltitudeDeg is { } alt ? $"{alt:F0}°" + (FrameEvaluator.AirmassOf(a) is { } x ? $"（エアマス {x:F2}）" : "") : "-";
    }

    private void SetBanner(CheckLevel? level, string title, string reason)
    {
        StatusLevel = level;
        StatusTitle = title;
        StatusReason = reason;
    }

    private void MaybeAlarm(CheckLevel level)
    {
        if (!Settings.SoundEnabled) return;
        bool ring = level == CheckLevel.Warning || (level == CheckLevel.Caution && Settings.SoundOnCaution);
        if (!ring) return;
        AlarmActive = true;
        // 確認済みでも、新しいフレームで問題が判定されたら鳴らし直す（TimelapseChecker と同じ）
        _alarm.Configure(Settings.AlarmDevice, Settings.AlarmVolume);
        _alarm.Start(Settings.SoundFilePath, Settings.RepeatSeconds);
        RequestAttention?.Invoke();
    }

    /// <summary>警告時にウィンドウを前面に出す。</summary>
    public event Action? RequestAttention;

    [RelayCommand]
    private void Acknowledge() => StopAlarm();

    private void StopAlarm()
    {
        _alarm.Stop();
        AlarmActive = false;
    }

    /// <summary>判定履歴の「今の基準」の目印を付け直す（フィルターのグループごとに 1 枚）。</summary>
    private void RefreshReferenceMarks()
    {
        if (_monitor == null) return;
        var refs = new Dictionary<string, string?>();
        foreach (var h in History)
        {
            var g = h.Evaluation.FilterGroup;
            if (!refs.TryGetValue(g, out var p)) refs[g] = p = _monitor.ReferenceOf(g)?.FilePath;
            h.IsCurrentReference = p != null && string.Equals(p, h.Path, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    private void UseLatestAsReference()
    {
        var item = _latestItem ?? History.FirstOrDefault();
        if (item == null || _monitor == null) return;
        if (_monitor.SetReference(item.Path))
        {
            ReferenceText = $"{item.FileName}（{item.Evaluation.FilterGroup}）";
            StatusMessage = $"{Jst.Now:HH:mm:ss} 基準を {item.FileName} にしました";
            RefreshReferenceMarks();
        }
    }

    [RelayCommand]
    private void UseSelectedAsReference()
    {
        var item = SelectedHistory;
        if (item == null || _monitor == null) return;
        if (_monitor.SetReference(item.Path))
        {
            ReferenceText = $"{item.FileName}（{item.Evaluation.FilterGroup}）";
            StatusMessage = $"{Jst.Now:HH:mm:ss} 基準を {item.FileName} にしました";
            RefreshReferenceMarks();
        }
    }

    /// <summary>選択したフレームをプレートソルブし直す（ASTAP の出力は一時フォルダだけ。撮影フォルダには書かない）。</summary>
    [RelayCommand]
    private void SolveSelected()
    {
        var item = SelectedHistory;
        if (item == null) return;
        if (_monitor == null) { StatusMessage = $"{Jst.Now:HH:mm:ss} 監視中だけプレートソルブできます"; return; }
        if (_monitor.SolveNow(item.Path))
            StatusMessage = $"{Jst.Now:HH:mm:ss} プレートソルブを始めました: {item.FileName}";
    }

    /// <summary>選択したフレームをエクスプローラーで表示する（ファイルには何もしない）。</summary>
    [RelayCommand]
    private void RevealSelected()
    {
        var item = SelectedHistory;
        if (item == null || !File.Exists(item.Path)) return;
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
    }

    private int _renderVersion;

    // ---- プレビューのストレッチの操作（表示だけ。元画像と判定には影響しない） ----

    public static IReadOnlyList<string> StretchModeNames { get; } = ["オート", "asinh", "線形"];

    public int StretchModeIndex
    {
        get => Settings.StretchMode switch { StretchMode.Asinh => 1, StretchMode.Linear => 2, _ => 0 };
        set
        {
            var m = value switch { 1 => StretchMode.Asinh, 2 => StretchMode.Linear, _ => StretchMode.Auto };
            if (m == Settings.StretchMode) return;
            Settings.StretchMode = m;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAutoStretch));
            RequestRestretch();
        }
    }

    public bool IsAutoStretch => Settings.StretchMode == StretchMode.Auto;

    /// <summary>オートの背景の明るさ（0.02〜0.8）。</summary>
    public double StretchTarget
    {
        get => Settings.StretchTarget;
        set
        {
            value = Math.Clamp(Math.Round(value, 3), 0.02, 0.8);
            if (Math.Abs(value - Settings.StretchTarget) < 1e-9) return;
            Settings.StretchTarget = value;
            OnPropertyChanged();
            RequestRestretch();
        }
    }

    /// <summary>色の合わせ方：0 そのまま（RGB 同じ）・1 背景を合わせる（色ごと）・2 オートホワイトバランス。</summary>
    public static IReadOnlyList<string> ColorModeNames { get; } = ["色そのまま", "背景を合わせる", "オート WB"];

    public int ColorModeIndex
    {
        get => Settings.StretchAutoWhiteBalance ? 2 : Settings.StretchLinked ? 0 : 1;
        set
        {
            if (value == ColorModeIndex) return;
            Settings.StretchAutoWhiteBalance = value == 2;
            Settings.StretchLinked = value == 0;
            OnPropertyChanged();
            RequestRestretch();
        }
    }

    [RelayCommand]
    private void ResetStretch()
    {
        StretchTarget = 0.25;
        StretchModeIndex = 0;
        ColorModeIndex = 1;
    }

    private System.Windows.Threading.DispatcherTimer? _restretchTimer;

    /// <summary>スライダーを動かしている間に描き直しが重ならないよう、少し待ってからまとめて描き直す。</summary>
    private void RequestRestretch()
    {
        _restretchTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(150), System.Windows.Threading.DispatcherPriority.Background, async (t, _) =>
        {
            ((System.Windows.Threading.DispatcherTimer)t!).Stop();
            await RestretchShownAsync();
        }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        _restretchTimer.Stop();
        _restretchTimer.Start();
    }

    private async Task RestretchShownAsync()
    {
        try { SettingsStore.SaveApp(Settings); } catch (IOException) { }
        var shown = Shown;
        var path = shown?.Analysis?.FilePath;
        if (shown == null || path == null) return;
        int version = ++_renderVersion;
        var monitor = _monitor ?? new FrameMonitor(Settings);
        var disp = await Task.Run(() => monitor.Restretch(path));
        if (version != _renderVersion || disp == null) return;
        var frame = shown with { Bitmap = ToBitmap(disp) };
        if (ReferenceEquals(shown, _latest)) _latest = frame;
        Shown = frame;
    }

    private async void ShowHistoryItem(HistoryItem item)
    {
        IsViewingSelected = true;
        PreviewTitle = "選択";
        ShowInfo(item, latest: false);
        int version = ++_renderVersion;
        var monitor = _monitor ?? new FrameMonitor(Settings);
        var disp = await Task.Run(() => monitor.Render(item.Path));
        if (version != _renderVersion || disp == null) return;
        Shown = new ShownFrame(ToBitmap(disp), item.Analysis, item.Evaluation, false);
    }

    [RelayCommand]
    private void ReturnToLatest()
    {
        _renderVersion++;
        IsViewingSelected = false;
        NewWhileSelected = 0;
        PreviewTitle = "最新";
        SelectedHistory = null;
        if (_latest != null) Shown = _latest;
        if (_latestItem != null) ShowInfo(_latestItem, latest: true);
    }

    public void ReloadSettings(AppSettings s)
    {
        Settings = s;
        SettingsStore.SaveApp(s);
        RefreshGraph();
        if (IsMonitoring) StatusMessage = "設定を保存しました（判定の閾値・監視の設定は、監視を開始し直すと反映されます）";
    }

    public void SaveFolderSetting()
    {
        Settings.WatchFolder = FolderText.Trim();
        SettingsStore.SaveApp(Settings);
    }

    private static BitmapSource ToBitmap(DisplayImage d)
    {
        var fmt = d.Channels == 3 ? PixelFormats.Bgr24 : PixelFormats.Gray8;
        var bmp = BitmapSource.Create(d.Width, d.Height, 96, 96, fmt, null, d.Pixels, d.Width * d.Channels);
        bmp.Freeze();
        return bmp;
    }

    private static void Ui(Action a)
    {
        var app = Application.Current;
        if (app == null) return;
        if (app.Dispatcher.CheckAccess()) a();
        else app.Dispatcher.BeginInvoke(a);
    }

    public void Dispose()
    {
        _monitor?.Dispose();
        _alarm.Stop();
    }
}
