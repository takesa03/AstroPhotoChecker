using System.Net.WebSockets;
using System.Text;

namespace AstroPhotoChecker.Core.Nina;

/// <summary>
/// N.I.N.A の Advanced API（v2）の WebSocket につないでイベントを受け取る（読むだけ。撮影には何もしない）。
/// 切れたら一定の間隔でつなぎ直す。
/// </summary>
public sealed class NinaClient : IDisposable
{
    private readonly Uri _uri;
    private CancellationTokenSource? _cts;

    public NinaClient(string host, int port = 1888)
    {
        _uri = new Uri($"ws://{host.Trim()}:{port}/v2/socket");
    }

    public Uri Uri => _uri;
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(15);
    public bool IsConnected { get; private set; }

    public event Action<NinaEvent>? EventReceived;
    /// <summary>つながった・切れた（true/false と説明）。</summary>
    public event Action<bool, string>? ConnectionChanged;

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => LoopAsync(token), token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            string reason;
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(10));
                    await ws.ConnectAsync(_uri, connectCts.Token);
                }
                SetConnected(true, "N.I.N.A に接続しました");
                await ReceiveAsync(ws, token);
                reason = "N.I.N.A との接続が切れました";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or System.Net.Http.HttpRequestException)
            {
                reason = $"N.I.N.A に接続できません（{e.Message}）";
            }
            SetConnected(false, $"{reason}。{RetryInterval.TotalSeconds:0} 秒後につなぎ直します");
            try { await Task.Delay(RetryInterval, token); }
            catch (OperationCanceledException) { break; }
        }
        SetConnected(false, "N.I.N.A との接続を終了しました");
    }

    private async Task ReceiveAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buf = new byte[64 * 1024];
        while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, token);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    // 閉じる挨拶に答えてから終える
                    try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); }
                    catch (WebSocketException) { }
                    return;
                }
                ms.Write(buf, 0, r.Count);
            } while (!r.EndOfMessage);
            if (NinaEvents.Parse(Encoding.UTF8.GetString(ms.ToArray()), DateTime.UtcNow) is { } ev)
                EventReceived?.Invoke(ev);
        }
    }

    private bool _reported;

    private void SetConnected(bool ok, string message)
    {
        // 状態が変わったときと最初の 1 回だけ知らせる（つながらない間に何度も出さない）
        bool notify = ok != IsConnected || !_reported;
        IsConnected = ok;
        _reported = true;
        if (notify) ConnectionChanged?.Invoke(ok, message);
    }
}
