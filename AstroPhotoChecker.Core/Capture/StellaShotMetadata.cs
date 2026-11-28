using System.Globalization;
using System.Text.Json;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>
/// StellaShot の撮影情報（画像と同じ名前の &lt;名前&gt;.metadata.json）。一眼レフ・ミラーレスの RAW には
/// 天体撮影向けの情報がほとんど入らないので、これを撮影情報として使う。
/// </summary>
/// <remarks>
/// 例：center.RA / center.Dec（度）・center.object_id（"deepskyobject.M31"）・center.roll（度）、
/// context.created_at（"2023-09-13T21:16:45+0900"）・context.exposure.value（秒）・context.iso・context.frame（"Light" など）、
/// equipment.focal_length（mm）・equipment.image_sensor.width / height（mm）・model。
/// </remarks>
public static class StellaShotMetadata
{
    public static string SidecarPath(string imagePath)
        => Path.Combine(Path.GetDirectoryName(imagePath) ?? "", Path.GetFileNameWithoutExtension(imagePath) + ".metadata.json");

    /// <summary>撮影情報のファイルがあれば、FITS のヘッダーの形に直して返す（無ければ null）。</summary>
    /// <param name="imageWidth">画像の横の画素数（画素サイズを求めるため。分からなければ 0）。</param>
    public static FitsHeader? Read(string imagePath, int imageWidth = 0)
    {
        var path = SidecarPath(imagePath);
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return ToHeader(doc.RootElement, imageWidth);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 画像のヘッダーに、撮影情報のファイル（あれば）の項目のうちヘッダーに無いものを足す。
    /// StellaShot の FITS には焦点距離・座標・フレームの種類が無いので、ここから補う。
    /// </summary>
    public static FitsHeader MergeInto(FitsHeader h, string imagePath)
    {
        var ss = Read(imagePath, h.GetInt("NAXIS1") ?? 0);
        if (ss == null) return h;
        foreach (var c in ss.Cards)
            if (!h.Contains(c.Key)) h.Add(c);
        return h;
    }

    /// <summary>"2023-09-13T21:16:45+0900" のような時刻（時差にコロンが無い）を読む。</summary>
    internal static DateTimeOffset? ParseCreated(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(s, @"([+-])(\d{2})(\d{2})$");
        if (m.Success) s = s[..m.Index] + $"{m.Groups[1].Value}{m.Groups[2].Value}:{m.Groups[3].Value}";
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    internal static FitsHeader ToHeader(JsonElement root, int imageWidth)
    {
        var inv = CultureInfo.InvariantCulture;
        var h = new FitsHeader();
        void S(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) h.Add(new HeaderCard(k, v, null, true)); }
        void N(string k, double? v) { if (v is { } d && !double.IsNaN(d)) h.Add(new HeaderCard(k, d.ToString("R", inv), null, false)); }
        static JsonElement? Get(JsonElement e, params string[] path)
        {
            foreach (var p in path)
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next)) return null;
                e = next;
            }
            return e;
        }
        static double? Num(JsonElement? e) => e is { } v ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        } : null;
        static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

        S("SWCREATE", "StellaShot");
        S("IMAGETYP", Str(Get(root, "context", "frame")) is { } f ? f.ToUpperInvariant() : null);
        N("EXPTIME", Num(Get(root, "context", "exposure", "value")));
        N("ISOSPEED", Num(Get(root, "context", "iso")));
        // 冷却していない一眼レフでは 0 が入っているので、目標温度も 0 なら記録しない
        var temp = Num(Get(root, "context", "sensor_temperature"));
        var target = Num(Get(root, "context", "sensor_target_temperature"));
        if (!(temp == 0 && (target ?? 0) == 0)) { N("CCD-TEMP", temp); N("SET-TEMP", target); }

        // created_at は保存した時刻（露出の終わり）。FITS の UT と比べて露出時間ぶん後だった（SV405CC、150 秒）ので、
        // 露出時間を引いて露出の開始にする
        if (ParseCreated(Str(Get(root, "context", "created_at"))) is { } saved)
        {
            var dto = saved.AddSeconds(-(Num(Get(root, "context", "exposure", "value")) ?? 0));
            S("DATE-OBS", dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", inv));
            S("DATE-LOC", dto.DateTime.ToString("yyyy-MM-ddTHH:mm:ss", inv));
        }

        N("RA", Num(Get(root, "center", "RA")));
        N("DEC", Num(Get(root, "center", "Dec")));
        N("OBJCTROT", Num(Get(root, "center", "roll")));
        if (Str(Get(root, "center", "object_id")) is { } oid)
            S("OBJECT", oid.Contains('.') ? oid[(oid.LastIndexOf('.') + 1)..] : oid);

        var fl = Num(Get(root, "equipment", "focal_length"));
        if (fl is > 1) N("FOCALLEN", fl);
        var sensorW = Num(Get(root, "equipment", "image_sensor", "width"));
        N("SENSORW", sensorW);
        N("SENSORH", Num(Get(root, "equipment", "image_sensor", "height")));
        if (sensorW is > 0 && imageWidth > 0) N("XPIXSZ", Math.Round(sensorW.Value * 1000 / imageWidth, 2));
        S("INSTRUME", Str(Get(root, "equipment", "image_sensor", "model")));
        N("FILTER-NO", Num(Get(root, "context", "filter_no")));
        return h;
    }
}
