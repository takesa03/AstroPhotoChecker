using System.Text.Json;

namespace AstroPhotoChecker.Core.Capture;

/// <summary>機種ごとに決まっているセンサーの情報。</summary>
/// <param name="WidthMm">センサーの横の大きさ（mm）。</param>
/// <param name="HeightMm">センサーの縦の大きさ（mm）。</param>
/// <param name="PitchUm">画素ピッチ（µm）。</param>
public sealed record CameraSensor(string Model, double WidthMm, double HeightMm, double PitchUm, string? Pixels);

/// <summary>
/// 機種ごとのセンサー情報の表（<c>camera_sensors.json</c>）。
/// 画素スケール（"/px）は画素ピッチと望遠鏡の焦点距離で決まるので、ここには持たない。
/// </summary>
public sealed class CameraSensors
{
    private readonly Dictionary<string, CameraSensor> _byModel = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<CameraSensor> All => _byModel.Values;

    public static CameraSensors BuiltIn { get; } = LoadBuiltIn();

    /// <summary>機種名で探す。完全に一致しなければ、メーカー名を除いた機種名（末尾）の一致でも探す。</summary>
    public CameraSensor? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var m = model.Trim();
        if (_byModel.TryGetValue(m, out var s)) return s;
        return _byModel.Values.FirstOrDefault(c => c.Model.EndsWith(" " + m, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>組み込みの表に、設定フォルダのファイル（あれば）を重ねた表。</summary>
    public static CameraSensors Load(string? overridePath)
    {
        var t = new CameraSensors();
        foreach (var s in BuiltIn.All) t._byModel[s.Model] = s;
        if (overridePath != null && File.Exists(overridePath)) t.Add(File.ReadAllText(overridePath));
        return t;
    }

    private static CameraSensors LoadBuiltIn()
    {
        using var st = typeof(CameraSensors).Assembly.GetManifestResourceStream("AstroPhotoChecker.Core.camera_sensors.json")
            ?? throw new InvalidOperationException("camera_sensors.json が埋め込まれていない");
        var t = new CameraSensors();
        t.Add(new StreamReader(st).ReadToEnd());
        return t;
    }

    internal void Add(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!doc.RootElement.TryGetProperty("cameras", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var e in arr.EnumerateArray())
        {
            string? model = e.TryGetProperty("model", out var m) ? m.GetString() : null;
            if (string.IsNullOrWhiteSpace(model)) continue;
            double D(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            string? px = e.TryGetProperty("pixels", out var p) ? p.GetString() : null;
            _byModel[model.Trim()] = new CameraSensor(model.Trim(), D("widthMm"), D("heightMm"), D("pitchUm"), px);
        }
    }
}
