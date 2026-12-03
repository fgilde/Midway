using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using Midway.Client;
using Midway.Server.Infrastructure;
using Midway.Server.Store;

namespace Midway.Server.Proxy;

/// <summary>Relays a websocket between client and upstream and records its frames.</summary>
public sealed class WebSocketRelay(ExchangeStore store)
{
    private const int MaxFrames = 2000;
    private const int MaxFrameBytes = 64 * 1024;

    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Upgrade", "Sec-WebSocket-Key", "Sec-WebSocket-Version", "Sec-WebSocket-Extensions",
        "Sec-WebSocket-Protocol", "Content-Length", "Transfer-Encoding", "Keep-Alive", "Proxy-Connection",
    };

    public async Task RelayAsync(HttpContext ctx, ExchangeRecord rec, bool ignoreCertificates)
    {
        rec.Uri = new UriBuilder(rec.Uri) { Scheme = rec.Uri.Scheme == "https" ? "wss" : "ws" }.Uri;
        store.Add(rec);

        using var upstream = new ClientWebSocket();
        foreach (var protocol in ctx.WebSockets.WebSocketRequestedProtocols) upstream.Options.AddSubProtocol(protocol);
        foreach (var (name, value) in rec.RequestHeaders)
        {
            if (Skip.Contains(name) || HopByHop.Is(name)) continue;
            try
            {
                upstream.Options.SetRequestHeader(name, value);
            }
            catch (ArgumentException)
            {
                // a header ClientWebSocket manages itself
            }
        }

        if (ignoreCertificates) upstream.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;

        try
        {
            await upstream.ConnectAsync(rec.Uri, ctx.RequestAborted);
        }
        catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException)
        {
            Finish(rec, ExchangeStates.Failed, $"{rec.Uri.GetLeftPart(UriPartial.Authority)}: {e.Message}");
            ctx.Response.StatusCode = 502;
            return;
        }

        using var client = await ctx.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol);
        lock (rec.Sync)
        {
            rec.Status = 101;
            rec.Reason = "Switching Protocols";
            rec.UpstreamStart = rec.UpstreamHeaders = DateTimeOffset.UtcNow;
            if (upstream.SubProtocol is { } chosen) rec.ResponseHeaders = [new("Sec-WebSocket-Protocol", chosen)];
        }

        store.Changed(rec);

        using var done = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        var publisher = Stopwatch.StartNew();
        var up = PumpAsync(client, upstream, "up", rec, publisher, done.Token);
        var down = PumpAsync(upstream, client, "down", rec, publisher, done.Token);
        // One side closing starts the close handshake; give the other direction a moment to carry the reply.
        await Task.WhenAny(up, down);
        await Task.WhenAny(Task.WhenAll(up, down), Task.Delay(TimeSpan.FromSeconds(5)));
        await done.CancelAsync();
        try
        {
            await Task.WhenAll(up, down);
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException)
        {
        }

        Finish(rec, ExchangeStates.Completed, null);
    }

    private async Task PumpAsync(WebSocket from, WebSocket to, string direction, ExchangeRecord rec, Stopwatch publisher, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            var result = await from.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Record(rec, direction, "close", [], $"{(int?)from.CloseStatus} {from.CloseStatusDescription}".Trim());
                if (to.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await to.CloseOutputAsync(from.CloseStatus ?? WebSocketCloseStatus.NormalClosure, from.CloseStatusDescription, CancellationToken.None);
                return;
            }

            await to.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, ct);
            if (message.Length < MaxFrameBytes) message.Write(buffer, 0, (int)Math.Min(result.Count, MaxFrameBytes - message.Length));
            if (!result.EndOfMessage) continue;

            var bytes = message.ToArray();
            message.SetLength(0);
            Record(rec, direction, result.MessageType == WebSocketMessageType.Text ? "text" : "binary", bytes, null);
            if (publisher.ElapsedMilliseconds > 250)
            {
                publisher.Restart();
                store.Changed(rec);
            }
        }
    }

    private static void Record(ExchangeRecord rec, string direction, string type, byte[] payload, string? closeText)
    {
        lock (rec.Sync)
        {
            rec.FrameCount++;
            if (rec.Frames.Count >= MaxFrames) rec.Frames.RemoveAt(0);
            rec.Frames.Add(new Frame
            {
                Time = DateTimeOffset.UtcNow,
                Direction = direction,
                Type = type,
                Size = payload.Length,
                Text = type == "text" ? Encoding.UTF8.GetString(payload) : closeText,
                Base64 = type == "binary" ? Convert.ToBase64String(payload) : null,
            });
        }
    }

    private void Finish(ExchangeRecord rec, string state, string? error)
    {
        lock (rec.Sync)
        {
            rec.State = state;
            rec.Error = error;
            rec.Completed = DateTimeOffset.UtcNow;
        }

        store.Changed(rec);
    }
}
