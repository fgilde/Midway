using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Midway.Client;

namespace Midway.Tests;

public class ProxyTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ReverseListenerRecordsRequestAndResponse()
    {
        await using var app = new MidwayApp();
        var front = await app.ReverseToCaptureAsync();
        using var http = new HttpClient { BaseAddress = front };

        var response = await http.PostAsync("/orders?x=1", new StringContent("{\"n\":1}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var exchange = await app.Client.WaitForExchangeAsync("listener:api POST /orders", Wait);
        Assert.Equal(200, exchange.Status);
        Assert.Equal("{\"n\":1}", exchange.Request!.Body!.Text);
        Assert.Equal("{\"ok\":true}", exchange.Response!.Body!.Text);
        Assert.Equal("?x=1", exchange.Query);
        await app.Client.AssertNoFailuresAsync();
    }

    [Fact]
    public async Task CaptureListenerAnswersOnTheUiPortWithoutSignIn()
    {
        // an API key turns sign-in on: /api needs it, the capture path does not
        await using var app = new MidwayApp(new()
        {
            ["MIDWAY_API_KEY"] = "k3y",
            ["Midway__Routes__hooks__Mode"] = "capture",
            ["Midway__Routes__hooks__Port"] = "0",
            ["Midway__Routes__hooks__Bind"] = "127.0.0.1",
        });

        var response = await app.Http.PostAsync("/capture/hooks/webhooks?x=1", new StringContent("{\"hello\":\"world\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Http.PostAsync("/capture/nothing/x", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Http.GetAsync("/api/exchanges")).StatusCode);

        using var keyed = app.CreateHttp();
        keyed.DefaultRequestHeaders.Add("X-Midway-Key", "k3y");
        var exchange = await new MidwayClient(keyed).WaitForExchangeAsync("listener:hooks POST", Wait);
        Assert.Equal("{\"hello\":\"world\"}", exchange.Request!.Body!.Text);
        Assert.Equal("?x=1", exchange.Query);
    }

    [Fact]
    public async Task RulesMockRewriteAndFail()
    {
        await using var app = new MidwayApp();
        var front = await app.ReverseToCaptureAsync();
        using var http = new HttpClient { BaseAddress = front };

        await using (await app.Client.MockJsonAsync("GET /mocked", new { mocked = true }, 201))
        {
            var mocked = await http.GetAsync("/mocked");
            Assert.Equal(HttpStatusCode.Created, mocked.StatusCode);
            Assert.Contains("\"mocked\":true", await mocked.Content.ReadAsStringAsync());
        }

        await using (await app.Client.UseRuleAsync(Rule.Matching("path:/hdr").SetHeader("X-Added", "yes").SetStatus(418)))
        {
            var teapot = await http.GetAsync("/hdr");
            Assert.Equal((HttpStatusCode)418, teapot.StatusCode);
            var upstream = await app.Client.WaitForExchangeAsync("listener:upstream path:/hdr", Wait);
            Assert.Contains(upstream.Request!.Headers, h => h[0] == "X-Added" && h[1] == "yes");
        }

        await using (await app.Client.FailAsync("path:/down", 503))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/down")).StatusCode);
        }

        // After disposal the rules are gone.
        Assert.Empty(await app.Client.GetRulesAsync());
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/mocked")).StatusCode);
    }

    [Fact]
    public async Task ResponseBodyEditsApply()
    {
        await using var app = new MidwayApp();
        var front = await app.ReverseToCaptureAsync("{\"price\":10,\"name\":\"x\"}");
        using var http = new HttpClient { BaseAddress = front };
        await using var _ = await app.Client.UseRuleAsync(Rule.Matching("path:/p").SetJson("$.price", "99", Phases.Response));

        var body = await http.GetStringAsync("/p");
        Assert.Contains("\"price\":99", body);
    }

    [Fact]
    public async Task BreakpointPausesAndResumesWithEdits()
    {
        await using var app = new MidwayApp();
        var front = await app.ReverseToCaptureAsync();
        using var http = new HttpClient { BaseAddress = front };
        await using var _ = await app.Client.BreakAsync("path:/pause", BreakOn.Response);

        var call = http.GetAsync("/pause");
        var paused = await app.Client.WaitForPausedAsync("path:/pause", Wait);
        Assert.Equal(ExchangeStates.PausedResponse, paused.State);
        await app.Client.ResumeAsync(paused.Id, new ResumeRequest { Response = new ResponseEdit { Status = 202, Body = "edited" } });

        var response = await call;
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("edited", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ForwardProxyDecryptsHttpsWithItsCa()
    {
        await using var app = new MidwayApp();
        var forward = await app.Client.AddListenerAsync(new Listener { Name = "fwd", Mode = ListenerModes.Forward, Port = 0, Bind = "127.0.0.1" });
        var caPem = await app.Http.GetStringAsync("/api/ca.crt");
        using var ca = X509Certificate2.CreateFromPem(caPem);

        // An https upstream: a Midway capture listener can't speak TLS, so the handler accepts Midway's certificate
        // (signed by its CA) and the target is a real host when reachable. Without network, the test still proves the
        // CONNECT/MITM handshake against a local plain listener by expecting a recorded exchange.
        using var handler = new HttpClientHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{forward.Port}"),
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return cert is not null && chain.Build(cert);
            },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

        try
        {
            await http.GetAsync("https://example.com/");
        }
        catch (HttpRequestException)
        {
            // offline: the upstream fails, but the decrypted request is still recorded
        }

        var exchange = await app.Client.WaitForExchangeAsync("host:example.com kind:http", Wait);
        Assert.Equal("https", exchange.Scheme);
        Assert.NotNull(exchange.Tls);
        Assert.Equal("example.com", exchange.Tls!.Sni);
    }

    [Fact]
    public async Task WebSocketFramesAreRelayedAndRecorded()
    {
        await using var app = new MidwayApp();
        await using var echo = await EchoServer.StartAsync();
        var front = await app.Client.AddReverseListenerAsync("ws", echo.Url);

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{front.Port}/chat"), CancellationToken.None);
        await socket.SendAsync("hello"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[100];
        var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal("hello", Encoding.UTF8.GetString(buffer, 0, received.Count));
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);

        var exchange = await app.Client.WaitForExchangeAsync("kind:websocket", Wait);
        Assert.Contains(exchange.FrameList!, f => f.Direction == "up" && f.Text == "hello");
        Assert.Contains(exchange.FrameList!, f => f.Direction == "down" && f.Text == "hello");
    }

    [Fact]
    public async Task ListenerOnATakenPortIsRefusedAndNotKept()
    {
        await using var app = new MidwayApp();
        var first = await app.Client.AddListenerAsync(new Listener { Name = "a", Mode = ListenerModes.Capture, Port = 0, Bind = "127.0.0.1" });
        var response = await app.Http.PostAsJsonAsync("/api/listeners", new { name = "b", mode = "capture", port = first.Port, bind = "127.0.0.1" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Single(await app.Client.GetListenersAsync());
    }

    [Fact]
    public async Task HarExportImportRoundTrips()
    {
        await using var app = new MidwayApp();
        var front = await app.ReverseToCaptureAsync();
        using var http = new HttpClient { BaseAddress = front };
        await http.GetAsync("/har-me");
        await app.Client.WaitForExchangeAsync("listener:api path:/har-me", Wait);

        var har = await app.Client.ExportHarAsync("listener:api");
        await app.Client.ClearAsync();
        var import = await app.Http.PostAsync("/api/exchanges/import", new StringContent(har, Encoding.UTF8, "application/json"));
        import.EnsureSuccessStatusCode();

        var imported = await app.Client.GetExchangesAsync("listener:import path:/har-me");
        Assert.Single(imported);
        Assert.Equal(200, imported[0].Status);
    }

    [Fact]
    public async Task ComposeSendsThroughTheRules()
    {
        await using var app = new MidwayApp();
        await app.ReverseToCaptureAsync();
        await using var _ = await app.Client.MockAsync("path:/composed", 299, "from rule");

        var id = await app.Client.ComposeAsync(new ComposeRequest { Listener = "api", Method = "GET", Url = "/composed" });
        var exchange = await app.Client.WaitForExchangeAsync(e => e.Id == id && ExchangeStates.IsFinal(e.State), Wait);
        Assert.Equal(299, exchange.Status);
    }
}

/// <summary>A tiny websocket echo server.</summary>
internal sealed class EchoServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private EchoServer(WebApplication app, string url)
    {
        _app = app;
        Url = url;
    }

    public string Url { get; }

    public static async Task<EchoServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.UseWebSockets();
        app.Run(async ctx =>
        {
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[4096];
            while (true)
            {
                var r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    return;
                }

                await ws.SendAsync(buffer.AsMemory(0, r.Count), r.MessageType, r.EndOfMessage, CancellationToken.None);
            }
        });
        await app.StartAsync();
        return new EchoServer(app, app.Urls.First());
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
