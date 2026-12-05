using System.Text.RegularExpressions;

namespace AstroPhotoChecker.Core.Charts;

/// <summary>グラフの色分けに使うフィルターの種類（並びはグラフの凡例の順）。</summary>
public enum FilterKind
{
    L, R, G, B, Ha, OIII, SII, DualBand, QuadBand, Unfiltered, Other,
}

/// <summary>ヘッダーの FILTER の名前から、フィルターの種類を判別する（書き方の揺れを許す）。</summary>
public static class FilterNames
{
    /// <summary>
    /// 例: "Ha"・"H-alpha 7nm"・"Ha_3nm" → Ha、"OIII 6.5nm"・"O3" → OIII、"SII" → SII、
    /// "DBP"・"L-eXtreme"・"L-Enhance"・"Dual Band" → DualBand、"QBP"・"Quad Band" → QuadBand。
    /// 判別できない名前は Other。
    /// </summary>
    public static FilterKind Classify(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return FilterKind.Unfiltered;
        var u = name.Trim().ToUpperInvariant();
        var c = Regex.Replace(u, "[^A-Z0-9]", "");   // 記号・空白を除いた形（"L-eXtreme" → "LEXTREME"）

        switch (c)
        {
            case "L" or "LUM" or "LUMINANCE" or "CLEAR" or "CLR": return FilterKind.L;
            case "R" or "RED": return FilterKind.R;
            case "G" or "GREEN": return FilterKind.G;
            case "B" or "BLUE": return FilterKind.B;
            case "OSC" or "NOFILTER" or "NONE": return FilterKind.Unfiltered;
        }

        // デュアル／クワッドバンド（光害カット）は先に見る（"L-eXtreme" を L と取り違えないため）
        if (c.StartsWith("DBP") || c.Contains("DUALBAND") || c.Contains("DUALNB") || c.StartsWith("LEXTREME")
            || c.StartsWith("LENHANCE") || c.StartsWith("LULTIMATE") || c.StartsWith("ALPT") || c.StartsWith("NBZ"))
            return FilterKind.DualBand;
        if (c.StartsWith("QBP") || c.Contains("QUADBAND") || c.Contains("TRIBAND") || c.StartsWith("TBP"))
            return FilterKind.QuadBand;

        // ナローバンド（帯域幅などの後ろの数字・文字は無視）
        if (Regex.IsMatch(c, "^(HA|HALPHA|HALFA|HYDROGENALPHA|H)(\\d|NM|$)") || c.StartsWith("HALPHA") || c.StartsWith("HYDROGEN"))
            return FilterKind.Ha;
        if (Regex.IsMatch(c, "^(OIII|O3|OXYGEN)"))
            return FilterKind.OIII;
        if (Regex.IsMatch(c, "^(SII|S2|SULFUR|SULPHUR)"))
            return FilterKind.SII;

        // 単語の形（"Red filter" など）
        var words = Regex.Split(u, "[^A-Z0-9]+").Where(w => w.Length > 0).ToArray();
        if (words.Contains("LUMINANCE") || words.Contains("LUM")) return FilterKind.L;
        if (words.Contains("RED")) return FilterKind.R;
        if (words.Contains("GREEN")) return FilterKind.G;
        if (words.Contains("BLUE")) return FilterKind.B;
        return FilterKind.Other;
    }
}
