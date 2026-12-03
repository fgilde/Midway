using Microsoft.AspNetCore.Mvc.Testing;
using Midway.Client;

// One collection: tests run one after another (they set process environment variables).
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]

namespace Midway.Tests;

/// <summary>A Midway control app (in memory) whose listeners are real Kestrel servers on free ports.</summary>
public sealed class MidwayApp : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _data = Path.Combine(Path.GetTempPath(), "midway-tests", Guid.NewGuid().ToString("N"));

    public MidwayApp(Dictionary<string, string>? environment = null)
    {
        environment ??= [];
        environment["MIDWAY_DATA"] = _data;
        // Program reads its configuration before the factory can hook in, so tests set the environment while it builds.
        foreach (var (k, v) in environment) Environment.SetEnvironmentVariable(k, v);
        try
        {
            _factory = new WebApplicationFactory<Program>();
            Http = _factory.CreateClient();
        }
        finally
        {
            foreach (var k in environment.Keys) Environment.SetEnvironmentVariable(k, null);
        }

        Client = new MidwayClient(Http);
    }

    public HttpClient Http { get; }
    public MidwayClient Client { get; }

    public HttpClient CreateHttp() => _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

    /// <summary>A capture listener (the upstream) and a reverse listener in front of it; returns the reverse listener's URL.</summary>
    public async Task<Uri> ReverseToCaptureAsync(string capturedBody = "{\"ok\":true}")
    {
        var upstream = await Client.AddListenerAsync(new Listener
        {
            Name = "upstream", Mode = ListenerModes.Capture, Port = 0, Bind = "127.0.0.1",
            Response = new CaptureResponse { Body = capturedBody },
        });
        var front = await Client.AddReverseListenerAsync("api", $"http://127.0.0.1:{upstream.Port}");
        return new Uri($"http://127.0.0.1:{front.Port}");
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        Http.Dispose();
        try { Directory.Delete(_data, true); } catch (IOException) { }
    }
}
