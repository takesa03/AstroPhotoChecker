namespace AstroPhotoChecker.Core.Imaging;

/// <summary>ベイヤー配列の判定と、オフセット・上下反転による並びの補正。</summary>
public static class BayerInfo
{
    public static BayerPattern Parse(string? s) => s?.Trim().ToUpperInvariant() switch
    {
        "RGGB" => BayerPattern.RGGB,
        "BGGR" => BayerPattern.BGGR,
        "GRBG" => BayerPattern.GRBG,
        "GBRG" => BayerPattern.GBRG,
        _ => BayerPattern.None,
    };

    /// <summary>
    /// ヘッダー（BAYERPAT、XBAYROFF/YBAYROFF）から、「上の行から並べた画像」の左上での配列を求める。
    /// </summary>
    /// <param name="flippedFromBottomUp">ROWORDER='BOTTOM-UP' のデータを上下反転して読み込んだ場合 true。</param>
    public static BayerPattern FromHeader(FitsHeader h, int height, bool flippedFromBottomUp)
    {
        var p = Parse(h.GetString("BAYERPAT") ?? h.GetString("COLORTYP") ?? h.GetString("CFA-PAT"));
        if (p == BayerPattern.None) return p;
        if (((h.GetInt("XBAYROFF") ?? 0) & 1) == 1) p = SwapColumns(p);
        if (((h.GetInt("YBAYROFF") ?? 0) & 1) == 1) p = SwapRows(p);
        // 反転後の1行目は元の最終行。最終行の偶奇で並びが入れ替わる
        if (flippedFromBottomUp && ((height - 1) & 1) == 1) p = SwapRows(p);
        return p;
    }

    public static BayerPattern SwapColumns(BayerPattern p) => p switch
    {
        BayerPattern.RGGB => BayerPattern.GRBG,
        BayerPattern.GRBG => BayerPattern.RGGB,
        BayerPattern.BGGR => BayerPattern.GBRG,
        BayerPattern.GBRG => BayerPattern.BGGR,
        _ => p,
    };

    public static BayerPattern SwapRows(BayerPattern p) => p switch
    {
        BayerPattern.RGGB => BayerPattern.GBRG,
        BayerPattern.GBRG => BayerPattern.RGGB,
        BayerPattern.BGGR => BayerPattern.GRBG,
        BayerPattern.GRBG => BayerPattern.BGGR,
        _ => p,
    };

    /// <summary>2×2 の各位置（0:左上 1:右上 2:左下 3:右下）の色（0:R 1:G 2:B）。</summary>
    public static int[] ColorIndexes(BayerPattern p) => p switch
    {
        BayerPattern.RGGB => [0, 1, 1, 2],
        BayerPattern.BGGR => [2, 1, 1, 0],
        BayerPattern.GRBG => [1, 0, 2, 1],
        BayerPattern.GBRG => [1, 2, 0, 1],
        _ => throw new ArgumentException("ベイヤー配列ではない", nameof(p)),
    };
}
