namespace AstroPhotoChecker.Core.Imaging;

/// <summary>
/// ベイヤー配列。左上 2×2 画素の並び（行優先）で表す。
/// </summary>
public enum BayerPattern
{
    None,
    RGGB,
    BGGR,
    GRBG,
    GBRG,
}

/// <summary>
/// 読み込んだ画像の画素データ（メモリ上のコピー）。元ファイルとは切り離されており、
/// ここを書き換えても元ファイルには影響しない。
/// </summary>
/// <remarks>
/// 画素値は元の数値の範囲のまま float で持つ（16bit なら 0〜65535）。
/// <see cref="WhiteLevel"/> が飽和の値（表示の 1.0 に当たる値）。
/// 平面（チャンネル）ごとに行優先・上の行から順（<see cref="Planes"/>[c][y * Width + x]）。
/// </remarks>
public sealed class ImageData
{
    public ImageData(int width, int height, float[][] planes, float whiteLevel, BayerPattern bayer = BayerPattern.None)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (planes.Length is not (1 or 3)) throw new ArgumentException("チャンネル数は1か3のみ対応", nameof(planes));
        foreach (var p in planes)
            if (p.Length != width * height) throw new ArgumentException("平面のサイズが一致しない", nameof(planes));
        if (bayer != BayerPattern.None && planes.Length != 1)
            throw new ArgumentException("ベイヤー配列はモノクロ（1チャンネル）の生データにだけ指定できる", nameof(bayer));

        Width = width;
        Height = height;
        Planes = planes;
        WhiteLevel = whiteLevel > 0 ? whiteLevel : 1f;
        Bayer = bayer;
    }

    public int Width { get; }
    public int Height { get; }
    public float[][] Planes { get; }
    public int Channels => Planes.Length;

    /// <summary>飽和の値（16bit なら 65535、正規化された浮動小数点なら 1）。</summary>
    public float WhiteLevel { get; }

    /// <summary>カラーカメラの生データ（デベイヤー前）なら配列の種類。</summary>
    public BayerPattern Bayer { get; }

    /// <summary>
    /// 1 画素がセンサーの何画素分か（RAW を半分の大きさで読んだら 2）。ベイヤーの生データは 1（解析でスーパーピクセルにする）。
    /// </summary>
    public int PixelBinning { get; init; } = 1;

    public bool IsBayer => Bayer != BayerPattern.None;
    public bool IsColor => Channels == 3;

    public float this[int c, int x, int y] => Planes[c][y * Width + x];
}
