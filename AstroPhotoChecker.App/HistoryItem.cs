using System.IO;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>判定履歴の1行。</summary>
public sealed partial class HistoryItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>除外フォルダへ移したか。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool isRejected;

    /// <summary>プレートソルブの結果（解いたフレームだけ）。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private AstroPhotoChecker.Astrometry.SolveResult? solve;

    /// <summary>今の基準フレームか（基準を切り替えると変わる）。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(LevelText), nameof(ToolTip))]
    private bool isCurrentReference;

    public HistoryItem(FrameAnalysis a, EvaluationResult r)
    {
        Analysis = a;
        Evaluation = r;
    }

    /// <summary>N.I.N.A から受け取った値（情報欄に出す）。</summary>
    public IReadOnlyDictionary<string, double?>? NinaMetrics { get; init; }

    public FrameAnalysis Analysis { get; }
    public EvaluationResult Evaluation { get; }

    public string Path => Analysis.FilePath;
    /// <summary>配信画面に出すのはファイル名だけ（フォルダのパスやユーザー名を出さない）。</summary>
    public string FileName => System.IO.Path.GetFileName(Analysis.FilePath);
    /// <summary>撮影時刻（JST）。</summary>
    public DateTime LocalTime => Jst.FromUtc(Analysis.Capture.ObservationTimeUtc);
    public string TimeText => LocalTime.ToString("HH:mm:ss");
    public CheckLevel Level => Evaluation.Level;
    public bool IsReference => Evaluation.IsReference;

    // 「基準」と出すのは今の基準だけ（前に基準だったフレームは判定どおりに出す）
    public string LevelText => IsCurrentReference
        ? (Level == CheckLevel.Normal ? "基準" : "基準!")
        : Level switch { CheckLevel.Warning => "警告", CheckLevel.Caution => "注意", _ => "正常" };

    public string Reasons => string.Join(" / ", Evaluation.Reasons.Where(r => r != "基準フレーム"));

    public string Summary
    {
        get
        {
            var a = Analysis;
            var fwhm = a.FwhmArcsec is { } s ? $"{s:F1}\"" : $"{a.FwhmPx:F1}px";
            var score = double.IsNaN(Evaluation.Score) ? "" : $"  スコア {Evaluation.Score:F0}";
            return $"FWHM {fwhm}  星 {a.StarCount}  伸び {a.Elongation:F2}{score}";
        }
    }

    /// <summary>一覧に出す1行（理由があれば理由、無ければ指標）。</summary>
    public string Line => Reasons.Length > 0 ? Reasons : Summary;

    /// <summary>マウスを乗せたときの全文。</summary>
    public string ToolTip => $"{FileName}\n{LocalTime:yyyy-MM-dd HH:mm:ss} JST  {Evaluation.FilterGroup}  {LevelText}{(IsCurrentReference ? "（今の基準）" : "")}\n{Summary}\n{Reasons}".TrimEnd();
}
