using System.Globalization;
using AstroPhotoChecker.Core.Capture;
using Sdcb.LibRaw;

namespace AstroPhotoChecker.Core.Imaging;

/// <summary>
/// 一眼レフ・ミラーレスの RAW（CR2・CR3・NEF・ARW・RAF・ORF・RW2・DNG・PEF）の読み込み（LibRaw）。
/// </summary>
/// <remarks>
/// - 半分の大きさ（2×2 画素を 1 画素にまとめる）の線形なカラー画像にする。ベイヤーのスーパーピクセルと同じ考え方で、
///   色ずれがなく速い。X-Trans（富士フイルム）も LibRaw が同じように半分の大きさにする。
///   解析では 1 画素をセンサーの 2 画素として扱う（<see cref="ImageData.PixelBinning"/>）。
/// - ガンマ 1（線形）・自動の明るさ調整なし・カメラのホワイトバランス・カメラの色のまま（変換行列を掛けない）。
/// - 撮影情報は StellaShot の .metadata.json を優先し、無ければ EXIF から作る。
///   EXIF の撮影者名・GPS の位置は個人情報なので使わない。
/// </remarks>
public static class RawLoader
{
    public static readonly string[] Extensions = [".cr2", ".cr3", ".crw", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".raf", ".orf", ".rw2", ".dng", ".pef", ".rwl", ".3fr", ".iiq"];

    /// <summary>機種ごとのセンサー情報の表（設定フォルダのファイルで差し替えられる）。</summary>
    public static CameraSensors Sensors { get; set; } = CameraSensors.BuiltIn;

    public static bool IsRaw(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static (ImageData Image, FitsHeader Header) Read(byte[] bytes, string path)
    {
        using var ctx = RawContext.FromBuffer(bytes);
        ctx.Unpack();
        var header = MakeHeader(ctx, path);
        ctx.DcrawProcess(c =>
        {
            c.HalfSize = true;
            c.Gamma = [1, 1, 0, 0, 0, 0];   // 線形
            c.NoAutoBright = true;
            c.OutputBps = 16;
            c.UseCameraWb = true;
            c.UseCameraMatrix = false;
            c.OutputColor = 0;              // カメラの色のまま
            c.UserFlip = 0;                 // 回転しない（センサーの向きのまま）
        });
        using var img = ctx.MakeDcrawMemoryImage();
        int w = img.Width, h = img.Height, ch = img.Channels;
        var data = img.AsSpan<ushort>();
        var planes = new float[3][];
        for (int c = 0; c < 3; c++) planes[c] = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * ch;
            planes[0][i] = data[o];
            planes[1][i] = data[o + Math.Min(1, ch - 1)];
            planes[2][i] = data[o + Math.Min(2, ch - 1)];
        }
        var image = new ImageData(w, h, planes, 65535f) { PixelBinning = 2 };
        return (image, header);
    }

    /// <summary>最後まで書き込まれているか（LibRaw で展開できるか）。</summary>
    public static bool IsComplete(string path)
    {
        try
        {
            using var ctx = RawContext.FromBuffer(SourceFile.ReadAllBytes(path));
            ctx.Unpack();
            return true;
        }
        catch (Exception e) when (e is LibRawException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>ヘッダーだけ（一覧の作成用）。StellaShot の情報があれば RAW 本体は読まない。</summary>
    public static FitsHeader ReadHeader(string path)
    {
        var ss = StellaShotMetadata.Read(path);
        if (ss != null) return ss;
        using var ctx = RawContext.FromBuffer(SourceFile.ReadAllBytes(path));
        return MakeHeader(ctx, path);
    }

    private static FitsHeader MakeHeader(RawContext ctx, string path)
    {
        var inv = CultureInfo.InvariantCulture;
        int width = ctx.Width, height = ctx.Height;
        var ip = ctx.ImageParams;
        var op = ctx.ImageOtherParams;
        string model = $"{ip.NormalizedMake} {ip.NormalizedModel}".Trim();

        // StellaShot の情報を先に入れる（同じキーは先のものが使われる）
        var h = StellaShotMetadata.Read(path, width) ?? new FitsHeader();
        void S(string k, string? v) { if (!string.IsNullOrWhiteSpace(v) && !h.Contains(k)) h.Add(new HeaderCard(k, v, null, true)); }
        void N(string k, double v) { if (!h.Contains(k)) h.Add(new HeaderCard(k, v.ToString("R", inv), null, false)); }

        N("NAXIS1", width);
        N("NAXIS2", height);
        S("CAMERA", model);
        S("INSTRUME", model);
        if (op.IsoSpeed > 0) N("ISOSPEED", op.IsoSpeed);
        if (op.Shutter > 0) N("EXPTIME", Math.Round(op.Shutter, 4));
        // EXIF のレンズの焦点距離は使わない（望遠鏡に付けると電子接点が無く、レンズの情報が取れないため。
        // 焦点距離は StellaShot の情報か、プレートソルブの実効焦点距離を使う）
        // 機種ごとに決まっているセンサーの大きさと画素ピッチ（camera_sensors.json）。
        // 機種の値を優先する（StellaShot の画素サイズはセンサーの幅 ÷ 画素数の概算）
        if (Sensors.Find(model) is { } sensor)
        {
            void Fix(string k, double v) { if (v > 0) h.Set(new HeaderCard(k, v.ToString("R", inv), null, false)); }
            Fix("XPIXSZ", sensor.PitchUm);
            Fix("YPIXSZ", sensor.PitchUm);
            Fix("SENSORW", sensor.WidthMm);
            Fix("SENSORH", sensor.HeightMm);
        }
        // EXIF の時刻（LibRaw がカメラの現地時刻をこの PC のタイムゾーンで UTC の秒にしたもの）。
        // StellaShot の時刻があればそちらを使う。カメラの時計がずれていることがあるので（参考：α7S が 2013 年）、
        // ファイルの更新日時と 1 日以上離れていたら使わない（撮影時刻はファイルの更新日時になる）
        if (op.Timestamp > 0 && !h.Contains("DATE-OBS"))
        {
            var utc = DateTimeOffset.FromUnixTimeSeconds(op.Timestamp).UtcDateTime;
            var mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : utc;
            if (Math.Abs((utc - mtime).TotalDays) < 1) S("DATE-OBS", utc.ToString("yyyy-MM-ddTHH:mm:ss", inv));
        }
        // カラーカメラ（RAW は半分の大きさのカラー画像にしているので、ベイヤー配列としては扱わない）
        S("COLORCAM", "T");
        S("SWCREATE", string.IsNullOrWhiteSpace(ip.Software) ? model : ip.Software.Trim());
        S("IMAGETYP", "LIGHT");
        S("ROWORDER", "TOP-DOWN");
        return h;
    }
}
