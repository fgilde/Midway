using System.Text.Json;
using System.Text.Json.Serialization;
using Midway.Server.Api;
using Midway.Server.Auth;
using Midway.Server.Certificates;
using Midway.Server.Infrastructure;
using Midway.Server.Listeners;
using Midway.Server.Proxy;
using Midway.Server.Rules;
using Midway.Server.Store;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

const string Usage = """
    midway — the developer debugging proxy

      midway [options]
      midway hash-password <password>      print a hash for MIDWAY_USERS

      --ui <port>                 port of the UI and API (default 4180, or ASPNETCORE_URLS)
      --listen <port>=<url>       reverse proxy: everything sent to <port> goes to <url> (repeatable)
      --forward <port>            forward proxy (set it as HTTP(S)_PROXY)
      --capture <port>            request bin: answers every request itself with 200
      --data <dir>                data directory (rules, listeners, settings, CA)
      --help

    Everything else is configured in the UI or by environment — see https://fgilde.github.io/Midway/
    """;

if (args is ["hash-password", var plain])
{
    Console.WriteLine(PasswordHash.Create(plain));
    return 0;
}

// ---- command line -------------------------------------------------------------------------
var cli = new Dictionary<string, string?>();
var hostArgs = new List<string>();
string? uiPort = null, dataDir = null;
for (var i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
    switch (args[i])
    {
        case "--help" or "-h" or "help":
            Console.WriteLine(Usage);
            return 0;
        case "--ui":
            uiPort = Next();
            break;
        case "--data":
            dataDir = Next();
            break;
        case "--listen":
            var spec = Next().Split('=', 2);
            if (spec.Length != 2) { Console.Error.WriteLine("--listen expects <port>=<url>"); return 2; }
            Route($"listen-{spec[0]}", spec[0], "reverse", spec[1]);
            break;
        case "--forward":
            var forward = Next();
            Route($"forward-{forward}", forward, "forward", null);
            break;
        case "--capture":
            var capture = Next();
            Route($"capture-{capture}", capture, "capture", null);
            break;
        case var hostArg when hostArg.StartsWith("--") && hostArg.Contains('='):
            hostArgs.Add(hostArg); // generic host settings (--environment=…, --urls=…, test hosts)
            break;
        default:
            Console.Error.WriteLine($"unknown option {args[i]}\n\n{Usage}");
            return 2;
    }
}

void Route(string name, string port, string mode, string? target)
{
    cli[$"Midway:Routes:{name}:Port"] = port;
    cli[$"Midway:Routes:{name}:Mode"] = mode;
    if (target is not null) cli[$"Midway:Routes:{name}:Target"] = target;
}

// ---- host ---------------------------------------------------------------------------------
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [.. hostArgs], ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddInMemoryCollection(cli);
// `dotnet run -c Release` serves the UI from the project's wwwroot through the static web assets
// manifest, which ASP.NET Core only loads in Development. Published builds have no manifest: no-op.
if (!builder.Environment.IsDevelopment()) builder.WebHost.UseStaticWebAssets();
if (uiPort is not null) builder.WebHost.UseUrls($"http://localhost:{uiPort}");
else if (string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]) && string.IsNullOrEmpty(builder.Configuration["urls"]))
    builder.WebHost.UseUrls("http://localhost:4180");
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Error);

var paths = new MidwayPaths(dataDir ?? MidwayPaths.DefaultDataDir());
var auth = AuthOptions.From(builder.Configuration);
if (auth.RequireAuth && !auth.Enabled)
{
    Console.Error.WriteLine("midway: MIDWAY_REQUIRE_AUTH is set but no account, OIDC provider or API key is configured.");
    return 1;
}

var services = builder.Services;
services.AddSingleton(paths);
services.AddSingleton<EventHub>();
services.AddSingleton<SettingsStore>();
services.AddSingleton<ExchangeStore>();
services.AddSingleton<RuleEngine>();
services.AddSingleton<PauseManager>();
services.AddSingleton<WebSocketRelay>();
services.AddSingleton<ProxyEngine>();
services.AddSingleton<CertificateAuthority>();
services.AddSingleton<ConnectHandler>();
services.AddSingleton<ListenerManager>();
services.AddMidwayAuth(auth, paths);
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    o.SerializerOptions.AllowOutOfOrderMetadataProperties = true;
    o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "midway"))
        .WithTracing(t => t.AddSource(ProxyEngine.Source.Name).AddHttpClientInstrumentation().AddOtlpExporter());
}

var app = builder.Build();
app.Services.GetRequiredService<SettingsStore>().ApplyOverrides(app.Configuration);

app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (Exception e) when (e is FormatException or ArgumentException or JsonException or BadHttpRequestException && !ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { error = e.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.MapMidwayApi();
// A capture listener also answers on the UI's port under /capture/<name>/…, without sign-in like its own port: where only one port is
// published (Azure Container Apps, a reverse proxy in front of Midway) webhooks reach the request bin over the public address.
app.Map("/capture/{name}/{**rest}", async (HttpContext ctx, string name, ListenerManager listeners, ProxyEngine engine) =>
{
    var capture = listeners.All.FirstOrDefault(l => l.Mode == Midway.Client.ListenerModes.Capture && l.Running && (l.Name == name || l.Id == name));
    if (capture is null)
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsJsonAsync(new { error = $"no running capture listener called '{name}'" });
        return;
    }

    await engine.HandleAsync(ctx, new ListenerRuntime(capture));
});
app.MapFallback(async ctx =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsJsonAsync(new { error = "not found" });
        return;
    }

    // Through the file provider, not WebRootPath: under `dotnet run` the UI comes from the static
    // web assets manifest and is not in the output folder.
    var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
    if (index.Exists)
    {
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.SendFileAsync(index);
        return;
    }

    ctx.Response.ContentType = "text/html; charset=utf-8";
    await ctx.Response.WriteAsync("<h1>Midway</h1><p>The UI is not part of this build — run <code>npm run dev</code> in <code>web/</code>, or build in Release.</p>");
});

var listeners = app.Services.GetRequiredService<ListenerManager>();
app.Lifetime.ApplicationStarted.Register(() =>
{
    listeners.StartAllAsync().GetAwaiter().GetResult();
    Console.WriteLine($"Midway {ApiEndpoints.Version}  ·  UI {string.Join(", ", app.Urls)}  ·  data {paths.DataDir}");
    foreach (var l in listeners.All)
        Console.WriteLine($"  {l.Mode,-8} :{l.Port,-5} {l.Target ?? ""} {(l.Error is null ? "" : "— " + l.Error)}");
    if (!auth.Enabled) Console.WriteLine("  sign-in: off (open to everybody who can reach the UI)");
});
app.Lifetime.ApplicationStopping.Register(() => listeners.StopAllAsync().GetAwaiter().GetResult());

await app.RunAsync();
return 0;

public partial class Program;
