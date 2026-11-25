using System.Text.Json;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>
/// 観測地の設定（settings/site.json）。個人情報なので Git には入れない（.gitignore 済み）。
/// 見本は config-examples/site.example.json。
/// </summary>
public sealed class SiteSettings
{
    public string Name { get; set; } = "";
    public double LatitudeDeg { get; set; }
    public double LongitudeDeg { get; set; }
    public double? ElevationM { get; set; }
    /// <summary>true ならヘッダーの観測地（SITELAT/SITELONG）を設定より優先する。</summary>
    public bool PreferHeaderSite { get; set; }

    public static SiteSettings? Load(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<SiteSettings>(File.ReadAllText(path),
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    }

    /// <summary>設定とヘッダーから、使う観測地を決める。</summary>
    public static SiteLocation? Resolve(SiteSettings? settings, CaptureInfo info)
    {
        var fromSettings = settings == null ? null : new SiteLocation(settings.LatitudeDeg, settings.LongitudeDeg, settings.ElevationM, "settings");
        if (settings?.PreferHeaderSite == true) return info.HeaderSite ?? fromSettings;
        return fromSettings ?? info.HeaderSite;
    }
}
