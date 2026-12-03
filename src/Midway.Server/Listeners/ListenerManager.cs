using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Midway.Client;
using Midway.Server.Infrastructure;
using Midway.Server.Proxy;

namespace Midway.Server.Listeners;

/// <summary>One listener and, while it runs, its own Kestrel server.</summary>
public sealed class ListenerRuntime(Listener definition)
{
    public Listener Definition { get; set; } = definition;
    public WebApplication? App { get; set; }
}

/// <summary>
/// Starts and stops listeners at runtime. Listeners from configuration (the app host, the command
/// line) are recreated on every start and never persisted; listeners made in the UI live in
/// <c>listeners.json</c>.
/// </summary>
public sealed partial class ListenerManager(MidwayPaths paths, EventHub events, ProxyEngine engine, ConnectHandler connect, IConfiguration config)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<ListenerRuntime> _listeners = [];

    public List<Listener> All
    {
        get
        {
            lock (_listeners) return _listeners.Select(l => l.Definition).ToList();
        }
    }

    public Listener? Get(string id)
    {
        lock (_listeners) return _listeners.FirstOrDefault(l => l.Definition.Id == id)?.Definition;
    }

    /// <summary>Loads configured and persisted listeners and starts those that should run.</summary>
    public async Task StartAllAsync()
    {
        foreach (var route in config.GetSection("Midway:Routes").GetChildren())
        {
            var def = new Listener
            {
                Name = route.Key,
                Mode = route["Mode"] ?? ListenerModes.Reverse,
                Port = int.TryParse(route["Port"], out var port) ? port : 0,
                Bind = route["Bind"] ?? "0.0.0.0",
                Target = route["Target"],
                DecryptHttps = !bool.TryParse(route["DecryptHttps"], out var decrypt) || decrypt,
                Source = "config",
                Running = true,
            };
            if (def.Mode == ListenerModes.Capture && route.GetSection("Response").Exists())
                def.Response = route.GetSection("Response").Get<CaptureResponse>();
            Add(def);
        }

        foreach (var def in JsonFile.Read<List<Listener>>(paths.Listeners) ?? [])
        {
            def.Source = "user";
            Add(def);
        }

        List<ListenerRuntime> all;
        lock (_listeners) all = [.. _listeners];
        foreach (var runtime in all.Where(r => r.Definition.Running)) await StartAsync(runtime);
    }

    public async Task<Listener> CreateAsync(Listener def)
    {
        def.Source = "user";
        def.Running = true;
        var runtime = Add(def);
        await StartAsync(runtime);
        if (runtime.Definition.Error is not null)
        {
            // Not started (port taken …): the caller gets the error and nothing is left behind.
            lock (_listeners) _listeners.Remove(runtime);
            events.Publish("listenerRemoved", new { id = runtime.Definition.Id });
            return runtime.Definition;
        }

        Persist();
        return runtime.Definition;
    }

    public async Task<Listener?> UpdateAsync(string id, Listener next)
    {
        var runtime = Find(id);
        if (runtime is null) return null;
        await StopAsync(runtime);
        next.Id = id;
        next.Source = runtime.Definition.Source;
        next.Running = true;
        next.Error = null;
        Normalize(next);
        runtime.Definition = next;
        await StartAsync(runtime);
        Persist();
        return runtime.Definition;
    }

    public async Task<bool> RemoveAsync(string id)
    {
        var runtime = Find(id);
        if (runtime is null) return false;
        await StopAsync(runtime);
        lock (_listeners) _listeners.Remove(runtime);
        Persist();
        events.Publish("listenerRemoved", new { id });
        return true;
    }

    public async Task<Listener?> SetRunningAsync(string id, bool running)
    {
        var runtime = Find(id);
        if (runtime is null) return null;
        if (running) await StartAsync(runtime);
        else await StopAsync(runtime);
        Persist();
        return runtime.Definition;
    }

    public async Task StopAllAsync()
    {
        List<ListenerRuntime> all;
        lock (_listeners) all = [.. _listeners];
        foreach (var runtime in all) await StopAsync(runtime, publish: false);
    }

    private ListenerRuntime? Find(string id)
    {
        lock (_listeners) return _listeners.FirstOrDefault(l => l.Definition.Id == id);
    }

    private ListenerRuntime Add(Listener def)
    {
        Normalize(def);
        lock (_listeners)
        {
            var baseId = string.IsNullOrWhiteSpace(def.Id) ? Slug(def.Name) : def.Id;
            var id = baseId;
            for (var n = 2; _listeners.Any(l => l.Definition.Id == id); n++) id = $"{baseId}-{n}";
            def.Id = id;
            var runtime = new ListenerRuntime(def);
            _listeners.Add(runtime);
            return runtime;
        }
    }

    private static void Normalize(Listener def)
    {
        if (string.IsNullOrWhiteSpace(def.Name)) def.Name = $"{def.Mode} {def.Port}";
        if (def.Mode is not (ListenerModes.Reverse or ListenerModes.Forward or ListenerModes.Capture))
            throw new ArgumentException($"unknown mode '{def.Mode}' (reverse, forward or capture)");
        if (def.Mode == ListenerModes.Reverse && !Uri.TryCreate(def.Target, UriKind.Absolute, out _))
            throw new ArgumentException("a reverse listener needs an absolute target URL");
        if (def.Port is < 0 or > 65535) throw new ArgumentException("port must be 0–65535");
        if (def.Mode == ListenerModes.Capture) def.Response ??= new CaptureResponse();
    }

    private async Task StartAsync(ListenerRuntime runtime)
    {
        await _gate.WaitAsync();
        try
        {
            if (runtime.App is not null) return;
            var def = runtime.Definition;
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.Services.AddLogging(l => l.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
            {
                kestrel.Limits.MaxRequestBodySize = null;
                kestrel.AddServerHeader = false;
                void Configure(ListenOptions listen)
                {
                    listen.Protocols = HttpProtocols.Http1;
                    if (def.Mode == ListenerModes.Forward) listen.Use(connect.Middleware(runtime));
                }

                // "any" binds dual-stack: clients resolving localhost to ::1 first would otherwise wait for an IPv4 fallback.
                if (Address(def.Bind) is { } ip) kestrel.Listen(ip, def.Port, Configure);
                else kestrel.ListenAnyIP(def.Port, Configure);
            });

            var app = builder.Build();
            app.UseWebSockets();
            app.Run(ctx => engine.HandleAsync(ctx, runtime));
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
            if (address is not null && Uri.TryCreate(address.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost"), UriKind.Absolute, out var bound))
                def.Port = bound.Port;
            runtime.App = app;
            def.Running = true;
            def.Error = null;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            runtime.Definition.Running = false;
            runtime.Definition.Error = e.InnerException?.Message ?? e.Message;
        }
        finally
        {
            _gate.Release();
        }

        events.Publish("listener", runtime.Definition);
    }

    private async Task StopAsync(ListenerRuntime runtime, bool publish = true)
    {
        await _gate.WaitAsync();
        try
        {
            if (runtime.App is { } app)
            {
                runtime.App = null;
                await app.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token);
                await app.DisposeAsync();
            }

            runtime.Definition.Running = false;
        }
        finally
        {
            _gate.Release();
        }

        if (publish) events.Publish("listener", runtime.Definition);
    }

    private void Persist()
    {
        List<Listener> user;
        lock (_listeners) user = _listeners.Select(l => l.Definition).Where(d => d.Source == "user").ToList();
        JsonFile.Write(paths.Listeners, user);
    }

    private static IPAddress? Address(string bind) => bind switch
    {
        "" or "*" or "0.0.0.0" or "+" or "::" => null,
        "localhost" => IPAddress.Loopback,
        _ => IPAddress.Parse(bind),
    };

    private static string Slug(string name)
    {
        var slug = SlugPattern().Replace(name.ToLowerInvariant(), "-").Trim('-');
        return slug.Length == 0 ? "listener" : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugPattern();
}
