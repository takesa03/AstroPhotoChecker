using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>1つのグラフ（指標の基準に対する比の推移と、注意・警告の閾値線）。</summary>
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
/// 指標の推移グラフ。天体撮影は1枚が数分なので、TimelapseChecker の「直近30分」ではなく
/// 監視の開始から現在まで（最低1時間の幅）を表示する。
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan MinGraphSpan = TimeSpan.FromHours(1);

    private sealed record GraphPoint(DateTime Time, IReadOnlyDictionary<string, double> Ratios);

    private readonly List<GraphPoint> _graphPoints = new();
    private DispatcherTimer? _graphTimer;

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

    private static SolidColorPaint NewLabelPaint() => new(new SKColor(0xDC, 0xDC, 0xDC));
    private static SolidColorPaint NewSeparatorPaint() => new(new SKColor(0x3F, 0x3F, 0x46));
    private static readonly SKColor LineColor = new(0x37, 0x8A, 0xDD);
    private static readonly SKColor CautionColor = new(0xED, 0xA1, 0x00);
    private static readonly SKColor WarningColor = new(0xE3, 0x49, 0x48);

    private void InitializeGraph()
    {
        // 横軸は現在時刻まで伸びるので、フレームが届かない間も更新する
        _graphTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _graphTimer.Tick += (_, _) => { if (IsMonitoring) RefreshGraph(); };
        _graphTimer.Start();
        RefreshGraph();
    }

    private void ResetGraph()
    {
        _graphPoints.Clear();
        RefreshGraph();
    }

    /// <summary>ドリフトの速さのグラフのキー（比ではなく、センサーの画素/分）。</summary>
    public const string DriftRateKey = "driftRate";

    private void AddGraphPoint(FrameAnalysis a, EvaluationResult r)
    {
        var t = Jst.FromUtc(a.Capture.ObservationTimeUtc);
        var ratios = r.IsReference
            ? Charts.ToDictionary(c => c.Key, c => c.Key == DriftRateKey ? double.NaN : 1.0)
            : r.RatioToReference.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (r.Position is { Matched: true } p) ratios[DriftRateKey] = p.DriftRatePxPerMin;
        _graphPoints.Add(new GraphPoint(t, ratios));
        RefreshGraph();
    }

    public void RefreshGraph()
    {
        try { RefreshGraphCore(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"RefreshGraph 例外: {ex.Message}"); }
    }

    private void RefreshGraphCore()
    {
        var now = Jst.Now;
        DateTime from, to;
        if (_graphPoints.Count == 0) { from = now - MinGraphSpan; to = now; }
        else
        {
            from = _graphPoints.Min(p => p.Time);
            var last = _graphPoints.Max(p => p.Time);
            // 撮影中は現在時刻まで伸ばす。過去のデータ（別の夜のフォルダなど）なら最後のフレームまで
            to = now - last < TimeSpan.FromHours(2) && now > last ? now : last;
        }
        if (to - from < MinGraphSpan) from = to - MinGraphSpan;
        var th = Settings.Thresholds;
        var step = ChooseStep(to - from);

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
            var values = _graphPoints
                .OrderBy(p => p.Time)
                .Where(p => p.Ratios.TryGetValue(c.Key, out var v) && !double.IsNaN(v))
                .Select(p => new DateTimePoint(p.Time, p.Ratios[c.Key]))
                .ToArray();
            c.Series = BuildSeries(values, from, to, caution, warning);
            c.XAxes = [MakeTimeAxis(from, to, step)];

            double maxV = values.Length > 0 ? values.Max(v => v.Value ?? 0) : 1;
            double minV = values.Length > 0 ? values.Min(v => v.Value ?? 1) : 1;
            c.YAxes =
            [
                new Axis
                {
                    LabelsPaint = NewLabelPaint(),
                    SeparatorsPaint = NewSeparatorPaint(),
                    TextSize = CompactGraph ? 10 : 11,
                    MinLimit = c.Key == DriftRateKey ? 0 : c.HigherIsWorse ? Math.Min(0.8, minV * 0.95) : Math.Min(warning * 0.9, minV * 0.95),
                    MaxLimit = c.HigherIsWorse ? Math.Max(warning * 1.1, maxV * 1.05) : Math.Max(1.2, maxV * 1.05),
                    Labeler = v => v.ToString("0.0#"),
                },
            ];
        }
    }

    private Axis MakeTimeAxis(DateTime from, DateTime to, TimeSpan step) => new()
    {
        Labeler = v => new DateTime((long)v).ToString("HH:mm"),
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
        foreach (var m in new[] { 10, 15, 30, 60, 120, 180 })
            if (minutes <= m) return TimeSpan.FromMinutes(m);
        return TimeSpan.FromHours(6);
    }

    private static double[] Separators(DateTime from, DateTime to, TimeSpan step)
    {
        var first = new DateTime(from.Ticks - from.Ticks % step.Ticks + step.Ticks);
        var list = new List<double>();
        for (var t = first; t <= to; t += step) list.Add(t.Ticks);
        return list.ToArray();
    }

    private static ISeries[] BuildSeries(DateTimePoint[] values, DateTime from, DateTime to, double caution, double warning)
    {
        LineSeries<DateTimePoint> Threshold(double y, SKColor color, float[] dash) => new()
        {
            Values = new[] { new DateTimePoint(from, y), new DateTimePoint(to, y) },
            Stroke = new SolidColorPaint(color, 1.5f) { PathEffect = new DashEffect(dash) },
            Fill = null,
            GeometrySize = 0,
            GeometryFill = null,
            GeometryStroke = null,
        };

        return
        [
            new LineSeries<DateTimePoint>
            {
                Values = values,
                Stroke = new SolidColorPaint(LineColor, 2),
                Fill = null,
                GeometrySize = 5,
                GeometryFill = new SolidColorPaint(LineColor.WithAlpha(200)),
                GeometryStroke = null,
                LineSmoothness = 0,
            },
            Threshold(caution, CautionColor, [6, 4]),
            Threshold(warning, WarningColor, [2, 3]),
        ];
    }
}
