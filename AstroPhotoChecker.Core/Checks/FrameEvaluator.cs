using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Registration;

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

    // ── 位置（P3）──
    /// <summary>二重像（ガイドの跳び）を警告にする。</summary>
    public bool DoubleImageWarning { get; init; } = true;
    /// <summary>基準と重なる範囲の割合（スタックに使える範囲）。注意 / 警告。</summary>
    public double OverlapCaution { get; init; } = 0.90;
    public double OverlapWarning { get; init; } = 0.75;
    /// <summary>ドリフト（ずれの進む速さ、センサーの画素/分）。注意 / 警告。ディザリングのばらつきは除いて、傾向だけを見る。</summary>
    public double DriftRateCaution { get; init; } = 1.0;
    public double DriftRateWarning { get; init; } = 3.0;
    /// <summary>傾向を求めるのに使う直近の時間（分）と最小の枚数。</summary>
    public double DriftWindowMinutes { get; init; } = 60;
    public int DriftMinFrames { get; init; } = 4;
    /// <summary>前のフレームからの跳び：「最近の移動量の中央値 × この倍数」と <see cref="JumpMinPx"/> の大きい方を超えたら注意。</summary>
    public double JumpFactor { get; init; } = 5;
    public double JumpMinPx { get; init; } = 80;
    /// <summary>基準からの回転（度、子午線反転の 180° は除く）。注意 / 警告。</summary>
    public double RotationCautionDeg { get; init; } = 0.5;
    public double RotationWarningDeg { get; init; } = 2.0;
    /// <summary>センサー温度の基準との差（℃）がこれを超えたら注意（ダークが合わなくなる）。</summary>
    public double SensorTempToleranceC { get; init; } = 2.0;
    /// <summary>
    /// 同じグループで前のフレームからこの時間（分）以上空いたら、基準を選び直す（0 なら選び直さない）。
    /// 撮影の中断・再開では、導入し直し・ピント合わせ・空の状態の変化で条件が変わるため（参考データ M27 で確認）。
    /// </summary>
    public double ResetGapMinutes { get; init; } = 20;

    // ── 線状の写り込み（P4）──
    /// <summary>
    /// 種類ごとの判定レベル。飛行機は明るく太い線が多くスタックの外れ値除去でも残りやすいので警告、
    /// 人工衛星は外れ値除去で消えることが多いので注意、流星は残したい人もいるので注意（除外は勧めない）。
    /// </summary>
    public CheckLevel AirplaneLevel { get; init; } = CheckLevel.Warning;
    public CheckLevel SatelliteLevel { get; init; } = CheckLevel.Caution;
    public CheckLevel MeteorLevel { get; init; } = CheckLevel.Caution;
    public CheckLevel UnknownLineLevel { get; init; } = CheckLevel.Caution;

    /// <summary>総合スコアの重み（P5）。</summary>
    public ScoreWeights Score { get; init; } = new();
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
    /// <summary>位置合わせの結果（基準に対するずれ・回転・重なり・ドリフト）。</summary>
    public PositionInfo? Position { get; init; }
    /// <summary>総合スコア（0〜100、基準フレームが 100）。</summary>
    public double Score { get; init; } = double.NaN;
    /// <summary>理由の分類（<see cref="ReasonCategory"/>）。退避するときのサブフォルダ名に使う。</summary>
    public IReadOnlyList<string> Categories => Reasons.Where(x => x != "基準フレーム" && !x.StartsWith("N.I.N.A：") && !x.StartsWith("基準を") && !x.StartsWith("撮影の再開") && x != "子午線反転後")
        .Select(ReasonCategory.Of).Distinct().ToList();
    /// <summary>除外を勧めるか（警告のとき）。</summary>
    public bool RecommendReject => Level == CheckLevel.Warning;
}

/// <summary>位置合わせの結果。長さはセンサーの画素。</summary>
public sealed record PositionInfo
{
    public required bool Matched { get; init; }
    public int MatchedStars { get; init; }
    /// <summary>グループの基準に対する画面中央のずれ。</summary>
    public double DxPx { get; init; }
    public double DyPx { get; init; }
    public double ShiftPx => Math.Sqrt(DxPx * DxPx + DyPx * DyPx);
    /// <summary>基準からの回転（度、画像座標。子午線反転なら 180° 前後）。</summary>
    public double RotationDeg { get; init; }
    /// <summary>子午線反転の後か（基準と PIERSIDE が違う、または 180° 回っている）。</summary>
    public bool MeridianFlipped { get; init; }
    /// <summary>基準と重なる範囲の割合（0〜1）。</summary>
    public double Overlap { get; init; } = double.NaN;
    /// <summary>対応した星どうしの明るさの比（中央値）。透明度の目安。</summary>
    public double MatchedFluxRatio { get; init; } = double.NaN;
    /// <summary>ドリフト（全グループ共通の位置の基準からのずれ）。</summary>
    public double DriftDxPx { get; init; } = double.NaN;
    public double DriftDyPx { get; init; } = double.NaN;
    /// <summary>ずれの進む速さ（センサーの画素/分）。求められなければ NaN。</summary>
    public double DriftRatePxPerMin { get; init; } = double.NaN;
    /// <summary>前のフレームからの移動量（センサーの画素）。</summary>
    public double StepPx { get; init; } = double.NaN;
    /// <summary>グループの基準（解析画像の座標）からこのフレームへの変換。基準の座標・アノテーションを写すのに使う。</summary>
    public SimilarityTransform? Transform { get; init; }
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
        public DateTime? LastTime;
    }

    private readonly Dictionary<string, GroupState> _groups = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// ドリフトはフィルターをまたいだ 1 本の時系列で見る（フィルターを替えても架台の追尾は続いているため）。
    /// 位置の基準は最初に基準になったフレーム。
    /// </summary>
    private FrameAnalysis? _driftReference;
    private readonly List<(DateTime T, double Dx, double Dy)> _track = new();

    public FrameEvaluator(CheckThresholds? thresholds = null) => Thresholds = thresholds ?? new CheckThresholds();

    public CheckThresholds Thresholds { get; }

    public FrameAnalysis? ReferenceOf(string group) => _groups.TryGetValue(group, out var g) ? g.Reference : null;

    /// <summary>基準フレームを指定し直す（そのグループの直近の記録もリセットする）。</summary>
    public void SetReference(FrameAnalysis a)
    {
        var g = Group(a.Capture.FilterGroup);
        var old = g.Reference;
        g.Reference = a;
        g.Recent.Clear();
        g.Recent.Add(a);
        // 位置の基準がこのグループの古い基準だったら、一緒に替える
        if (_driftReference == null || ReferenceEquals(_driftReference, old))
        {
            _driftReference = a;
            _track.Clear();
            _track.Add((a.Capture.ObservationTimeUtc, 0, 0));
        }
    }

    /// <summary>
    /// ピントを合わせ直したあと（オートフォーカスなど）に呼ぶ。基準はそのまま残し、
    /// 次の数枚（ReferenceWarmupFrames）で星像が 1 割以上良いフレームが来たら基準を入れ替える。
    /// 直近の記録はピントが変わる前のものなので捨てる。
    /// </summary>
    public void RestartReferenceWarmup()
    {
        foreach (var g in _groups.Values)
        {
            g.FramesSeen = 0;
            g.Recent.Clear();
            if (g.Reference != null) g.Recent.Add(g.Reference);
        }
    }

    private GroupState Group(string key)
    {
        if (!_groups.TryGetValue(key, out var g)) _groups[key] = g = new GroupState();
        return g;
    }

    /// <summary>判定し、正常なら基準（直近の正常フレーム）に取り込む。総合スコアも付ける。</summary>
    public EvaluationResult Evaluate(FrameAnalysis a)
    {
        var r = EvaluateCore(a);
        return r with { Score = FrameScore.Compute(a, r, Thresholds.Score) };
    }

    private EvaluationResult EvaluateCore(FrameAnalysis a)
    {
        var t = Thresholds;
        var key = a.Capture.FilterGroup;
        var g = Group(key);

        // 時間が空いたら基準を選び直す
        var now = a.Capture.ObservationTimeUtc;
        bool restarted = false;
        if (g.Reference != null && g.LastTime is { } lastT && t.ResetGapMinutes > 0 && (now - lastT).TotalMinutes >= t.ResetGapMinutes)
        {
            if (ReferenceEquals(_driftReference, g.Reference)) { _driftReference = null; _track.Clear(); }
            g.Reference = null;
            g.Recent.Clear();
            g.FramesSeen = 0;
            restarted = true;
        }
        g.LastTime = now;

        if (g.Reference == null)
        {
            if (a.MeasuredCount >= t.MinStarsForReference)
            {
                SetReference(a);
                var refReasons = new List<string> { "基準フレーム" };
                if (restarted) refReasons.Add($"撮影の再開（{t.ResetGapMinutes:0} 分以上の空き）で基準を選び直した");
                var refLevel = CheckLevel.Normal;
                if (ReferenceLooksTrailed(a))
                {
                    refLevel = CheckLevel.Caution;
                    refReasons.Add($"基準フレームの星が流れている（伸び {a.Elongation:F2}、向き {a.MeanAngleDeg:F0}°）。基準を選び直すことを推奨");
                }
                foreach (var (lv0, why0) in LineReasons(a)) { if (lv0 > refLevel) refLevel = lv0; refReasons.Add(why0); }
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
            foreach (var (lv1, why1) in LineReasons(a)) { if (lv1 > lv) lv = lv1; why.Add(why1); }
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
        // 基準自体が流れているときは、FWHM（長径と短径の相乗平均）が流れのぶん大きくなり比較が甘くなるので、
        // 短径どうし（ピント・シーイングの差）で比べる
        bool fwhmByMinor = false;
        if (ReferenceLooksTrailed(refA) && a.FwhmMinorPx > 0 && refA.FwhmMinorPx > 0)
        {
            toRef[Fwhm] = CorrectedFwhm(a, a.FwhmMinorPx) / CorrectedFwhm(refA, refA.FwhmMinorPx);
            fwhmByMinor = true;
        }
        var pos = Locate(a, refA);
        // 対応した星どうしの明るさの比があれば、透明度はそちらで見る（明るい星の上位の比より正確）
        if (!double.IsNaN(pos.MatchedFluxRatio)) toRef[Flux] = pos.MatchedFluxRatio;
        var recent = new Dictionary<string, double>
        {
            [Fwhm] = Robust.Median(g.Recent.Select(x => CorrectedFwhm(x))),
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
            bool byMinor = fwhmByMinor && fw == toRef.GetValueOrDefault(Fwhm, double.NaN);
            var notes = new List<string>();
            if (byMinor) notes.Add("基準が流れているため短径で比較");
            if (AirmassOf(a) is not null && t.FwhmAirmassExponent > 0) notes.Add("高度の補正後");
            Raise(Level(fw, t.FwhmCaution, t.FwhmWarning, true),
                  $"星像が太い（FWHM {fw:F2} 倍{(notes.Count > 0 ? "、" + string.Join("、", notes) : "")}）");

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

        // ── 二重像（ガイドの跳び）──
        var dbl = a.DoubleImage;
        if (dbl.Detected && t.DoubleImageWarning)
            Raise(CheckLevel.Warning, $"星が二重になっている（ガイドの跳び、間隔 {dbl.SeparationPx:F1} px、向き {dbl.AngleDeg:F0}°）");

        // ── 位置（ずれ・重なり・ドリフト・跳び・回転）──
        if (a.MeasuredCount >= t.MinStarsForReference && refA.MeasuredCount >= t.MinStarsForReference && !pos.Matched)
            Raise(CheckLevel.Warning, "星の並びが基準と合わない（視野が大きく外れた・雲・別の対象）");
        if (pos.Matched)
        {
            Raise(Level(pos.Overlap, t.OverlapCaution, t.OverlapWarning, false), $"基準と重なる範囲が減った（{pos.Overlap:P0}、ずれ {pos.ShiftPx:F0} px）");
            if (!double.IsNaN(pos.DriftRatePxPerMin))
                Raise(Level(pos.DriftRatePxPerMin, t.DriftRateCaution, t.DriftRateWarning, true), $"位置が流れ続けている（ドリフト {pos.DriftRatePxPerMin:F1} px/分）");
            double rot = Math.Abs(pos.MeridianFlipped ? Math.IEEERemainder(pos.RotationDeg - 180, 360) : Math.IEEERemainder(pos.RotationDeg, 360));
            Raise(Level(rot, t.RotationCautionDeg, t.RotationWarningDeg, true), $"視野が回転している（{rot:F2}°、極軸のずれ・経緯台の視野回転）");
            if (JumpLimit() is { } lim && pos.StepPx > lim)
                Raise(CheckLevel.Caution, $"位置が大きく跳んだ（前のフレームから {pos.StepPx:F0} px）");
            if (pos.MeridianFlipped) reasons.Add("子午線反転後");
        }

        // ── 線状の写り込み ──
        foreach (var (lv, why) in LineReasons(a)) Raise(lv, why);

        // ── 撮影条件の不一致 ──
        foreach (var (lv, why) in CaptureMismatches(a, refA)) Raise(lv, why);

        if (pos.Matched && !double.IsNaN(pos.DriftDxPx)) _track.Add((a.Capture.ObservationTimeUtc, pos.DriftDxPx, pos.DriftDyPx));
        while (_track.Count > 200) _track.RemoveAt(0);

        if (level == CheckLevel.Normal)
        {
            g.Recent.Add(a);
            while (g.Recent.Count > t.BaselineWindow) g.Recent.RemoveAt(0);
        }

        return new EvaluationResult
        {
            Level = level, Reasons = reasons, FilterGroup = key, IsReference = false, ReferenceFile = refA.FilePath,
            RatioToReference = toRef, RatioToRecent = toRecent, Position = pos,
        };
    }

    /// <summary>線状の写り込み（人工衛星・飛行機・流星）の判定。種類ごとにまとめる。</summary>
    private IEnumerable<(CheckLevel, string)> LineReasons(FrameAnalysis a)
    {
        var t = Thresholds;
        foreach (var grp in a.Lines.GroupBy(l => l.Kind))
        {
            var lv = grp.Key switch
            {
                LineKind.Airplane => t.AirplaneLevel,
                LineKind.Satellite => t.SatelliteLevel,
                LineKind.Meteor => t.MeteorLevel,
                _ => t.UnknownLineLevel,
            };
            var first = grp.OrderByDescending(l => l.LengthPx).First();
            string count = grp.Count() > 1 ? $" {grp.Count()} 本" : "";
            yield return (lv, grp.Key == LineKind.Meteor
                ? $"流星の可能性{count}（長さ {first.LengthPx:F0} px）"
                : $"{first.KindText}が写っている{count}（長さ {first.LengthPx:F0} px）");
        }
    }

    /// <summary>グループの基準と、位置の基準（全グループ共通）に対して星を対応づける。</summary>
    private PositionInfo Locate(FrameAnalysis a, FrameAnalysis refA)
    {
        var m = StarMatcher.Match(refA.Stars, a.Stars);
        if (!m.Success) return new PositionInfo { Matched = false };
        int bin = a.BinFactor;
        double cx = a.AnalysisWidth / 2.0, cy = a.AnalysisHeight / 2.0;
        var (dx, dy) = m.Transform.CenterShift(cx, cy);
        double rot = m.Transform.RotationDeg;
        bool flipped = !string.IsNullOrEmpty(a.Capture.PierSide) && !string.IsNullOrEmpty(refA.Capture.PierSide)
            ? !string.Equals(a.Capture.PierSide, refA.Capture.PierSide, StringComparison.OrdinalIgnoreCase)
            : Math.Abs(Math.IEEERemainder(rot - 180, 360)) < 20;

        var ratios = m.Pairs.Where(p => p.Ref.Snr > 20 && p.Cur.Snr > 5).Select(p => p.Cur.Flux / p.Ref.Flux).ToList();
        double fluxRatio = ratios.Count >= 5 ? Robust.Median(ratios) : double.NaN;

        // 位置の基準（全グループ共通）に対するずれ
        double ddx = dx * bin, ddy = dy * bin;
        if (_driftReference != null && !ReferenceEquals(_driftReference, refA))
        {
            var md = StarMatcher.Match(_driftReference.Stars, a.Stars);
            if (md.Success)
            {
                var (x, y) = md.Transform.CenterShift(_driftReference.AnalysisWidth / 2.0, _driftReference.AnalysisHeight / 2.0);
                ddx = x * _driftReference.BinFactor; ddy = y * _driftReference.BinFactor;
            }
            else { ddx = double.NaN; ddy = double.NaN; }
        }

        double step = double.NaN;
        if (_track.Count > 0 && !double.IsNaN(ddx))
        {
            var last = _track[^1];
            step = Math.Sqrt((ddx - last.Dx) * (ddx - last.Dx) + (ddy - last.Dy) * (ddy - last.Dy));
        }

        return new PositionInfo
        {
            Matched = true,
            MatchedStars = m.MatchedCount,
            DxPx = dx * bin,
            DyPx = dy * bin,
            RotationDeg = rot,
            MeridianFlipped = flipped,
            Overlap = Overlap(m.Transform, a.AnalysisWidth, a.AnalysisHeight),
            MatchedFluxRatio = fluxRatio,
            DriftDxPx = ddx,
            DriftDyPx = ddy,
            DriftRatePxPerMin = double.IsNaN(ddx) ? double.NaN : DriftRate(a.Capture.ObservationTimeUtc, ddx, ddy),
            StepPx = step,
            Transform = m.Transform,
        };
    }

    /// <summary>基準の画面のうち、このフレームの画面に入る割合（格子の点で数える）。</summary>
    private static double Overlap(SimilarityTransform t, int w, int h)
    {
        const int n = 24;
        int inside = 0;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var (x, y) = t.Apply((i + 0.5) * w / n, (j + 0.5) * h / n);
                if (x >= 0 && y >= 0 && x < w && y < h) inside++;
            }
        return (double)inside / (n * n);
    }

    /// <summary>
    /// 直近のずれの傾向（直線の当てはめ）から、ずれの進む速さを求める（画素/分）。
    /// ディザリングのばらつきは傾向の周りの散らばりになるので、速さには入らない。
    /// </summary>
    private double DriftRate(DateTime t, double dx, double dy)
    {
        var from = t.AddMinutes(-Thresholds.DriftWindowMinutes);
        var pts = _track.Where(p => p.T >= from && !double.IsNaN(p.Dx)).Append((T: t, Dx: dx, Dy: dy)).ToList();
        if (pts.Count < Thresholds.DriftMinFrames) return double.NaN;
        double span = (pts[^1].T - pts[0].T).TotalMinutes;
        if (span < 5) return double.NaN;
        double tm = pts.Average(p => (p.T - pts[0].T).TotalMinutes);
        double sxx = 0, sx = 0, sy = 0;
        foreach (var p in pts)
        {
            double u = (p.T - pts[0].T).TotalMinutes - tm;
            sxx += u * u; sx += u * p.Dx; sy += u * p.Dy;
        }
        if (sxx <= 0) return double.NaN;
        return Math.Sqrt((sx / sxx) * (sx / sxx) + (sy / sxx) * (sy / sxx));
    }

    /// <summary>跳びとみなす移動量（最近の移動量の中央値 × 倍数、最小値あり）。</summary>
    private double? JumpLimit()
    {
        if (_track.Count < 1) return null;
        var steps = new List<double>();
        for (int i = Math.Max(1, _track.Count - 10); i < _track.Count; i++)
        {
            var (_, x0, y0) = _track[i - 1];
            var (_, x1, y1) = _track[i];
            steps.Add(Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)));
        }
        double typical = steps.Count > 0 ? Robust.Median(steps) : 0;
        return Math.Max(Thresholds.JumpMinPx, typical * Thresholds.JumpFactor);
    }

    /// <summary>撮影条件が基準と違うか（ダーク・フラットとの組み合わせミスを防ぐ）。</summary>
    private IEnumerable<(CheckLevel, string)> CaptureMismatches(FrameAnalysis a, FrameAnalysis r)
    {
        var c = a.Capture; var rc = r.Capture;
        static bool Diff(double? x, double? y) => x is { } p && y is { } q && Math.Abs(p - q) > 1e-6;
        // 一眼レフのバルブ撮影（外部のタイマー）では露出時間が 1 秒ほどばらつくので、1.5 秒か 2% までは同じとみなす
        static bool ExpDiff(double? x, double? y) => x is { } p && y is { } q && Math.Abs(p - q) > Math.Max(1e-6, Math.Min(1.5, 0.02 * Math.Max(p, q)));
        if (ExpDiff(c.ExposureSec, rc.ExposureSec)) yield return (CheckLevel.Warning, $"露出時間が基準と違う（{c.ExposureSec:0.##} s ／ 基準 {rc.ExposureSec:0.##} s）");
        if (Diff(c.Gain, rc.Gain)) yield return (CheckLevel.Warning, $"ゲインが基準と違う（{c.Gain:0.##} ／ 基準 {rc.Gain:0.##}）");
        if (Diff(c.Offset, rc.Offset)) yield return (CheckLevel.Warning, $"オフセットが基準と違う（{c.Offset:0.##} ／ 基準 {rc.Offset:0.##}）");
        if (c.BinX != rc.BinX || c.BinY != rc.BinY) yield return (CheckLevel.Warning, $"ビニングが基準と違う（{c.BinX}×{c.BinY} ／ 基準 {rc.BinX}×{rc.BinY}）");
        if (c.Width is { } w && rc.Width is { } rw && (w != rw || c.Height != rc.Height)) yield return (CheckLevel.Warning, $"画像サイズが基準と違う（{w}×{c.Height} ／ 基準 {rw}×{rc.Height}）");
        if (!string.IsNullOrEmpty(c.ReadoutMode) && !string.IsNullOrEmpty(rc.ReadoutMode) && c.ReadoutMode != rc.ReadoutMode)
            yield return (CheckLevel.Warning, $"読み出しモードが基準と違う（{c.ReadoutMode} ／ 基準 {rc.ReadoutMode}）");
        if (c.SensorTempC is { } tc && rc.SensorTempC is { } rt && Math.Abs(tc - rt) > Thresholds.SensorTempToleranceC)
            yield return (CheckLevel.Caution, $"センサー温度が基準と {tc - rt:+0.0;-0.0}℃ 違う（{tc:0.0}℃）");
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
    public double CorrectedFwhm(FrameAnalysis a) => CorrectedFwhm(a, a.FwhmPx);

    /// <summary>FWHM（または短径）をエアマスで補正した値。</summary>
    public double CorrectedFwhm(FrameAnalysis a, double fwhmPx)
        => AirmassOf(a) is { } x && Thresholds.FwhmAirmassExponent > 0 ? fwhmPx / Math.Pow(x, Thresholds.FwhmAirmassExponent) : fwhmPx;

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
