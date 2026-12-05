using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using AstroPhotoChecker.App.Services;
using AstroPhotoChecker.Core.Charts;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>1つのグラフ（指標の基準に対する比の推移と、注意・警告の閾値線）。</summary>
/// <summary>凡例の1項目（フィルター名と線の色）。</summary>
public sealed record LegendEntry(string Name, System.Windows.Media.Brush Brush);

public sealed partial class MetricChart : ObservableObject
{
    public MetricChart(string title, string key, bool higherIsWorse)
    {
        Title = title;
        Key = key;
        HigherIsWorse = higherIsWorse;
    }

    public string Title { get; }
    public string Key { get; }
    public bool HigherIsWorse { get; }

    [ObservableProperty] private ISeries[] series = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] xAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] yAxes = Array.Empty<Axis>();
}

/// <summary>
/// 指標の推移グラフ。判定履歴の全件を、撮影時刻（JST）を横軸にして描く。
/// 範囲は 1時間／3時間／全体（天体撮影は1枚が数分なので、TimelapseChecker の 30 分は置かない）。
/// 点をクリックすると、その画像を判定履歴で選ぶ。選んだ画像の位置はオレンジの縦線で示す。
/// </summary>
public partial class MainViewModel
{
    /// <summary>「全体」の最小の幅。</summary>
    private static readonly TimeSpan MinGraphSpan = TimeSpan.FromHours(1);
    /// <summary>監視中で、最新のフレームがこれより新しければ、横軸の右端を今の時刻にする（フレームが止まると空白で分かる）。</summary>
    private static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(30);
    /// <summary>点の丸を描く上限（これより多いと線だけにする）。</summary>
    private const int MaxMarkers = 300;

    private static readonly SKColor SelectedColor = new(0xFF, 0xB7, 0x4D);

    // グラフの点 → 判定履歴の項目（点のクリックで、その画像を選ぶため）
    private readonly Dictionary<object, HistoryItem> _graphItems = new(ReferenceEqualityComparer.Instance);
    private DispatcherTimer? _graphTimer;

    /// <summary>グラフの凡例（フィルターが 2 つ以上のときだけ）。</summary>
    [ObservableProperty] private LegendEntry[] graphLegend = Array.Empty<LegendEntry>();

    /// <summary>フィルターの線の色。L・OSC は白に近い灰、R/G/B・Ha/OIII/SII・DBP/QBP は決まった色、その他は順に割り当てる。</summary>
    private static SKColor FilterColor(string g) => g.Trim().ToUpperInvariant() switch
    {
        "L" or "LUM" or "LUMINANCE" or "OSC" or "NOFILTER" => new SKColor(0xD0, 0xD0, 0xD0),
        "R" or "RED" => new SKColor(0xEF, 0x6B, 0x6B),
        "G" or "GREEN" => new SKColor(0x7C, 0xC6, 0x7E),
        "B" or "BLUE" => new SKColor(0x4F, 0x9B, 0xF0),
        "HA" or "H-ALPHA" or "HALPHA" or "H-A" => new SKColor(0xE0, 0x5F, 0xB0),
        "OIII" or "O3" => new SKColor(0x4D, 0xD0, 0xD0),
        "SII" or "S2" => new SKColor(0xFF, 0x9F, 0x40),
        // デュアル／クワッドバンドの光害カットフィルター（OSC で使う）
        "DBP" or "DUALBAND" or "L-EXTREME" or "L-ENHANCE" => new SKColor(0xFF, 0xD5, 0x4F),
        "QBP" or "QUADBAND" => new SKColor(0xB3, 0x9D, 0xDB),
        _ => Palette[(int)((uint)g.GetHashCode() % (uint)Palette.Length)],
    };
    private static readonly SKColor[] Palette =
        [new(0xA1, 0x88, 0x7F), new(0x90, 0xA4, 0xAE), new(0xC5, 0xE1, 0xA5), new(0xF4, 0x8F, 0xB1)];

    private static int FilterOrder(string g) => g.Trim().ToUpperInvariant() switch
    {
        "L" or "LUM" or "LUMINANCE" => 0, "R" or "RED" => 1, "G" or "GREEN" => 2, "B" or "BLUE" => 3,
        "HA" or "H-ALPHA" or "HALPHA" => 4, "OIII" or "O3" => 5, "SII" or "S2" => 6,
        "DBP" or "DUALBAND" or "L-EXTREME" or "L-ENHANCE" => 7, "QBP" or "QUADBAND" => 8, _ => 9,
    };
    private bool _graphRefreshPending;

    public MetricChart[] Charts { get; } =
    [
        new("FWHM（高度補正・基準比）", FrameEvaluator.Fwhm, true),
        new("星の伸び（基準比）", FrameEvaluator.Elongation, true),
        new("星の数（基準比）", FrameEvaluator.StarCount, false),
        new("背景の明るさ（基準比）", FrameEvaluator.Background, true),
        new("透明度（対応した星の明るさの比）", FrameEvaluator.Flux, false),
        new("ドリフト（px/分）", DriftRateKey, true),
    ];

    /// <summary>幅が狭い配信用レイアウトのとき true。罫線・ラベルを間引く。</summary>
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

    private static SolidColorPaint NewLabelPaint() => new(new SKColor(0xDC, 0xDC, 0xDC));
    private static SolidColorPaint NewSeparatorPaint() => new(new SKColor(0x3F, 0x3F, 0x46));
    private static readonly SKColor LineColor = new(0x37, 0x8A, 0xDD);
    private static readonly SKColor CautionColor = new(0xED, 0xA1, 0x00);
    private static readonly SKColor WarningColor = new(0xE3, 0x49, 0x48);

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

    /// <summary>
    /// グラフの描き直しを予約する。追いつき中は1枚ごとにフレームが届くので、まとめて1回だけ描く。
    /// </summary>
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
    /// <param name="dataSources">クリック位置に近い点（閾値線の点も含む）。履歴の点だけを使う。</param>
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
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"RefreshGraph 例外: {ex.Message}"); }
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

        var th = Settings.Thresholds;
        var step = ChooseStep(to - from);
        // 日付をまたぐ長い範囲（複数の夜）では、ラベルに日付も出す。1晩の中で 0 時をまたぐだけなら時刻だけ
        string format = to - from > TimeSpan.FromHours(12) ? "M/d HH:mm" : "HH:mm";
        _graphItems.Clear();
        // 撮影したフィルター（全件から。範囲を変えても色が変わらないように、名前の順）
        var groups = all.Select(h => h.Evaluation.FilterGroup).Distinct().OrderBy(FilterOrder).ThenBy(g => g).ToArray();
        GraphLegend = groups.Length > 1
            ? groups.Select(g => new LegendEntry(g, new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(FilterColor(g).Red, FilterColor(g).Green, FilterColor(g).Blue)))).ToArray()
            : Array.Empty<LegendEntry>();

        foreach (var c in Charts)
        {
            var (caution, warning) = c.Key switch
            {
                FrameEvaluator.Fwhm => (th.FwhmCaution, th.FwhmWarning),
                FrameEvaluator.Elongation => (th.ElongationCaution, th.ElongationWarning),
                FrameEvaluator.StarCount => (th.StarCountCaution, th.StarCountWarning),
                FrameEvaluator.Flux => (th.FluxCaution, th.FluxWarning),
                DriftRateKey => (th.DriftRateCaution, th.DriftRateWarning),
                _ => (th.BackgroundCaution, th.BackgroundWarning),
            };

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
                    if (!values[i].TryGetValue(c.Key, out var v) || double.IsNaN(v)) continue;
                    var t = pts[i].LocalTime;
                    if (prev is { } pt && t - pt > gap)
                        list.Add(new DateTimePoint(pt + TimeSpan.FromTicks((t - pt).Ticks / 2), null));
                    var dp = new DateTimePoint(t, v);
                    _graphItems[dp] = pts[i];
                    list.Add(dp);
                    if (t >= from && t <= to) shown.Add(v);
                    prev = t;
                }
                if (list.Count > 0) lines.Add((groups.Length > 1 ? FilterColor(g) : LineColor, list.ToArray()));
            }

            bool drift = c.Key == DriftRateKey;
            var (yMin, yMax) = GraphScale.YRange(shown, drift ? 0.2 : 0.1, c.HigherIsWorse, caution, warning, floorZero: drift);
            c.Series = BuildSeries(lines, from, to, caution, warning, markers, selected?.LocalTime, yMin, yMax);
            c.XAxes = [MakeTimeAxis(from, to, step, format)];
            c.YAxes =
            [
                new Axis
                {
                    LabelsPaint = NewLabelPaint(),
                    SeparatorsPaint = NewSeparatorPaint(),
                    TextSize = CompactGraph ? 10 : 11,
                    MinLimit = yMin,
                    MaxLimit = yMax,
                    Labeler = v => v.ToString("0.0#"),
                },
            ];
        }
    }

    private Axis MakeTimeAxis(DateTime from, DateTime to, TimeSpan step, string format) => new()
    {
        Labeler = v => new DateTime((long)v).ToString(format),
        MinLimit = from.Ticks,
        MaxLimit = to.Ticks,
        CustomSeparators = Separators(from, to, step),
        // 配信用（狭い枠）では時刻のラベルを省いて、線を描く高さを確保する
        LabelsPaint = CompactGraph ? null : NewLabelPaint(),
        SeparatorsPaint = NewSeparatorPaint(),
        TextSize = CompactGraph ? 10 : 11,
    };

    private TimeSpan ChooseStep(TimeSpan span)
    {
        double minutes = span.TotalMinutes / (CompactGraph ? 4 : 8);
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

    private static ISeries[] BuildSeries(List<(SKColor Color, DateTimePoint[] Points)> lines, DateTime from, DateTime to, double caution, double warning,
        bool markers, DateTime? selected, double yMin, double yMax)
    {
        LineSeries<DateTimePoint> Threshold(double y, SKColor color, float[] dash) => new()
        {
            Values = new[] { new DateTimePoint(from, y), new DateTimePoint(to, y) },
            Stroke = new SolidColorPaint(color, 1.5f) { PathEffect = new DashEffect(dash) },
            Fill = null,
            GeometrySize = 0,
            GeometryFill = null,
            GeometryStroke = null,
            IsHoverable = false,
        };

        var series = new List<ISeries>();
        foreach (var (color, values) in lines)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Values = values,
                Stroke = new SolidColorPaint(color, 2),
                Fill = null,
                GeometrySize = markers ? 5 : 0,
                GeometryFill = markers ? new SolidColorPaint(color.WithAlpha(220)) : null,
                GeometryStroke = null,
                LineSmoothness = 0,
            });
        }
        series.AddRange(new ISeries[]
        {
            Threshold(caution, CautionColor, [6, 4]),
            Threshold(warning, WarningColor, [2, 3]),
        });
        // 判定履歴で選んだ画像の位置（オレンジの縦線）
        if (selected is { } t)
        {
            series.Add(new LineSeries<DateTimePoint>
            {
                Values = new[] { new DateTimePoint(t, yMin), new DateTimePoint(t, yMax) },
                Stroke = new SolidColorPaint(SelectedColor, 2),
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
