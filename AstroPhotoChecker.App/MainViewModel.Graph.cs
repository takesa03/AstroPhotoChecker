using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using AstroPhotoChecker.App.Services;
using AstroPhotoChecker.Core.Charts;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>凡例の1項目（フィルター名と線の色）。</summary>
public sealed record LegendEntry(string Name, Brush Brush);

/// <summary>
/// 指標ごとの帯（名前・最新の値・小さな推移）。帯の小さなグラフは軸を描かず、描く範囲を固定にする
/// （LiveCharts は軸の目盛りの幅を自動で取るので、狭い枠では線を描く場所が残らず何も描かれないため）。
/// </summary>
public sealed partial class MetricChart : ObservableObject
{
    public MetricChart(string title, string shortTitle, string key, bool higherIsWorse)
    {
        Title = title;
        ShortTitle = shortTitle;
        Key = key;
        HigherIsWorse = higherIsWorse;
    }

    /// <summary>帯の小さなグラフの余白（上下に少しだけ）。</summary>
    public static Margin SparkDrawMargin { get; } = new(2, 3, 2, 3);

    public string Title { get; }
    public string ShortTitle { get; }
    public string Key { get; }
    public bool HigherIsWorse { get; }

    [ObservableProperty] private ISeries[] series = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] xAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] yAxes = Array.Empty<Axis>();
    [ObservableProperty] private IEnumerable<CoreSection> sections = Array.Empty<CoreSection>();
    /// <summary>最新（判定履歴で選んでいるときはその画像）の値。</summary>
    [ObservableProperty] private string latestText = "-";
    [ObservableProperty] private Brush latestBrush = Brushes.Gray;
    [ObservableProperty] private string latestFilter = "";
    [ObservableProperty] private Brush latestFilterBrush = Brushes.Gray;
    /// <summary>大きなグラフに出している指標か。</summary>
    [ObservableProperty] private bool isSelected;
}

/// <summary>
/// 指標の推移。判定履歴の全件を、撮影時刻（JST）を横軸にして描く。
/// 標準レイアウト：選んだ指標の大きなグラフ1つと、指標ごとの帯6本。配信用レイアウト：帯だけ。
/// 範囲は 1時間／3時間／全体（天体撮影は1枚が数分なので、TimelapseChecker の 30 分は置かない）。
/// 大きなグラフの点をクリックすると、その画像を判定履歴で選ぶ。選んだ画像の位置はオレンジの縦線で示す。
/// </summary>
public partial class MainViewModel
{
    /// <summary>「全体」の最小の幅。</summary>
    private static readonly TimeSpan MinGraphSpan = TimeSpan.FromHours(1);
    /// <summary>監視中で、最新のフレームがこれより新しければ、横軸の右端を今の時刻にする（フレームが止まると空白で分かる）。</summary>
    private static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(30);
    /// <summary>点の丸を描く上限（これより多いと線だけにする）。</summary>
    private const int MaxMarkers = 300;

    /// <summary>大きなグラフの描く範囲の余白（左に縦軸の目盛り、下に時刻）。固定にして、狭くても必ず線を描く。</summary>
    public static Margin MainDrawMargin { get; } = new(46, 8, 12, 22);

    private static readonly SKColor SelectedColor = new(0xFF, 0xB7, 0x4D);
    private static readonly SKColor LabelColor = new(0xDC, 0xDC, 0xDC);
    private static readonly SKColor SeparatorColor = new(0x3F, 0x3F, 0x46);
    private static readonly SKColor LineColor = new(0x37, 0x8A, 0xDD);
    private static readonly SKColor CautionColor = new(0xED, 0xA1, 0x00);
    private static readonly SKColor WarningColor = new(0xE3, 0x49, 0x48);

    // 大きなグラフの点 → 判定履歴の項目（点のクリックで、その画像を選ぶため）
    private readonly Dictionary<object, HistoryItem> _graphItems = new(ReferenceEqualityComparer.Instance);
    private DispatcherTimer? _graphTimer;
    private bool _graphRefreshPending;

    public MetricChart[] Charts { get; } =
    [
        new("FWHM（高度補正・基準比）", "FWHM", FrameEvaluator.Fwhm, true),
        new("星の伸び（基準比）", "伸び", FrameEvaluator.Elongation, true),
        new("星の数（基準比）", "星の数", FrameEvaluator.StarCount, false),
        new("背景の明るさ（基準比）", "背景", FrameEvaluator.Background, true),
        new("透明度（対応した星の明るさの比）", "透明度", FrameEvaluator.Flux, false),
        new("ドリフト（px/分）", "ドリフト", DriftRateKey, true),
    ];

    [ObservableProperty] private ISeries[] mainSeries = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] mainXAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] mainYAxes = Array.Empty<Axis>();
    [ObservableProperty] private IEnumerable<CoreSection> mainSections = Array.Empty<CoreSection>();
    [ObservableProperty] private string mainChartTitle = "";

    /// <summary>グラフの凡例（フィルターが 2 つ以上のときだけ）。</summary>
    [ObservableProperty] private LegendEntry[] graphLegend = Array.Empty<LegendEntry>();

    /// <summary>幅が狭い配信用レイアウトのとき true（大きなグラフを出さない）。</summary>
    public bool CompactGraph
    {
        get => _compactGraph;
        set
        {
            if (_compactGraph == value) return;
            _compactGraph = value;
            RefreshGraph();
        }
    }
    private bool _compactGraph;

    /// <summary>グラフの表示範囲（"1h"・"3h"・"all"）。</summary>
    public string GraphRange
    {
        get => Settings.GraphRange is "1h" or "3h" or "all" ? Settings.GraphRange : "all";
        set
        {
            if (GraphRange == value) return;
            Settings.GraphRange = value;
            OnPropertyChanged();
            try { SettingsStore.SaveApp(Settings); } catch (IOException) { }
            RefreshGraph();
        }
    }

    [RelayCommand]
    private void SetGraphRange(string range) => GraphRange = range;

    /// <summary>大きなグラフに出す指標。</summary>
    private MetricChart SelectedMetric => Charts.FirstOrDefault(c => c.Key == Settings.GraphMetric) ?? Charts[0];

    /// <summary>帯のクリックで、大きなグラフの指標を切り替える。</summary>
    [RelayCommand]
    private void SelectMetric(string key)
    {
        if (Settings.GraphMetric == key) return;
        Settings.GraphMetric = key;
        try { SettingsStore.SaveApp(Settings); } catch (IOException) { }
        RefreshGraph();
    }

    /// <summary>フィルターの線の色（ヘッダーの名前から種類を判別）。LRGB 以外は LRGB・閾値の帯・選択の縦線と重ならない色。</summary>
    private static SKColor FilterColor(string g) => FilterNames.Classify(g) switch
    {
        FilterKind.L or FilterKind.Unfiltered => new SKColor(0xD0, 0xD0, 0xD0),   // 灰
        FilterKind.R => new SKColor(0xEF, 0x6B, 0x6B),
        FilterKind.G => new SKColor(0x7C, 0xC6, 0x7E),
        FilterKind.B => new SKColor(0x4F, 0x9B, 0xF0),
        FilterKind.Ha => new SKColor(0xF4, 0x72, 0xB6),         // ピンク
        FilterKind.OIII => new SKColor(0x22, 0xD3, 0xEE),       // シアン
        FilterKind.SII => new SKColor(0xA7, 0x8B, 0xFA),        // 紫
        FilterKind.DualBand => new SKColor(0xA3, 0xE6, 0x35),   // ライム
        FilterKind.QuadBand => new SKColor(0xD4, 0xA3, 0x73),   // 薄茶
        _ => Palette[StableHash(g) % Palette.Length],
    };
    // 判別できないフィルターの色（上の色と重ならないもの）
    private static readonly SKColor[] Palette = [new(0x90, 0xA4, 0xAE), new(0x80, 0xCB, 0xC4), new(0xE6, 0xC8, 0xF5)];

    // string.GetHashCode は起動ごとに変わるので、色が毎回同じになるよう自前で計算する
    private static int StableHash(string s)
    {
        unchecked { int h = 17; foreach (var ch in s) h = h * 31 + ch; return h & 0x7FFFFFFF; }
    }

    private static int FilterOrder(string g) => (int)FilterNames.Classify(g);

    private static SolidColorBrush ToBrush(SKColor c)
    {
        var b = new SolidColorBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
        b.Freeze();
        return b;
    }

    private void InitializeGraph()
    {
        // 監視中は横軸の右端が今の時刻になるので、フレームが届かない間も更新する
        _graphTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _graphTimer.Tick += (_, _) => { if (IsMonitoring) RefreshGraph(); };
        _graphTimer.Start();
        RefreshGraph();
    }

    private void ResetGraph() => RefreshGraph();

    /// <summary>ドリフトの速さのグラフのキー（比ではなく、センサーの画素/分）。</summary>
    public const string DriftRateKey = "driftRate";

    /// <summary>グラフの描き直しを予約する。追いつき中は1枚ごとにフレームが届くので、まとめて1回だけ描く。</summary>
    private void RequestGraphRefresh()
    {
        if (_graphRefreshPending) return;
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null) { RefreshGraph(); return; }
        _graphRefreshPending = true;
        d.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _graphRefreshPending = false;
            RefreshGraph();
        }));
    }

    /// <summary>グラフの点がクリックされたとき（MainWindow から呼ぶ）。その画像を判定履歴で選ぶ。</summary>
    /// <param name="dataSources">クリック位置に近い順の点（選択の線の点も含む）。履歴の点だけを使う。</param>
    public void SelectGraphPoint(IEnumerable<object?> dataSources)
    {
        foreach (var d in dataSources)
        {
            if (d != null && _graphItems.TryGetValue(d, out var item))
            {
                SelectedHistory = item;
                return;
            }
        }
    }

    public void RefreshGraph()
    {
        try { RefreshGraphCore(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RefreshGraph 例外: {ex}");
            StatusMessage = $"グラフを描けませんでした: {ex.GetType().Name} {ex.Message}";
        }
    }

    /// <summary>グラフに出す値（基準フレームは比が 1、ドリフトは位置合わせできたフレームだけ）。</summary>
    private static Dictionary<string, double> GraphValues(HistoryItem h)
    {
        var r = h.Evaluation;
        var v = r.IsReference
            ? new Dictionary<string, double>
            {
                [FrameEvaluator.Fwhm] = 1, [FrameEvaluator.Elongation] = 1, [FrameEvaluator.StarCount] = 1,
                [FrameEvaluator.Background] = 1, [FrameEvaluator.Flux] = 1,
            }
            : r.RatioToReference.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (r.Position is { Matched: true } p) v[DriftRateKey] = p.DriftRatePxPerMin;
        return v;
    }

    private (double Caution, double Warning) ThresholdsOf(string key)
    {
        var th = Settings.Thresholds;
        return key switch
        {
            FrameEvaluator.Fwhm => (th.FwhmCaution, th.FwhmWarning),
            FrameEvaluator.Elongation => (th.ElongationCaution, th.ElongationWarning),
            FrameEvaluator.StarCount => (th.StarCountCaution, th.StarCountWarning),
            FrameEvaluator.Flux => (th.FluxCaution, th.FluxWarning),
            DriftRateKey => (th.DriftRateCaution, th.DriftRateWarning),
            _ => (th.BackgroundCaution, th.BackgroundWarning),
        };
    }

    private (DateTime From, DateTime To) GraphWindow(HistoryItem[] items)
    {
        var now = Jst.Now;
        if (items.Length == 0) return (now - MinGraphSpan, now);

        var first = items[0].LocalTime;
        var last = items[^1].LocalTime;
        bool live = IsMonitoring && now > last && now - last < LiveWindow;
        if (GraphRange == "all")
        {
            var end0 = live ? now : last;
            var pad = TimeSpan.FromTicks(Math.Max((end0 - first).Ticks, MinGraphSpan.Ticks) / 50);
            var end = live ? now : last + pad;
            // 撮影が短いうちは最小の幅（右端に寄せる）
            var start = first - pad < end - MinGraphSpan ? first - pad : end - MinGraphSpan;
            return (start, end);
        }

        var width = GraphRange == "1h" ? TimeSpan.FromHours(1) : TimeSpan.FromHours(3);
        // 右端：撮影中なら今の時刻、撮影後の確認なら最新のフレームの撮影時刻
        var to = live ? now : last + TimeSpan.FromTicks(width.Ticks / 30);
        // 選んだ画像が範囲の外（または端のすぐ近く）なら、その画像を中心にする。
        // ただし撮影の最初より前・通常の右端より後ろには広げない（データの無い空白を出さない）
        var margin = TimeSpan.FromTicks(width.Ticks / 20);
        if (SelectedHistory is { } sel && (sel.LocalTime < to - width + margin || sel.LocalTime > to - margin))
        {
            var latest = to;
            to = sel.LocalTime + TimeSpan.FromTicks(width.Ticks / 2);
            var earliest = first - margin + width;
            if (to < earliest) to = earliest;
            if (to > latest) to = latest;
        }
        return (to - width, to);
    }

    private void RefreshGraphCore()
    {
        var all = History.OrderBy(h => h.LocalTime).ToArray();
        var (from, to) = GraphWindow(all);

        // 範囲内の点（線が端まで届くよう、外側の1点ずつも含める）
        int lo = 0, hi = all.Length - 1;
        while (lo < all.Length && all[lo].LocalTime < from) lo++;
        while (hi >= 0 && all[hi].LocalTime > to) hi--;
        lo = Math.Max(0, lo - 1);
        hi = Math.Min(all.Length - 1, hi + 1);
        var pts = hi >= lo ? all[lo..(hi + 1)] : Array.Empty<HistoryItem>();
        var values = pts.Select(GraphValues).ToArray();
        bool markers = pts.Count(p => p.LocalTime >= from && p.LocalTime <= to) <= MaxMarkers;
        // 撮影の間隔が大きく空いた所（雲で止めた・別の夜）は、線をつながない
        var gap = GraphScale.GapThreshold(all.Select(h => h.LocalTime).ToArray());
        var selected = SelectedHistory is { } s && s.LocalTime >= from && s.LocalTime <= to ? s : null;

        // 帯に出す値：判定履歴で選んでいればその画像、なければ最新
        var current = SelectedHistory ?? (all.Length > 0 ? all[^1] : null);
        var currentValues = current != null ? GraphValues(current) : null;

        // 撮影したフィルター（全件から。範囲を変えても色が変わらないように、種類の順）
        var groups = all.Select(h => h.Evaluation.FilterGroup).Distinct().OrderBy(FilterOrder).ThenBy(g => g).ToArray();
        GraphLegend = groups.Length > 1
            ? groups.Select(g => new LegendEntry(g, ToBrush(FilterColor(g)))).ToArray()
            : Array.Empty<LegendEntry>();

        var step = ChooseStep(to - from);
        // 日付をまたぐ長い範囲（複数の夜）では、ラベルに日付も出す。1晩の中で 0 時をまたぐだけなら時刻だけ
        string format = to - from > TimeSpan.FromHours(12) ? "M/d HH:mm" : "HH:mm";
        var main = SelectedMetric;
        _graphItems.Clear();

        foreach (var c in Charts)
        {
            var (caution, warning) = ThresholdsOf(c.Key);
            bool isMain = c == main;

            // フィルターごとに別の線にする（比はフィルターごとの基準に対する値なので、混ぜると上下に跳ぶ）
            var lines = new List<(SKColor Color, DateTimePoint[] Points)>();
            var shown = new List<double>(pts.Length);
            foreach (var g in groups)
            {
                var list = new List<DateTimePoint>(pts.Length + 8);
                DateTime? prev = null;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (pts[i].Evaluation.FilterGroup != g) continue;
                    if (!values[i].TryGetValue(c.Key, out var v) || !double.IsFinite(v)) continue;
                    var t = pts[i].LocalTime;
                    if (prev is { } pt && t - pt > gap)
                        list.Add(new DateTimePoint(pt + TimeSpan.FromTicks((t - pt).Ticks / 2), null));
                    var dp = new DateTimePoint(t, v);
                    if (isMain) _graphItems[dp] = pts[i];
                    list.Add(dp);
                    if (t >= from && t <= to) shown.Add(v);
                    prev = t;
                }
                if (list.Count > 0) lines.Add((groups.Length > 1 ? FilterColor(g) : LineColor, list.ToArray()));
            }

            bool drift = c.Key == DriftRateKey;
            var (yMin, yMax) = GraphScale.YRange(shown, drift ? 0.2 : 0.1, c.HigherIsWorse, caution, warning, floorZero: drift);

            // 帯の小さなグラフ（軸・目盛り・点は描かない。点が1つだけの線は丸で出す）
            c.Series = BuildLines(lines, markers: false, strokeWidth: 1.5f, selected?.LocalTime, yMin, yMax);
            c.XAxes = [new Axis { MinLimit = from.Ticks, MaxLimit = to.Ticks, LabelsPaint = null, SeparatorsPaint = null, ShowSeparatorLines = false }];
            c.YAxes = [new Axis { MinLimit = yMin, MaxLimit = yMax, LabelsPaint = null, SeparatorsPaint = null, ShowSeparatorLines = false }];
            c.Sections = Zones(c.HigherIsWorse, caution, warning, yMin, yMax);
            c.IsSelected = isMain && !CompactGraph;
            SetLatest(c, currentValues, current, caution, warning);

            if (!isMain) continue;
            // 大きなグラフ
            MainChartTitle = c.Title;
            MainSeries = BuildLines(lines, markers, strokeWidth: 2, selected?.LocalTime, yMin, yMax);
            MainSections = Zones(c.HigherIsWorse, caution, warning, yMin, yMax);
            MainXAxes =
            [
                new Axis
                {
                    Labeler = v => new DateTime((long)v).ToString(format),
                    MinLimit = from.Ticks,
                    MaxLimit = to.Ticks,
                    CustomSeparators = Separators(from, to, step),
                    LabelsPaint = new SolidColorPaint(LabelColor),
                    SeparatorsPaint = new SolidColorPaint(SeparatorColor),
                    TextSize = 11,
                },
            ];
            MainYAxes =
            [
                new Axis
                {
                    MinLimit = yMin,
                    MaxLimit = yMax,
                    // 目盛りは 5 本まで（狭くても重ならないように）
                    CustomSeparators = Enumerable.Range(0, 5).Select(i => yMin + (yMax - yMin) * i / 4).ToArray(),
                    LabelsPaint = new SolidColorPaint(LabelColor),
                    SeparatorsPaint = new SolidColorPaint(SeparatorColor),
                    TextSize = 11,
                    Labeler = v => drift ? v.ToString("0.0#") : v.ToString("0.00"),
                },
            ];
        }
    }

    /// <summary>帯の値の文字と色（判定の色：正常は白、注意は黄、警告は赤）。</summary>
    private static void SetLatest(MetricChart c, Dictionary<string, double>? values, HistoryItem? item, double caution, double warning)
    {
        c.LatestFilter = item?.Evaluation.FilterGroup ?? "";
        c.LatestFilterBrush = item != null ? ToBrush(FilterColor(item.Evaluation.FilterGroup)) : Brushes.Gray;
        if (values == null || !values.TryGetValue(c.Key, out var v) || !double.IsFinite(v))
        {
            c.LatestText = "-";
            c.LatestBrush = Brushes.Gray;
            return;
        }
        c.LatestText = c.Key == DriftRateKey ? $"{v:F2}" : $"×{v:F2}";
        bool warn = c.HigherIsWorse ? v >= warning : v <= warning;
        bool caut = c.HigherIsWorse ? v >= caution : v <= caution;
        c.LatestBrush = ToBrush(warn ? WarningColor : caut ? CautionColor : LabelColor);
    }

    /// <summary>注意（黄）・警告（赤）の範囲を背景の帯にする（破線より、小さな枠でも見分けやすい）。</summary>
    private static CoreSection[] Zones(bool higherIsWorse, double caution, double warning, double yMin, double yMax)
    {
        RectangularSection Zone(double a, double b, SKColor color) => new()
        {
            Yi = Math.Min(a, b),
            Yj = Math.Max(a, b),
            Fill = new SolidColorPaint(color.WithAlpha(0x38)),
        };
        // 表示の範囲の外まで伸ばす（外側は描かれない）
        double top = Math.Max(yMax, Math.Max(caution, warning)) + 1;
        double bottom = Math.Min(yMin, Math.Min(caution, warning)) - 1;
        return higherIsWorse
            ? [Zone(caution, warning, CautionColor), Zone(warning, top, WarningColor)]
            : [Zone(warning, caution, CautionColor), Zone(bottom, warning, WarningColor)];
    }

    private static TimeSpan ChooseStep(TimeSpan span)
    {
        double minutes = span.TotalMinutes / 8;
        foreach (var m in new[] { 10, 15, 30, 60, 120, 180, 360, 720, 1440 })
            if (minutes <= m) return TimeSpan.FromMinutes(m);
        return TimeSpan.FromDays(Math.Ceiling(minutes / 1440));
    }

    private static double[] Separators(DateTime from, DateTime to, TimeSpan step)
    {
        var first = new DateTime(from.Ticks - from.Ticks % step.Ticks + step.Ticks);
        var list = new List<double>();
        for (var t = first; t <= to; t += step) list.Add(t.Ticks);
        return list.ToArray();
    }

    private static ISeries[] BuildLines(List<(SKColor Color, DateTimePoint[] Points)> lines, bool markers, float strokeWidth,
        DateTime? selected, double yMin, double yMax)
    {
        var series = new List<ISeries>();
        foreach (var (color, values) in lines)
        {
            // 点が1つだけの線は、丸を描かないと見えないので丸を出す
            bool dots = markers || values.Count(v => v.Value != null) == 1;
            series.Add(new LineSeries<DateTimePoint>
            {
                Values = values,
                Stroke = new SolidColorPaint(color, strokeWidth),
                Fill = null,
                GeometrySize = dots ? (markers ? 5 : 4) : 0,
                GeometryFill = dots ? new SolidColorPaint(color.WithAlpha(220)) : null,
                GeometryStroke = null,
                LineSmoothness = 0,
            });
        }
        // 判定履歴で選んだ画像の位置（オレンジの縦線）
        if (selected is { } t)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Values = new[] { new DateTimePoint(t, yMin), new DateTimePoint(t, yMax) },
                Stroke = new SolidColorPaint(SelectedColor, strokeWidth),
                Fill = null,
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
            });
        }
        return series.ToArray();
    }
}
