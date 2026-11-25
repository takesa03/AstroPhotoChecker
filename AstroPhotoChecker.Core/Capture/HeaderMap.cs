using System.Text.Json;
using System.Text.Json.Serialization;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>
/// 撮影ソフトごとのヘッダー項目の対応表（<c>header_map.json</c>）。
/// 論理的な項目名（"ExposureSec" など）から、探すキーワードの候補を引く。
/// </summary>
public sealed class HeaderMap
{
    public sealed class Profile
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("match")] public List<string> Match { get; set; } = new();
        [JsonPropertyName("keys")] public Dictionary<string, List<string>> Keys { get; set; } = new();
    }

    [JsonPropertyName("default")] public Dictionary<string, List<string>> Default { get; set; } = new();
    [JsonPropertyName("profiles")] public List<Profile> Profiles { get; set; } = new();

    private static readonly Lazy<HeaderMap> s_builtIn = new(LoadBuiltIn);

    /// <summary>アプリに同梱している既定の対応表。</summary>
    public static HeaderMap BuiltIn => s_builtIn.Value;

    public static HeaderMap Parse(string json)
        => JsonSerializer.Deserialize<HeaderMap>(json, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
           ?? throw new InvalidDataException("header_map.json を読めない");

    /// <summary>
    /// 設定フォルダの対応表があれば、既定の対応表に重ねて使う（同じ項目は上書き、プロファイルは先頭に追加）。
    /// </summary>
    public static HeaderMap LoadWithOverride(string? overridePath)
    {
        if (string.IsNullOrEmpty(overridePath) || !File.Exists(overridePath)) return BuiltIn;
        var user = Parse(File.ReadAllText(overridePath));
        var merged = new HeaderMap
        {
            Default = new Dictionary<string, List<string>>(BuiltIn.Default),
            Profiles = user.Profiles.Concat(BuiltIn.Profiles).ToList(),
        };
        foreach (var (k, v) in user.Default) merged.Default[k] = v;
        return merged;
    }

    private static HeaderMap LoadBuiltIn()
    {
        using var s = typeof(HeaderMap).Assembly.GetManifestResourceStream("AstroPhotoChecker.Core.header_map.json")
            ?? throw new InvalidOperationException("header_map.json が埋め込まれていない");
        using var r = new StreamReader(s);
        return Parse(r.ReadToEnd());
    }

    /// <summary>ヘッダーから撮影ソフト名を推定する（SWCREATE、XISF の CreatorApplication など）。</summary>
    public string? DetectSoftware(FitsHeader h)
    {
        foreach (var key in Default.GetValueOrDefault("Software") ?? new())
            if (h.GetString(key) is { Length: > 0 } s) return s;
        if (h.Properties.TryGetValue("XISF:CreatorApplication", out var app)) return app;
        return null;
    }

    public Profile? SelectProfile(string? software)
        => software == null ? null
           : Profiles.FirstOrDefault(p => p.Match.Any(m => software.Contains(m, StringComparison.OrdinalIgnoreCase)));

    /// <summary>項目の候補（プロファイルの候補 → 既定の候補）。</summary>
    public IEnumerable<string> Candidates(string item, Profile? profile)
    {
        if (profile != null && profile.Keys.TryGetValue(item, out var pk))
            foreach (var k in pk) yield return k;
        if (Default.TryGetValue(item, out var dk))
            foreach (var k in dk) yield return k;
    }
}
