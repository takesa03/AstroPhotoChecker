using System.Net;
using System.Net.Sockets;
using System.Text;
using AstroPhotoChecker.Core.Nina;

namespace AstroPhotoChecker.Tests;

/// <summary>N.I.N.A の Advanced API（v2）のイベントの読み取り。例は観測所の N.I.N.A 3.2・プラグイン 2.2.15.4 で受け取ったもの。</summary>
public class NinaTests
{
    private const string ImageSaveJson = """
        {"Response":{"Event":"IMAGE-SAVE","ImageStatistics":{"ExposureTime":1.0,"ImageType":"SNAPSHOT","Filter":"L","RmsText":"Tot: 0.00 (0.00\")",
        "Temperature":"NaN","CameraName":"N.I.N.A. Simulator Camera","TargetName":"Snapshot","Gain":1000,"Offset":100,
        "Date":"2026-11-29T01:44:18.8578621+09:00","TelescopeName":"D60","FocalLength":280.0,"StDev":99.8,"Mean":4999.7,"Median":5000.0,
        "Min":4564.0,"Max":5448.0,"Stars":0,"HFR":0.0,"HFRStDev":0.0,"IsBayered":false,
        "Filename":"2026-11-29_01-44-17_N.I.N.A. Simulator Camera_Gain1000_1.00s_L_dC_0000.fits"}},
        "Error":"","StatusCode":200,"Success":true,"Type":"Socket"}
        """;

    [Fact]
    public void ImageSave_IsParsed()
    {
        var e = NinaEvents.Parse(ImageSaveJson, DateTime.UtcNow);
        Assert.NotNull(e);
        Assert.Equal(NinaEvents.ImageSave, e!.Name);
        var img = e.Image!;
        Assert.Equal("2026-11-29_01-44-17_N.I.N.A. Simulator Camera_Gain1000_1.00s_L_dC_0000.fits", img.FileName);
        Assert.Equal("SNAPSHOT", img.ImageType);
        Assert.False(img.IsLight);
        Assert.Equal(1.0, img.ExposureSec);
        Assert.Null(img.TemperatureC);   // "NaN"
        Assert.Null(img.Hfr);            // 0 は計測なし
        Assert.Null(img.RmsTotalPx);     // ガイドしていない
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 1, 44, 18, TimeSpan.FromHours(9)), img.Date!.Value.AddTicks(-(img.Date.Value.Ticks % TimeSpan.TicksPerSecond)));
    }

    [Fact]
    public void SimpleEvents_AreParsed_AndDescribed()
    {
        var e = NinaEvents.Parse("""{"Response":{"Event":"GUIDER-DITHER"},"Error":"","StatusCode":200,"Success":true,"Type":"Socket"}""", DateTime.UtcNow);
        Assert.Equal("ディザー", NinaEvents.Describe(e!.Name));
        Assert.True(e.IsNotable);
        Assert.False(NinaEvents.Parse("""{"Response":{"Event":"FILTERWHEEL-DISCONNECTED"}}""", DateTime.UtcNow)!.IsNotable);
        Assert.Null(NinaEvents.Parse("not json", DateTime.UtcNow));
        Assert.Null(NinaEvents.Parse("""{"Response":"x"}""", DateTime.UtcNow));
    }

    [Theory]
    [InlineData("Tot: 0.45 (0.62\")", 0.45, 0.62)]
    [InlineData("Tot: 1.2", 1.2, null)]
    public void RmsText_IsParsed(string text, double px, double? arc)
    {
        var (p, a) = NinaEvents.ParseRms(text);
        Assert.Equal(px, p);
        Assert.Equal(arc, a);
    }

    [Fact]
    public void EventLog_FindsEventsDuringExposure()
    {
        var t0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var log = new NinaEventLog();
        log.Add(new NinaEvent(NinaEvents.GuiderDither, t0.AddSeconds(-60)));   // 前のフレームの後
        log.Add(new NinaEvent(NinaEvents.AfterFlip, t0.AddSeconds(30)));       // 露出中
        log.Add(NinaEvents.Parse(ImageSaveJson.Replace("SNAPSHOT", "LIGHT").Replace("\"HFR\":0.0", "\"HFR\":2.5").Replace("Tot: 0.00 (0.00", "Tot: 0.40 (0.55"), t0.AddSeconds(181))!);
        var during = log.During(t0, 180);
        Assert.Single(during);
        Assert.Equal(NinaEvents.AfterFlip, during[0].Name);
        var m = log.MetricsFor(@"X:\capture\2026-11-29_01-44-17_N.I.N.A. Simulator Camera_Gain1000_1.00s_L_dC_0000.fits", t0, 180);
        Assert.Equal(2.5, m["nina.hfrPx"]);
        Assert.Equal(0.55, m["nina.rmsTotalArcsec"]);
        Assert.Equal(1, m["nina.flip"]);
        Assert.Equal(0, m["nina.dither"]);
    }

    [Fact]
    public async Task Client_ReceivesEvents_FromWebSocketServer()
    {
        int port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var server = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            var ws = (await ctx.AcceptWebSocketAsync(null)).WebSocket;
            foreach (var msg in new[] { """{"Response":{"Event":"GUIDER-DITHER"}}""", ImageSaveJson })
                await ws.SendAsync(Encoding.UTF8.GetBytes(msg), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
            await Task.Delay(500);
            try { await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", default); }
            catch (System.Net.WebSockets.WebSocketException) { }
        });

        var got = new List<NinaEvent>();
        var connected = new List<bool>();
        var done = new TaskCompletionSource();
        using var client = new NinaClient("localhost", port) { RetryInterval = TimeSpan.FromSeconds(30) };
        client.ConnectionChanged += (ok, _) => { lock (connected) connected.Add(ok); };
        client.EventReceived += e => { lock (got) { got.Add(e); if (got.Count == 2) done.TrySetResult(); } };
        client.Start();
        await Task.WhenAny(done.Task, Task.Delay(10000));
        await server;
        client.Stop();

        Assert.Equal(2, got.Count);
        Assert.Equal(NinaEvents.GuiderDither, got[0].Name);
        Assert.NotNull(got[1].Image);
        Assert.Contains(true, connected);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }
}
