using AstroPhotoChecker.Core.Analysis;

namespace AstroPhotoChecker.Core.Checks;

public enum CheckLevel
{
    Normal = 0,
    Caution = 1,
    Warning = 2,
}

/// <summary>注意・警告の閾値（すべて基準に対する比。絶対値は使わない）。</summary>
public sealed record CheckThresholds
{
    /// <summary>FWHM の増加（比）。ピンボケ・シーイングの悪化。</summary>
    public double FwhmCaution { get; init; } = 1.25;
    public double FwhmWarning { get; init; } = 1.50;
    /// <summary>星の数の減少（比）。雲・霞・夜露。</summary>
    public double StarCountCaution { get; init; } = 0.70;
    public double StarCountWarning { get; init; } = 0.50;
    /// <summary>星の明るさ（フラックスの中央値）の減少（比）。透明度の低下。</summary>
    public double FluxCaution { get; init; } = 0.60;
    public double FluxWarning { get; init; } = 0.40;
    /// <summary>背景の上昇（比）。薄明・月・光害・雲の照り返し。</summary>
    public double BackgroundCaution { get; init; } = 1.30;
    public double BackgroundWarning { get; init; } = 2.00;
    /// <summary>星の伸び（長軸/短軸）の増加（比）。流れ・風。</summary>
    public double ElongationCaution { get; init; } = 1.15;
    public double ElongationWarning { get; init; } = 1.30;
    /// <summary>伸びの向きのそろい方がこれ以上なら「流れ（ガイドエラー）」、未満なら「風・振動」。</summary>
    public double TrailConsistency { get; init; } = 0.6;
    /// <summary>直近の正常フレームを何枚まで基準に使うか。</summary>
    public int BaselineWindow { get; init; } = 10;
    /// <summary>基準にできる最小の計測星数。</summary>
    public int MinStarsForReference { get; init; } = 20;
    /// <summary>
    /// 基準フレームそのものの確認：星の伸びがこれ以上で、向きがそろっている（<see cref="ReferenceTrailConsistency"/> 以上）なら、
    /// 基準自体が流れているとして注意を出す。相対判定だけでは、最初から流れているセッションを見逃すため。
    /// </summary>
    public double ReferenceMaxElongation { get; init; } = 1.4;
    public double ReferenceTrailConsistency { get; init; } = 0.8;
    /// <summary>
    /// 各グループの最初のこの枚数までは、より良いフレーム（FWHM × 伸びが 1 割以上小さい）が来たら基準を入れ替える。
    /// 撮影開始直後の1枚目はピント・ガイドが落ち着いていないことが多いため（参考データで確認）。
    /// 基準が流れている場合は、この枚数を過ぎても良いフレームが来るまで入れ替えを続ける。
    /// </summary>
    public int ReferenceWarmupFrames { get; init; } = 3;
    /// <summary>
    /// FWHM をエアマスの何乗で割って比べるか（シーイングは高度が下がると悪くなるため）。0 なら補正しない。
    /// </summary>
    public double FwhmAirmassExponent { get; init; } = 0.6;
}

/// <summary>判定結果。比はすべて「このフレーム / 基準」。</summary>
public sealed record EvaluationResult
{
    public required CheckLevel Level { get; init; }
    public required IReadOnlyList<string> Reasons { get; init; }
    public required string FilterGroup { get; init; }
    public required bool IsReference { get; init; }
    public string? ReferenceFile { get; init; }
    /// <summary>基準フレームに対する比。</summary>
    public required IReadOnlyDictionary<string, double> RatioToReference { get; init; }
    /// <summary>直近の正常フレームの中央値に対する比。</summary>
    public required IReadOnlyDictionary<string, double> RatioToRecent { get; init; }
    /// <summary>除外を勧めるか（警告のとき）。</summary>
    public bool RecommendReject => Level == CheckLevel.Warning;
}

/// <summary>
/// フィルターのグループごとに基準を持ち、フレームを判定する（TimelapseChecker の SequenceChecker の考え方）。
/// 異常と判定したフレームは基準（直近の正常フレーム）に取り込まない。
/// </summary>
public sealed class FrameEvaluator
{
    public const string Fwhm = "fwhm";
    public const string StarCount = "starCount";
    public const string Flux = "flux";
    public const string Background = "background";
    public const string Elongation = "elongation";

    private sealed class GroupState
    {
        public FrameAnalysis? Reference;
        public readonly List<FrameAnalysis> Recent = new();
        public int FramesSeen;
    }

    private readonly Dictionary<string, GroupState> _groups = new(StringComparer.OrdinalIgnoreCase);

    public FrameEvaluator(CheckThresholds? thresholds = null) => Thresholds = thresholds ?? new CheckThresholds();

    public CheckThresholds Thresholds { get; }

    public FrameAnalysis? ReferenceOf(string group) => _groups.TryGetValue(group, out var g) ? g.Reference : null;

    /// <summary>基準フレームを指定し直す（そのグループの直近の記録もリセットする）。</summary>
    public void SetReference(FrameAnalysis a)
    {
        var g = Group(a.Capture.FilterGroup);
        g.Reference = a;
        g.Recent.Clear();
        g.Recent.Add(a);
    }

    private GroupState Group(string key)
    {
        if (!_groups.TryGetValue(key, out var g)) _groups[key] = g = new GroupState();
        return g;
    }

    /// <summary>判定し、正常なら基準（直近の正常フレーム）に取り込む。</summary>
    public EvaluationResult Evaluate(FrameAnalysis a)
    {
        var t = Thresholds;
        var key = a.Capture.FilterGroup;
        var g = Group(key);

        if (g.Reference == null)
        {
            if (a.MeasuredCount >= t.MinStarsForReference)
            {
                SetReference(a);
                var refReasons = new List<string> { "基準フレーム" };
                var refLevel = CheckLevel.Normal;
                if (ReferenceLooksTrailed(a))
                {
                    refLevel = CheckLevel.Caution;
                    refReasons.Add($"基準フレームの星が流れている（伸び {a.Elongation:F2}、向き {a.MeanAngleDeg:F0}°）。基準を選び直すことを推奨");
                }
                return new EvaluationResult
                {
                    Level = refLevel, Reasons = refReasons, FilterGroup = key, IsReference = true,
                    ReferenceFile = a.FilePath, RatioToReference = Empty, RatioToRecent = Empty,
                };
            }
            return new EvaluationResult
            {
                Level = CheckLevel.Warning,
                Reasons = [a.MeasuredCount == 0 ? "星が写っていない" : $"星が少なすぎて基準にできない（{a.MeasuredCount} 個）"],
                FilterGroup = key, IsReference = false, RatioToReference = Empty, RatioToRecent = Empty,
            };
        }

        g.FramesSeen++;
        if (ShouldReplaceReference(g, a))
        {
            var old = g.Reference;
            SetReference(a);
            var why = new List<string> { "基準フレーム", $"基準を更新（{Path.GetFileName(old.FilePath)} より星像が良い）" };
            var lv = CheckLevel.Normal;
            if (ReferenceLooksTrailed(a))
            {
                lv = CheckLevel.Caution;
                why.Add($"基準フレームの星が流れている（伸び {a.Elongation:F2}、向き {a.MeanAngleDeg:F0}°）。基準を選び直すことを推奨");
            }
            return new EvaluationResult
            {
                Level = lv, Reasons = why, FilterGroup = key, IsReference = true,
                ReferenceFile = a.FilePath, RatioToReference = Empty, RatioToRecent = Empty,
            };
        }

        var refA = g.Reference;
        var refValues = Values(refA);
        // 基準自体が流れているときは、伸びの基準値を上限で頭打ちにする（流れた基準と比べると流れを見逃すため）
        if (ReferenceLooksTrailed(refA)) refValues[Elongation] = Math.Min(refValues[Elongation], t.ReferenceMaxElongation);
        var toRef = Ratios(a, refValues);
        var recent = new Dictionary<string, double>
        {
            [Fwhm] = Robust.Median(g.Recent.Select(CorrectedFwhm)),
            [StarCount] = Robust.Median(g.Recent.Select(x => (double)x.StarCount)),
            [Flux] = Robust.Median(g.Recent.Select(x => x.MedianFlux)),
            [Background] = Robust.Median(g.Recent.Select(x => x.Background)),
            [Elongation] = Robust.Median(g.Recent.Select(x => x.Elongation)),
        };
        var toRecent = Ratios(a, recent);

        var level = CheckLevel.Normal;
        var reasons = new List<string>();
        void Raise(CheckLevel l, string reason)
        {
            if (l == CheckLevel.Normal) return;
            if (l > level) level = l;
            reasons.Add(reason);
        }

        // 悪い方（基準と直近のどちらか）で判定する
        double Worst(string k, bool higherIsWorse)
        {
            double a1 = toRef.GetValueOrDefault(k, double.NaN), a2 = toRecent.GetValueOrDefault(k, double.NaN);
            if (double.IsNaN(a1)) return a2;
            if (double.IsNaN(a2)) return a1;
            return higherIsWorse ? Math.Max(a1, a2) : Math.Min(a1, a2);
        }

        if (a.MeasuredCount == 0)
        {
            Raise(CheckLevel.Warning, "星が写っていない（雲・遮蔽・キャップ）");
        }
        else
        {
            double fw = Worst(Fwhm, true);
            Raise(Level(fw, t.FwhmCaution, t.FwhmWarning, true),
                  AirmassOf(a) is not null && t.FwhmAirmassExponent > 0
                      ? $"星像が太い（FWHM {fw:F2} 倍、高度の補正後）"
                      : $"星像が太い（FWHM {fw:F2} 倍）");

            double el = Worst(Elongation, true);
            var elLevel = Level(el, t.ElongationCaution, t.ElongationWarning, true);
            if (elLevel != CheckLevel.Normal)
                Raise(elLevel, a.AngleConsistency >= t.TrailConsistency
                    ? $"星が流れている（ガイドエラー、伸び {el:F2} 倍、向き {a.MeanAngleDeg:F0}°）"
                    : $"星像が乱れている（風・振動、伸び {el:F2} 倍）");
        }

        double sc = Worst(StarCount, false);
        Raise(Level(sc, t.StarCountCaution, t.StarCountWarning, false), $"星の数が減った（{sc:P0}、雲・霞の可能性）");

        double fl = Worst(Flux, false);
        Raise(Level(fl, t.FluxCaution, t.FluxWarning, false), $"星が暗くなった（{fl:P0}、透明度の低下）");

        double bg = Worst(Background, true);
        Raise(Level(bg, t.BackgroundCaution, t.BackgroundWarning, true), $"背景が明るくなった（{bg:F2} 倍、薄明・月・光害・雲）");

        if (level == CheckLevel.Normal)
        {
            g.Recent.Add(a);
            while (g.Recent.Count > t.BaselineWindow) g.Recent.RemoveAt(0);
        }

        return new EvaluationResult
        {
            Level = level, Reasons = reasons, FilterGroup = key, IsReference = false, ReferenceFile = refA.FilePath,
            RatioToReference = toRef, RatioToRecent = toRecent,
        };
    }

    /// <summary>基準として使うには星が流れすぎているか。</summary>
    public bool ReferenceLooksTrailed(FrameAnalysis a)
        => a.Elongation >= Thresholds.ReferenceMaxElongation && a.AngleConsistency >= Thresholds.ReferenceTrailConsistency;

    /// <summary>
    /// 候補の中から基準に最も向いたフレームを選ぶ（星が多く、FWHM と伸びが小さいもの）。撮影後の一括判定用。
    /// </summary>
    public static FrameAnalysis? ChooseBestReference(IEnumerable<FrameAnalysis> candidates, CheckThresholds? t = null)
    {
        t ??= new CheckThresholds();
        var list = candidates.Where(a => a.MeasuredCount >= t.MinStarsForReference && !double.IsNaN(a.FwhmPx)).ToList();
        if (list.Count == 0) return null;
        double maxStars = list.Max(a => (double)a.StarCount);
        // 小さいほど良い：FWHM × 伸び ÷ 星の数の割合の平方根
        return list.OrderBy(a => a.FwhmPx * a.Elongation / Math.Sqrt(a.StarCount / maxStars)).First();
    }

    private bool ShouldReplaceReference(GroupState g, FrameAnalysis a)
    {
        var r = g.Reference!;
        bool warmup = g.FramesSeen <= Thresholds.ReferenceWarmupFrames;
        if (!warmup && !ReferenceLooksTrailed(r)) return false;
        if (a.MeasuredCount < Thresholds.MinStarsForReference || double.IsNaN(a.FwhmPx)) return false;
        if (a.StarCount < 0.7 * r.StarCount) return false;          // 雲で星が減ったフレームは基準にしない
        if (a.Background > Thresholds.BackgroundCaution * r.Background) return false;   // 背景が明るいフレームも基準にしない
        if (ReferenceLooksTrailed(a) && !ReferenceLooksTrailed(r)) return false;
        return Score(a) < 0.9 * Score(r);
    }

    /// <summary>基準としての良さ（小さいほど良い）：補正後の FWHM × 伸び。</summary>
    private double Score(FrameAnalysis a) => CorrectedFwhm(a) * a.Elongation;

    /// <summary>エアマスで補正した FWHM（エアマス 1 に換算）。エアマスが分からなければそのまま。</summary>
    public double CorrectedFwhm(FrameAnalysis a)
        => AirmassOf(a) is { } x && Thresholds.FwhmAirmassExponent > 0 ? a.FwhmPx / Math.Pow(x, Thresholds.FwhmAirmassExponent) : a.FwhmPx;

    /// <summary>エアマス（ヘッダーの AIRMASS、無ければ高度から Pickering の式で求める）。</summary>
    public static double? AirmassOf(FrameAnalysis a)
    {
        if (a.Capture.Airmass is > 0.9 and < 40) return a.Capture.Airmass;
        if (a.Capture.AltitudeDeg is { } h && h > 1)
            return 1 / Math.Sin((h + 244 / (165 + 47 * Math.Pow(h, 1.1))) * Math.PI / 180);
        return null;
    }

    private static readonly IReadOnlyDictionary<string, double> Empty = new Dictionary<string, double>();

    private Dictionary<string, double> Values(FrameAnalysis a) => new()
    {
        [Fwhm] = CorrectedFwhm(a),
        [StarCount] = a.StarCount,
        [Flux] = a.MedianFlux,
        [Background] = a.Background,
        [Elongation] = a.Elongation,
    };

    private Dictionary<string, double> Ratios(FrameAnalysis a, IReadOnlyDictionary<string, double> baseValues)
    {
        var cur = Values(a);
        var r = new Dictionary<string, double>();
        foreach (var (k, v) in cur)
        {
            double b = baseValues.GetValueOrDefault(k, double.NaN);
            r[k] = double.IsNaN(v) || double.IsNaN(b) || b <= 0 ? double.NaN : v / b;
        }
        return r;
    }

    private static CheckLevel Level(double ratio, double caution, double warning, bool higherIsWorse)
    {
        if (double.IsNaN(ratio)) return CheckLevel.Normal;
        if (higherIsWorse)
            return ratio >= warning ? CheckLevel.Warning : ratio >= caution ? CheckLevel.Caution : CheckLevel.Normal;
        return ratio <= warning ? CheckLevel.Warning : ratio <= caution ? CheckLevel.Caution : CheckLevel.Normal;
    }
}
