using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace AstroPhotoChecker.Cli;

/// <summary>
/// N.I.N.A の Advanced API への接続を確かめる（読むだけ。撮影には何もしない）。
/// 版・画像の履歴・ガイドの情報を取り、WebSocket のイベントを指定の秒数だけそのまま表示する。
/// </summary>
internal static class NinaProbe
{
    public static async Task<int> RunAsync(string host, int port, int seconds, string? outPath)
    {
        var log = new StringBuilder();
        void W(string s) { Console.WriteLine(s); log.AppendLine(s); }
        string baseUrl = $"http://{host}:{port}/v2/api";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        W($"== N.I.N.A Advanced API の確認  {DateTime.Now:yyyy-MM-dd HH:mm:ss}（この PC の時刻）");
        W($"接続先 {baseUrl}");
        bool ok = true;
        foreach (var (name, path) in new[]
        {
            ("プラグインの版", "/version"),
            ("N.I.N.A の版", "/version/nina"),
            ("画像の数（ライト）", "/image-history?count=true&imageType=LIGHT"),
            ("最後の画像", "/image-history?index=-1"),
            ("ガイド", "/equipment/guider/info"),
            ("シーケンスの状態（先頭）", "/sequence/state"),
        })
        {
            try
            {
                var text = await http.GetStringAsync(baseUrl + path);
                W($"-- {name}  GET {path}");
                W(Shorten(Pretty(text), name.StartsWith("シーケンス") ? 1500 : 4000));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                W($"-- {name}  GET {path}  失敗: {e.Message}");
                if (path == "/version") { ok = false; break; }
            }
        }

        if (ok && seconds > 0)
        {
            var wsUrl = new Uri($"ws://{host}:{port}/v2/socket");
            W($"== WebSocket {wsUrl} のイベントを {seconds} 秒表示します（この間に N.I.N.A で 1 枚撮ってください。Ctrl+C で終了）");
            using var ws = new ClientWebSocket();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            try
            {
                await ws.ConnectAsync(wsUrl, cts.Token);
                W("接続しました");
                var buf = new byte[64 * 1024];
                while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(buf, cts.Token);
                        ms.Write(buf, 0, r.Count);
                    } while (!r.EndOfMessage);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    W($"-- {DateTime.Now:HH:mm:ss} イベント");
                    W(Shorten(Pretty(Encoding.UTF8.GetString(ms.ToArray())), 4000));
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException e) { W($"WebSocket 失敗: {e.Message}"); }
            W("== 終了");
        }

        if (outPath != null)
        {
            File.WriteAllText(outPath, log.ToString(), new UTF8Encoding(true));
            Console.WriteLine($"書き出し: {outPath}");
        }
        return ok ? 0 : 1;
    }

    private static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException) { return json; }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + $"\n…（{s.Length - max} 文字を省略）";
}
