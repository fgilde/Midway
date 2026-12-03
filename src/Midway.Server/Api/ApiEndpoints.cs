using System.Reflection;
using System.Text;
using Midway.Client;
using Midway.Client.Expressions;
using Midway.Server.Auth;
using Midway.Server.Bodies;
using Midway.Server.Certificates;
using Midway.Server.Har;
using Midway.Server.Infrastructure;
using Midway.Server.Listeners;
using Midway.Server.Proxy;
using Midway.Server.Rules;
using Midway.Server.Store;

namespace Midway.Server.Api;

public static class ApiEndpoints
{
    public static readonly string Version =
        typeof(ApiEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static void MapMidwayApi(this WebApplication app)
    {
        app.MapGet("/api/health", () => Results.Json(new { status = "ok" }));
        app.MapAuth();

        var viewer = app.MapGroup("/api").RequireRole(Roles.Viewer);
        var editor = app.MapGroup("/api").RequireRole(Roles.Editor);
        var admin = app.MapGroup("/api").RequireRole(Roles.Admin);

        viewer.MapGet("/info", (HttpContext ctx, MidwayPaths paths, CertificateAuthority ca, IConfiguration config) => new
        {
            name = "Midway",
            version = Version,
            title = config["MIDWAY_TITLE"],
            dataDir = paths.DataDir,
            uiUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}",
            ca = ca.Info,
            dashboardUrl = config["MIDWAY_DASHBOARD_URL"],
        });

        viewer.MapGet("/events", Events);

        // ---- listeners ----------------------------------------------------------------------
        viewer.MapGet("/listeners", (ListenerManager listeners) => listeners.All);
        admin.MapPost("/listeners", async (ListenerManager listeners, Listener def) =>
        {
            def.Id = "";
            var created = await listeners.CreateAsync(def);
            return created.Error is { } error ? Results.Json(new { error, listener = created }, statusCode: 409) : Results.Json(created);
        });
        admin.MapPut("/listeners/{id}", async (ListenerManager listeners, string id, Listener def) =>
            await listeners.UpdateAsync(id, def) is { } updated ? Results.Json(updated) : NotFound());
        admin.MapDelete("/listeners/{id}", async (ListenerManager listeners, string id) =>
            await listeners.RemoveAsync(id) ? Results.NoContent() : NotFound());
        admin.MapPost("/listeners/{id}/start", async (ListenerManager listeners, string id) =>
            await listeners.SetRunningAsync(id, true) is { } l ? Results.Json(l) : NotFound());
        admin.MapPost("/listeners/{id}/stop", async (ListenerManager listeners, string id) =>
            await listeners.SetRunningAsync(id, false) is { } l ? Results.Json(l) : NotFound());

        // ---- exchanges ----------------------------------------------------------------------
        viewer.MapGet("/exchanges", (ExchangeStore store, string? filter, long? afterId, int? limit) =>
            store.Query(filter, afterId ?? 0, Math.Clamp(limit ?? 1000, 1, 100_000)).Select(r => r.ToSummary()));
        viewer.MapGet("/exchanges/{id:long}", (ExchangeStore store, long id) =>
            store.Get(id) is { } r ? Results.Json(r.ToDetail(), MidwayJson.Options) : NotFound());
        viewer.MapGet("/exchanges/{id:long}/body/{part}", (ExchangeStore store, long id, string part, bool? decoded) =>
        {
            if (store.Get(id) is not { } r) return NotFound();
            byte[] bytes;
            string? type, encoding;
            lock (r.Sync)
            {
                var response = part == "response";
                bytes = response ? r.ResponseBody ?? [] : r.RequestBody;
                type = response ? r.ResponseContentType : r.RequestContentType;
                encoding = ExchangeRecord.Header(response ? r.ResponseHeaders : r.RequestHeaders, "Content-Encoding");
            }

            if (decoded != false) bytes = BodyCodec.Decode(bytes, encoding, out _);
            return Results.Bytes(bytes, type ?? "application/octet-stream", $"exchange-{id}-{part}{Extension(type)}");
        });
        editor.MapDelete("/exchanges", (ExchangeStore store, string? filter) =>
        {
            store.Clear(filter);
            return Results.NoContent();
        });
        editor.MapPost("/exchanges/{id:long}/replay", async (ExchangeStore store, ProxyEngine engine, ListenerManager listeners, long id, HttpRequest http) =>
        {
            if (store.Get(id) is not { } r) return NotFound();
            var edit = http.ContentLength > 0 ? await http.ReadFromJsonAsync<RequestEdit>(MidwayJson.Options) : null;
            string method;
            Uri url;
            List<KeyValuePair<string, string>> headers;
            byte[] body;
            lock (r.Sync)
            {
                method = r.Method;
                url = r.Uri;
                headers = [.. r.RequestHeaders];
                body = r.RequestBody;
            }

            if (edit?.Method is { Length: > 0 } m) method = m;
            if (edit?.Url is { Length: > 0 } u) url = new Uri(u);
            if (edit?.Headers is { } h) headers = Pairs(h);
            if (edit?.Body is { } b)
            {
                body = Encoding.UTF8.GetBytes(b);
                headers.RemoveAll(x => x.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
            }

            return Results.Json(new { id = await engine.StartAsync(listeners.Get(r.Listener), method, url, headers, body) });
        });
        editor.MapPost("/compose", async (ProxyEngine engine, ListenerManager listeners, ComposeRequest compose) =>
        {
            var listener = compose.Listener is { Length: > 0 } lid ? listeners.Get(lid) : null;
            Uri url;
            if (Uri.TryCreate(compose.Url, UriKind.Absolute, out var absolute) && absolute.Scheme.StartsWith("http")) url = absolute;
            else if (listener?.Target is { } target) url = RuleActions.Redirect(target, new Uri("http://relative" + (compose.Url.StartsWith('/') ? "" : "/") + compose.Url));
            else return Bad("url must be absolute (or relative to a reverse listener's target)");
            var id = await engine.StartAsync(listener, compose.Method, url, Pairs(compose.Headers), Encoding.UTF8.GetBytes(compose.Body ?? ""));
            return Results.Json(new { id });
        });
        viewer.MapGet("/exchanges/export", (ExchangeStore store, string? format, string? filter) =>
        {
            var records = store.Query(filter, limit: int.MaxValue);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            return format == "json"
                ? Results.File(Encoding.UTF8.GetBytes(HarConverter.ToJson(records)), "application/json", $"midway-{stamp}.json")
                : Results.File(Encoding.UTF8.GetBytes(HarConverter.ToHar(records, Version)), "application/json", $"midway-{stamp}.har");
        });
        editor.MapPost("/exchanges/import", async (ExchangeStore store, HttpRequest http) =>
        {
            string text;
            if (http.HasFormContentType && (await http.ReadFormAsync()).Files.FirstOrDefault() is { } file)
            {
                using var reader = new StreamReader(file.OpenReadStream());
                text = await reader.ReadToEndAsync();
            }
            else
            {
                using var reader = new StreamReader(http.Body);
                text = await reader.ReadToEndAsync();
            }

            var records = HarConverter.Import(text);
            foreach (var record in records) store.AddImported(record);
            return Results.Json(new { imported = records.Count });
        });

        // ---- rules --------------------------------------------------------------------------
        viewer.MapGet("/rules", (RuleEngine rules) => Results.Json(rules.All, MidwayJson.Options));
        editor.MapPut("/rules", (RuleEngine rules, List<Rule> all) => Results.Json(rules.SetAll(all), MidwayJson.Options));
        editor.MapPost("/rules", (RuleEngine rules, Rule rule) => Results.Json(rules.Add(rule), MidwayJson.Options));
        editor.MapPut("/rules/{id}", (RuleEngine rules, string id, Rule rule) =>
            rules.Update(id, rule) is { } updated ? Results.Json(updated, MidwayJson.Options) : NotFound());
        editor.MapDelete("/rules/{id}", (RuleEngine rules, string id) => rules.Remove(id) ? Results.NoContent() : NotFound());

        // ---- expressions --------------------------------------------------------------------
        viewer.MapPost("/expressions/parse", (TextRequest body) => Results.Json(MidwayExpression.Parse(body.Text), MidwayJson.Options));
        viewer.MapPost("/expressions/format", (AstRequest body) => new { text = MidwayExpression.Format(body.Ast) });
        viewer.MapGet("/expressions/fields", () => Fields.All);

        // ---- breakpoints --------------------------------------------------------------------
        viewer.MapGet("/paused", (PauseManager pauses) => Results.Json(pauses.Paused.Select(r => r.ToDetail()), MidwayJson.Options));
        editor.MapPost("/paused/{id:long}/resume", (PauseManager pauses, long id, ResumeRequest decision) =>
            pauses.Resume(id, decision) ? Results.NoContent() : NotFound("not paused (any more)"));
        editor.MapPost("/paused/resume-all", (PauseManager pauses) =>
        {
            pauses.ResumeAll();
            return Results.NoContent();
        });

        // ---- settings & CA ------------------------------------------------------------------
        viewer.MapGet("/settings", (SettingsStore settings) => settings.Current);
        admin.MapPut("/settings", (SettingsStore settings, Settings next) => settings.Update(next));
        // The CA certificate is public by nature; clients download it from scripts without a session.
        app.MapGet("/api/ca.crt", (CertificateAuthority ca) =>
            Results.File(Encoding.ASCII.GetBytes(ca.Pem), "application/x-x509-ca-cert", "midway-ca.crt"));
    }

    private static async Task Events(HttpContext ctx, EventHub hub)
    {
        ctx.Response.Headers.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        using var subscription = hub.Subscribe();
        var ct = ctx.RequestAborted;
        await ctx.Response.WriteAsync(": connected\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var ping = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ping.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    await subscription.Reader.WaitToReadAsync(ping.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await ctx.Response.WriteAsync(": ping\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                    continue;
                }

                while (subscription.Reader.TryRead(out var frame)) await ctx.Response.WriteAsync(frame, ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static List<KeyValuePair<string, string>> Pairs(IEnumerable<string[]>? headers) =>
        headers?.Where(h => h is { Length: >= 2 } && !string.IsNullOrWhiteSpace(h[0])).Select(h => new KeyValuePair<string, string>(h[0].Trim(), h[1])).ToList() ?? [];

    private static string Extension(string? contentType) => contentType?.Split(';')[0].Trim() switch
    {
        "application/json" => ".json",
        "text/html" => ".html",
        "text/plain" => ".txt",
        "application/xml" or "text/xml" => ".xml",
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "application/pdf" => ".pdf",
        _ => ".bin",
    };

    private static IResult NotFound(string error = "not found") => Results.Json(new { error }, statusCode: 404);

    private static IResult Bad(string error) => Results.Json(new { error }, statusCode: 400);

    public sealed record TextRequest(string? Text);

    public sealed record AstRequest(ExprNode? Ast);
}
