using AstroPhotoChecker.Core.Analysis;

namespace AstroPhotoChecker.Core.Checks;

/// <summary>判定の理由の分類（退避するときのサブフォルダ名にも使う）。</summary>
public static class ReasonCategory
{
    public const string Guiding = "guiding";       // 流れ・二重像・乱れ
    public const string Focus = "focus";           // 星像が太い
    public const string Sky = "sky";               // 雲・透明度・背景
    public const string Airplane = "airplane";
    public const string Satellite = "satellite";
    public const string Meteor = "meteor";
    public const string Line = "line";             // 種類の分からない線
    public const string Position = "position";     // ずれ・ドリフト・回転・跳び・対応づけの失敗
    public const string Capture = "capture";       // 撮影条件の不一致
    public const string LowScore = "lowscore";     // セッションの中で相対的にスコアが低い
    public const string Other = "other";

    /// <summary>理由の文から分類を決める（判定の文言と対応させてある）。</summary>
    public static string Of(string reason)
    {
        if (reason.Contains("二重") || reason.Contains("流れている") || reason.Contains("乱れ")) return Guiding;
        if (reason.Contains("星像が太い")) return Focus;
        if (reason.Contains("星の数") || reason.Contains("暗くなった") || reason.Contains("背景") || reason.Contains("写っていない")) return Sky;
        if (reason.Contains("飛行機")) return Airplane;
        if (reason.Contains("人工衛星")) return Satellite;
        if (reason.Contains("流星")) return Meteor;
        if (reason.Contains("線状")) return Line;
        if (reason.Contains("重なる") || reason.Contains("ドリフト") || reason.Contains("回転") || reason.Contains("跳んだ") || reason.Contains("並びが基準")) return Position;
        if (reason.Contains("基準と違う") || reason.Contains("温度")) return Capture;
        return Other;
    }

    /// <summary>日本語の表示名。</summary>
    public static string Display(string category) => category switch
    {
        Guiding => "ガイド",
        Focus => "ピント・シーイング",
        Sky => "雲・空の状態",
        Airplane => "飛行機",
        Satellite => "人工衛星",
        Meteor => "流星",
        Line => "線状の写り込み",
        Position => "位置",
        Capture => "撮影条件",
        LowScore => "スコアが低い",
        _ => "その他",
    };
}

/// <summary>総合スコアの重み（指数）と減点。</summary>
public sealed record ScoreWeights
{
    public double Fwhm { get; init; } = 2.0;
    public double Elongation { get; init; } = 2.0;
    public double StarCount { get; init; } = 1.0;
    public double Transparency { get; init; } = 1.0;
    public double Background { get; init; } = 0.5;
    /// <summary>二重像・飛行機・人工衛星があるときに掛ける値。</summary>
    public double DoubleImageFactor { get; init; } = 0.3;
    public double AirplaneFactor { get; init; } = 0.5;
    public double SatelliteFactor { get; init; } = 0.9;
}

/// <summary>
/// 総合スコア（0〜100、基準フレームが 100）。基準に対する比を掛け合わせる
/// （PixInsight の SubframeSelector の重み付けに近い考え方）。良くなった方向（FWHM が細い等）は 1 で頭打ち。
/// </summary>
public static class FrameScore
{
    public static double Compute(FrameAnalysis a, EvaluationResult r, ScoreWeights? weights = null)
    {
        var w = weights ?? new ScoreWeights();
        double score = 100;
        if (!r.IsReference)
        {
            double R(string k) => r.RatioToReference.TryGetValue(k, out var v) && !double.IsNaN(v) && v > 0 ? v : 1;
            score *= Math.Pow(Math.Min(1, 1 / R(FrameEvaluator.Fwhm)), w.Fwhm);
            score *= Math.Pow(Math.Min(1, 1 / R(FrameEvaluator.Elongation)), w.Elongation);
            score *= Math.Pow(Math.Min(1, R(FrameEvaluator.StarCount)), w.StarCount);
            score *= Math.Pow(Math.Min(1, R(FrameEvaluator.Flux)), w.Transparency);
            score *= Math.Pow(Math.Min(1, 1 / R(FrameEvaluator.Background)), w.Background);
            if (r.Position is { Matched: true } p && !double.IsNaN(p.Overlap)) score *= p.Overlap;
            if (r.Position is { Matched: false }) score *= 0.2;
        }
        if (a.MeasuredCount == 0) score = 0;
        if (a.DoubleImage.Detected) score *= w.DoubleImageFactor;
        if (a.Lines.Any(l => l.Kind == LineKind.Airplane)) score *= w.AirplaneFactor;
        if (a.Lines.Any(l => l.Kind == LineKind.Satellite)) score *= w.SatelliteFactor;
        return Math.Round(Math.Clamp(score, 0, 100), 1);
    }
}
