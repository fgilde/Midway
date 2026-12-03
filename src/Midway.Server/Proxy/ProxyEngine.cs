using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Midway.Client;
using Midway.Server.Infrastructure;
using Midway.Server.Listeners;
using Midway.Server.Rules;
using Midway.Server.Store;

namespace Midway.Server.Proxy;

/// <summary>
/// Takes a request through Midway: record it, run the request-phase rules, maybe pause, maybe mock,
/// send it upstream, run the response-phase rules, maybe pause again, answer, record the answer.
/// </summary>
public sealed class ProxyEngine : IDisposable
{
    public static readonly ActivitySource Source = new("Midway");

    private readonly ExchangeStore _store;
    private readonly RuleEngine _rules;
    private readonly PauseManager _pauses;
    private readonly SettingsStore _settings;
    private readonly WebSocketRelay _webSockets;
    private readonly HttpMessageInvoker _strict;
    private readonly HttpMessageInvoker _lenient;

    public ProxyEngine(ExchangeStore store, RuleEngine rules, PauseManager pauses, SettingsStore settings, WebSocketRelay webSockets)
    {
        _store = store;
        _rules = rules;
        _pauses = pauses;
        _settings = settings;
        _webSockets = webSockets;
        _strict = new HttpMessageInvoker(CreateHandler(ignoreCertificates: false));
        _lenient = new HttpMessageInvoker(CreateHandler(ignoreCertificates: true));
    }

    private static SocketsHttpHandler CreateHandler(bool ignoreCertificates)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            EnableMultipleHttp2Connections = true,
            ActivityHeadersPropagator = null, // Midway forwards the caller's trace headers itself (see BuildUpstreamRequest)
        };
        if (ignoreCertificates) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    // ---- entry from a listener ---------------------------------------------------------------

    public async Task HandleAsync(HttpContext ctx, ListenerRuntime listener)
    {
        var def = listener.Definition;
        var items = ctx.Features.Get<IConnectionItemsFeature>()?.Items;
        var target = ResolveTarget(ctx, def, items);
        if (target is null)
        {
            await WriteForwardHelpAsync(ctx, def);
            return;
        }

        var request = ctx.Request;
        var record = new ExchangeRecord
        {
            Listener = def.Id,
            ClientIp = ctx.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4().ToString() : ctx.Connection.RemoteIpAddress?.ToString(),
            ClientPort = ctx.Connection.RemotePort,
            Method = request.Method,
            OriginalUrl = OriginalUrl(ctx, items),
            Uri = target,
            HttpVersion = request.Protocol,
            RequestHeaders = request.Headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v ?? ""))).ToList(),
            Tls = items?.TryGetValue(ConnectHandler.TlsItem, out var tls) == true ? tls as TlsInfo : null,
        };
        record.TraceId = TraceIdOf(record);

        if (ctx.WebSockets.IsWebSocketRequest && def.Mode != ListenerModes.Capture)
        {
            record.Kind = ExchangeKinds.WebSocket;
            await _webSockets.RelayAsync(ctx, record, _settings.Current.IgnoreUpstreamCertificateErrors);
            return;
        }

        var (stored, rest) = await ReadBodyAsync(request.Body, _settings.Current.MaxBodyBytes, ctx.RequestAborted);
        record.SetRequestBody(stored, request.ContentLength ?? stored.Length, rest is not null);

        if (def.Mode == ListenerModes.Reverse) AddForwardedHeaders(ctx, record);

        await RunAsync(record, def, rest, new HttpContextSink(ctx), ctx.RequestAborted);
    }

    /// <summary>Sends a request that did not come from a client (compose, replay); returns once it is recorded.</summary>
    public async Task<long> StartAsync(Listener? listener, string method, Uri url, List<KeyValuePair<string, string>> headers, byte[] body)
    {
        var record = new ExchangeRecord
        {
            Listener = listener?.Id ?? "compose",
            ClientIp = "midway",
            Method = method.ToUpperInvariant(),
            OriginalUrl = url.AbsoluteUri,
            Uri = url,
            RequestHeaders = headers,
        };
        record.TraceId = TraceIdOf(record);
        record.SetRequestBody(body, body.Length, false);

        var def = listener ?? new Listener { Id = "compose", Mode = ListenerModes.Forward };
        var started = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(record, def, null, new NullSink(), CancellationToken.None, started);
            }
            catch (Exception e)
            {
                Fail(record, e.Message);
            }
            finally
            {
                started.TrySetResult();
            }
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return record.Id;
    }

    // ---- the pipeline ------------------------------------------------------------------------

    private async Task RunAsync(ExchangeRecord rec, Listener def, Stream? rest, IResponseSink sink, CancellationToken ct, TaskCompletionSource? added = null)
    {
        using var activity = Source.StartActivity($"midway {rec.Method}", ActivityKind.Internal);
        activity?.SetTag("midway.listener", def.Id);
        activity?.SetTag("url.full", rec.Url);

        _store.Add(rec);
        added?.TrySetResult();
        var settings = _settings.Current;
        var rules = _rules.Snapshot.Where(r => r.Rule.Enabled).ToList();
        var hit = new HashSet<CompiledRule>();

        try
        {
            // request phase
            var outcome = new PhaseOutcome { Pause = settings.BreakAll };
            lock (rec.Sync)
            {
                foreach (var rule in rules)
                {
                    if (!Matches(rule, rec)) continue;
                    Count(rule, rec, hit);
                    foreach (var action in rule.Rule.Actions)
                    {
                        if (action.Type == ActionTypes.Breakpoint)
                        {
                            if (action.On is null or BreakOn.Request or BreakOn.Both) outcome.Pause = true;
                        }
                        else if (rule.PhaseOf(action) == Phases.Request)
                        {
                            RuleActions.ApplyRequest(rec, rule, action, outcome, rest is not null);
                        }
                    }

                    if (rule.Rule.Stop) break;
                }
            }

            _store.Changed(rec);
            if (outcome.DelayMs > 0) await Task.Delay(outcome.DelayMs, ct);
            if (await FailAsync(rec, outcome, sink, ct)) return;

            if (outcome.Pause)
            {
                var decision = await _pauses.WaitAsync(rec, ExchangeStates.PausedRequest, settings.BreakpointTimeoutSeconds, ct);
                switch (decision.Action)
                {
                    case "abort":
                        Finish(rec, ExchangeStates.Aborted, "aborted at the breakpoint");
                        sink.Abort();
                        return;
                    case "mock":
                        outcome.Mock = ToMock(decision.Response);
                        outcome.MockRule = "breakpoint";
                        break;
                    default:
                        if (decision.Request is { } edit && ApplyEdit(rec, edit)) rest = null;
                        break;
                }
            }

            if (outcome.Mock is not null)
            {
                await AnswerAsync(rec, outcome.Mock, outcome.MockRule, sink, ExchangeStates.Mocked, ct);
                return;
            }

            if (def.Mode == ListenerModes.Capture)
            {
                var answer = def.Response ?? new CaptureResponse();
                await AnswerAsync(rec, new RuleAction { Status = answer.Status, Body = answer.Body, ContentType = answer.ContentType, Headers = answer.Headers },
                    null, sink, ExchangeStates.Completed, ct);
                return;
            }

            // upstream
            using var upstreamRequest = BuildUpstreamRequest(rec, rest);
            rec.UpstreamStart = DateTimeOffset.UtcNow;
            HttpResponseMessage response;
            try
            {
                var invoker = settings.IgnoreUpstreamCertificateErrors ? _lenient : _strict;
                response = await invoker.SendAsync(upstreamRequest, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
            {
                var message = Describe(e, rec.Uri);
                Fail(rec, message);
                activity?.SetStatus(ActivityStatusCode.Error, message);
                await sink.StartAsync(502, "Bad Gateway",
                    [new("Content-Type", "application/json"), new("X-Midway-Error", message)], null);
                await sink.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { error = message, midway = true }), ct);
                return;
            }

            using (response)
            {
                lock (rec.Sync)
                {
                    rec.UpstreamHeaders = DateTimeOffset.UtcNow;
                    rec.Status = (int)response.StatusCode;
                    rec.Reason = response.ReasonPhrase;
                    rec.ResponseHttpVersion = $"HTTP/{response.Version}";
                    rec.ResponseHeaders = response.Headers.Concat(response.Content.Headers)
                        .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
                }

                activity?.SetTag("http.response.status_code", rec.Status);
                _store.Changed(rec);

                var upstreamBody = await response.Content.ReadAsStreamAsync(ct);
                if (rules.Any(r => r.HasResponseWork))
                    await RespondBufferedAsync(rec, upstreamBody, rules, hit, sink, settings, response.Content.Headers.ContentLength, ct);
                else
                    await RespondStreamingAsync(rec, upstreamBody, sink, settings.MaxBodyBytes, response.Content.Headers.ContentLength, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Finish(rec, ExchangeStates.Aborted, "the client went away");
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            Fail(rec, e.Message);
            sink.Abort();
        }
    }

    private async Task RespondBufferedAsync(ExchangeRecord rec, Stream upstream, List<CompiledRule> rules, HashSet<CompiledRule> hit,
        IResponseSink sink, Settings settings, long? declaredLength, CancellationToken ct)
    {
        var (stored, rest) = await ReadBodyAsync(upstream, settings.MaxBodyBytes, ct);
        var outcome = new PhaseOutcome();
        lock (rec.Sync)
        {
            rec.SetResponseBody(stored, rest is null ? stored.Length : declaredLength ?? stored.Length, rest is not null);
            foreach (var rule in rules)
            {
                if (!rule.HasResponseWork || !Matches(rule, rec)) continue;
                Count(rule, rec, hit);
                foreach (var action in rule.Rule.Actions)
                {
                    if (action.Type == ActionTypes.Breakpoint)
                    {
                        if (action.On is BreakOn.Response or BreakOn.Both) outcome.Pause = true;
                    }
                    else if (rule.PhaseOf(action) == Phases.Response)
                    {
                        RuleActions.ApplyResponse(rec, rule, action, outcome, rest is not null);
                    }
                }

                if (rule.Rule.Stop) break;
            }
        }

        _store.Changed(rec);
        if (outcome.DelayMs > 0) await Task.Delay(outcome.DelayMs, ct);
        if (await FailAsync(rec, outcome, sink, ct)) return;

        if (outcome.Pause)
        {
            var decision = await _pauses.WaitAsync(rec, ExchangeStates.PausedResponse, settings.BreakpointTimeoutSeconds, ct);
            switch (decision.Action)
            {
                case "abort":
                    Finish(rec, ExchangeStates.Aborted, "aborted at the breakpoint");
                    sink.Abort();
                    return;
                case "mock":
                    outcome.Mock = ToMock(decision.Response);
                    outcome.MockRule = "breakpoint";
                    break;
                default:
                    if (decision.Response is { } edit && ApplyEdit(rec, edit)) rest = null;
                    break;
            }
        }

        if (outcome.Mock is not null)
        {
            await AnswerAsync(rec, outcome.Mock, outcome.MockRule, sink, ExchangeStates.Mocked, ct);
            return;
        }

        int status;
        string? reason;
        List<KeyValuePair<string, string>> headers;
        byte[] body;
        lock (rec.Sync)
        {
            status = rec.Status ?? 200;
            reason = rec.Reason;
            headers = [.. rec.ResponseHeaders];
            body = rec.ResponseBody ?? [];
        }

        await sink.StartAsync(status, reason, headers, rest is null ? body.Length : declaredLength);
        if (body.Length > 0) await sink.WriteAsync(body, ct);
        if (rest is not null)
        {
            var total = (long)body.Length;
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await rest.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                await sink.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            lock (rec.Sync) rec.SetResponseBody(body, total, true);
        }

        Finish(rec, ExchangeStates.Completed, null);
    }

    /// Without response rules there is nothing to wait for: bytes go to the client as they come
    /// (server-sent events and long downloads keep working) and a copy of the first part is kept.
    private async Task RespondStreamingAsync(ExchangeRecord rec, Stream upstream, IResponseSink sink, int maxBody, long? declaredLength, CancellationToken ct)
    {
        int status;
        string? reason;
        List<KeyValuePair<string, string>> headers;
        lock (rec.Sync)
        {
            status = rec.Status ?? 200;
            reason = rec.Reason;
            headers = [.. rec.ResponseHeaders];
        }

        await sink.StartAsync(status, reason, headers, declaredLength);
        var captured = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        var lastPublish = Stopwatch.StartNew();
        while ((read = await upstream.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (captured.Length < maxBody) captured.Write(buffer, 0, (int)Math.Min(read, maxBody - captured.Length));
            await sink.WriteAsync(buffer.AsMemory(0, read), ct);

            // A long stream (SSE) shows up in the UI while it runs, not only when it ends.
            if (lastPublish.ElapsedMilliseconds > 1000)
            {
                lock (rec.Sync) rec.SetResponseBody(captured.ToArray(), total, total > maxBody);
                _store.Changed(rec);
                lastPublish.Restart();
            }
        }

        lock (rec.Sync) rec.SetResponseBody(captured.ToArray(), total, total > maxBody);
        Finish(rec, ExchangeStates.Completed, null);
    }

    private async Task<bool> FailAsync(ExchangeRecord rec, PhaseOutcome outcome, IResponseSink sink, CancellationToken ct)
    {
        if (outcome.Fail is not { } fail) return false;

        switch (fail.Kind)
        {
            case FailKinds.Abort:
                lock (rec.Sync) rec.Modified(null, outcome.FailRule, Phases.Request, "connection dropped by rule");
                Finish(rec, ExchangeStates.Aborted, $"dropped by rule '{outcome.FailRule}'");
                sink.Abort();
                return true;
            case FailKinds.Timeout:
                lock (rec.Sync) rec.Modified(null, outcome.FailRule, Phases.Request, "left hanging by rule");
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                }

                Finish(rec, ExchangeStates.Aborted, $"left hanging by rule '{outcome.FailRule}' until the client gave up");
                return true;
            default:
                var status = fail.Status ?? 502;
                await AnswerAsync(rec, new RuleAction
                {
                    Status = status, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new { error = $"Simulated failure ({status}) by Midway rule '{outcome.FailRule}'", midway = true }),
                }, outcome.FailRule, sink, ExchangeStates.Mocked, ct);
                return true;
        }
    }

    private async Task AnswerAsync(ExchangeRecord rec, RuleAction mock, string? ruleName, IResponseSink sink, string state, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(mock.Body ?? "");
        var headers = (mock.Headers ?? []).Where(h => h.Length == 2).Select(h => new KeyValuePair<string, string>(h[0], h[1])).ToList();
        if (mock.ContentType is { Length: > 0 } contentType) RuleActions.SetHeader(headers, "Content-Type", contentType);
        else if (body.Length > 0 && ExchangeRecord.Header(headers, "Content-Type") is null) headers.Add(new("Content-Type", "text/plain; charset=utf-8"));
        if (state == ExchangeStates.Mocked) headers.Add(new("X-Midway-Mock", ruleName ?? "mock"));

        lock (rec.Sync)
        {
            rec.Status = mock.Status ?? 200;
            rec.Reason = null;
            rec.ResponseHeaders = headers;
            rec.SetResponseBody(body, body.Length, false);
            if (state == ExchangeStates.Mocked) rec.Modified(null, ruleName, Phases.Response, $"answered by Midway with {rec.Status}");
        }

        await sink.StartAsync(mock.Status ?? 200, null, headers, body.Length);
        if (body.Length > 0) await sink.WriteAsync(body, ct);
        Finish(rec, state, null);
    }

    // ---- helpers -----------------------------------------------------------------------------

    private bool Matches(CompiledRule rule, ExchangeRecord rec)
    {
        try
        {
            return rule.Condition(rec);
        }
        catch (Exception)
        {
            return false; // a regex timeout or a malformed body must not break the proxy
        }
    }

    private void Count(CompiledRule rule, ExchangeRecord rec, HashSet<CompiledRule> hit)
    {
        if (!hit.Add(rule)) return;
        _rules.Hit(rule);
        rec.RuleHits.Add(rule.Rule.Id);
    }

    private void Finish(ExchangeRecord rec, string state, string? error)
    {
        lock (rec.Sync)
        {
            rec.State = state;
            rec.Completed = DateTimeOffset.UtcNow;
            if (error is not null) rec.Error = error;
        }

        _store.Changed(rec);
    }

    private void Fail(ExchangeRecord rec, string error) => Finish(rec, ExchangeStates.Failed, error);

    private static RuleAction ToMock(ResponseEdit? edit) => new()
    {
        Status = edit?.Status ?? 200,
        Body = edit?.Body ?? "",
        Headers = edit?.Headers,
    };

    /// <summary>Applies a hand edit from a breakpoint; true when the body was replaced.</summary>
    private static bool ApplyEdit(ExchangeRecord rec, RequestEdit edit)
    {
        lock (rec.Sync)
        {
            var changes = new List<string>();
            if (edit.Method is { Length: > 0 } method && method != rec.Method) { rec.Method = method.ToUpperInvariant(); changes.Add("method"); }
            if (edit.Url is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri != rec.Uri) { rec.Uri = uri; changes.Add("url"); }
            if (edit.Headers is { } headers)
            {
                rec.RequestHeaders = headers.Where(h => h.Length == 2).Select(h => new KeyValuePair<string, string>(h[0], h[1])).ToList();
                changes.Add("headers");
            }

            var bodyChanged = false;
            if (edit.Body is { } body && body != rec.RequestBodyText)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                rec.RequestHeaders.RemoveAll(h => h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
                rec.SetRequestBody(bytes, bytes.Length, false);
                changes.Add("body");
                bodyChanged = true;
            }

            if (changes.Count > 0) rec.Modified(null, "breakpoint", Phases.Request, "edited at the breakpoint: " + string.Join(", ", changes));
            return bodyChanged;
        }
    }

    private static bool ApplyEdit(ExchangeRecord rec, ResponseEdit edit)
    {
        lock (rec.Sync)
        {
            var changes = new List<string>();
            if (edit.Status is { } status && status != rec.Status) { rec.Status = status; rec.Reason = null; changes.Add("status"); }
            if (edit.Headers is { } headers)
            {
                rec.ResponseHeaders = headers.Where(h => h.Length == 2).Select(h => new KeyValuePair<string, string>(h[0], h[1])).ToList();
                changes.Add("headers");
            }

            var bodyChanged = false;
            if (edit.Body is { } body && body != rec.ResponseBodyText)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                rec.ResponseHeaders.RemoveAll(h => h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
                rec.SetResponseBody(bytes, bytes.Length, false);
                changes.Add("body");
                bodyChanged = true;
            }

            if (changes.Count > 0) rec.Modified(null, "breakpoint", Phases.Response, "edited at the breakpoint: " + string.Join(", ", changes));
            return bodyChanged;
        }
    }

    private static HttpRequestMessage BuildUpstreamRequest(ExchangeRecord rec, Stream? rest)
    {
        lock (rec.Sync)
        {
            var message = new HttpRequestMessage(new HttpMethod(rec.Method), rec.Uri)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            };

            var body = rec.RequestBody;
            if (body.Length > 0 || rest is not null)
            {
                message.Content = rest is null ? new ByteArrayContent(body) : new StreamContent(new ConcatStream(new MemoryStream(body), rest));
                if (rest is not null && ExchangeRecord.Header(rec.RequestHeaders, "Content-Length") is { } length && long.TryParse(length, out var declared))
                    message.Content.Headers.ContentLength = declared;
            }

            foreach (var (name, value) in rec.RequestHeaders)
            {
                if (HopByHop.Is(name) || name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                if (!message.Headers.TryAddWithoutValidation(name, value)) message.Content?.Headers.TryAddWithoutValidation(name, value);
            }

            return message;
        }
    }

    private static async Task<(byte[] Stored, Stream? Remainder)> ReadBodyAsync(Stream body, int max, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (buffer.Length < max)
        {
            var read = await body.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, max - buffer.Length)), ct);
            if (read == 0) return (buffer.ToArray(), null);
            buffer.Write(chunk, 0, read);
        }

        // Exactly at the limit: is there more?
        var probe = new byte[1];
        var extra = await body.ReadAsync(probe, ct);
        return extra == 0 ? (buffer.ToArray(), null) : (buffer.ToArray(), new ConcatStream(new MemoryStream(probe, 0, 1), body));
    }

    private static Uri? ResolveTarget(HttpContext ctx, Listener def, IDictionary<object, object?>? items)
    {
        var request = ctx.Request;
        var pathAndQuery = request.PathBase + request.Path + request.QueryString;
        switch (def.Mode)
        {
            case ListenerModes.Reverse:
                var target = new Uri(def.Target!.TrimEnd('/') + "/");
                return new Uri(target, pathAndQuery.ToString().TrimStart('/'));
            case ListenerModes.Forward:
                if (items?.TryGetValue(ConnectHandler.AuthorityItem, out var authority) == true)
                    return new Uri($"https://{authority}{pathAndQuery}");
                var raw = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
                return Uri.TryCreate(raw, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" ? absolute : null;
            default:
                return new Uri($"{request.Scheme}://{request.Host}{pathAndQuery}");
        }
    }

    private static string OriginalUrl(HttpContext ctx, IDictionary<object, object?>? items)
    {
        var raw = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return raw;
        var scheme = items?.ContainsKey(ConnectHandler.AuthorityItem) == true ? "https" : ctx.Request.Scheme;
        return $"{scheme}://{ctx.Request.Host}{ctx.Request.PathBase}{ctx.Request.Path}{ctx.Request.QueryString}";
    }

    private static void AddForwardedHeaders(HttpContext ctx, ExchangeRecord rec)
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString();
        var existing = ExchangeRecord.Header(rec.RequestHeaders, "X-Forwarded-For");
        if (ip is not null) RuleActions.SetHeader(rec.RequestHeaders, "X-Forwarded-For", existing is null ? ip : existing + ", " + ip);
        if (ExchangeRecord.Header(rec.RequestHeaders, "X-Forwarded-Proto") is null) rec.RequestHeaders.Add(new("X-Forwarded-Proto", ctx.Request.Scheme));
        if (ExchangeRecord.Header(rec.RequestHeaders, "X-Forwarded-Host") is null) rec.RequestHeaders.Add(new("X-Forwarded-Host", ctx.Request.Host.ToString()));
    }

    private static string? TraceIdOf(ExchangeRecord rec)
    {
        var parent = ExchangeRecord.Header(rec.RequestHeaders, "traceparent");
        var parts = parent?.Split('-');
        return parts is { Length: >= 4 } && parts[1].Length == 32 ? parts[1] : null;
    }

    private static string Describe(Exception e, Uri target)
    {
        var inner = e.InnerException?.Message;
        return e is TaskCanceledException
            ? $"{target.GetLeftPart(UriPartial.Authority)} did not answer in time"
            : $"{target.GetLeftPart(UriPartial.Authority)}: {e.Message}{(inner is null || e.Message.Contains(inner) ? "" : " (" + inner + ")")}";
    }

    private static Task WriteForwardHelpAsync(HttpContext ctx, Listener def)
    {
        ctx.Response.StatusCode = 400;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        return ctx.Response.WriteAsync(
            $"This is Midway's forward proxy listener '{def.Name}'.\n" +
            "Configure it as HTTP(S) proxy (e.g. HTTP_PROXY/HTTPS_PROXY) instead of calling it directly.\n");
    }

    public void Dispose()
    {
        _strict.Dispose();
        _lenient.Dispose();
    }
}
