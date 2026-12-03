using System.Text.Json;
using System.Threading.Channels;
using Midway.Client;

namespace Midway.Server.Infrastructure;

/// <summary>Where Midway keeps what survives a restart.</summary>
public sealed class MidwayPaths
{
    public MidwayPaths(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CaDir);
    }

    public string DataDir { get; }
    public string CaDir => Path.Combine(DataDir, "ca");
    public string Rules => Path.Combine(DataDir, "rules.json");
    public string Listeners => Path.Combine(DataDir, "listeners.json");
    public string Settings => Path.Combine(DataDir, "settings.json");

    /// <summary>The default data directory: <c>MIDWAY_DATA</c>, <c>/data</c> in a container, the user's local app data otherwise.</summary>
    public static string DefaultDataDir() =>
        Environment.GetEnvironmentVariable("MIDWAY_DATA") is { Length: > 0 } configured ? configured
        : Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ? "/data"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midway");
}

/// <summary>Reads and writes one JSON file, atomically, so a crash never leaves half a file behind.</summary>
public static class JsonFile
{
    public static T? Read<T>(string path)
    {
        if (!File.Exists(path)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), MidwayJson.Options);
        }
        catch (JsonException e)
        {
            Console.Error.WriteLine($"midway: ignoring unreadable {path}: {e.Message}");
            return default;
        }
    }

    public static void Write<T>(string path, T value)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, new JsonSerializerOptions(MidwayJson.Options) { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Fans events out to every open SSE stream.</summary>
public sealed class EventHub
{
    private readonly Lock _gate = new();
    private readonly List<Channel<string>> _subscribers = [];

    public void Publish(string type, object? data)
    {
        var frame = $"event: {type}\ndata: {JsonSerializer.Serialize(data, MidwayJson.Options)}\n\n";
        lock (_gate)
        {
            foreach (var channel in _subscribers) channel.Writer.TryWrite(frame);
        }
    }

    public Subscription Subscribe()
    {
        // A slow browser tab must not make the proxy wait: it loses old frames instead.
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_gate) _subscribers.Add(channel);
        return new Subscription(this, channel);
    }

    private void Unsubscribe(Channel<string> channel)
    {
        lock (_gate) _subscribers.Remove(channel);
    }

    public sealed class Subscription(EventHub hub, Channel<string> channel) : IDisposable
    {
        public ChannelReader<string> Reader => channel.Reader;
        public void Dispose() => hub.Unsubscribe(channel);
    }
}

/// <summary>Settings, persisted, with change notification.</summary>
public sealed class SettingsStore(MidwayPaths paths, EventHub events)
{
    private Settings _current = JsonFile.Read<Settings>(paths.Settings) ?? new Settings();

    public Settings Current => _current;

    public Settings Update(Settings next)
    {
        next.MaxExchanges = Math.Clamp(next.MaxExchanges, 10, 1_000_000);
        next.MaxBodyBytes = Math.Clamp(next.MaxBodyBytes, 1024, 512 * 1024 * 1024);
        next.BreakpointTimeoutSeconds = Math.Clamp(next.BreakpointTimeoutSeconds, 0, 24 * 3600);
        _current = next;
        JsonFile.Write(paths.Settings, next);
        events.Publish("settings", next);
        return next;
    }

    /// <summary>Applies settings from configuration (the app host) on top of the persisted ones, without persisting them.</summary>
    public void ApplyOverrides(IConfiguration config)
    {
        var section = config.GetSection("Midway:Settings");
        if (!section.Exists()) return;
        section.Bind(_current);
    }
}

/// <summary>A stream over a Kestrel connection's duplex pipe.</summary>
public sealed class DuplexStream(Stream read, Stream write) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => write.Flush();
    public override Task FlushAsync(CancellationToken ct) => write.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => read.ReadAsync(buffer, ct);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => read.ReadAsync(buffer, offset, count, ct);
    public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => write.WriteAsync(buffer, ct);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => write.WriteAsync(buffer, offset, count, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            read.Dispose();
            write.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Headers that belong to one connection and must not be forwarded.</summary>
public static class HopByHop
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authenticate", "Proxy-Authorization",
        "TE", "Trailer", "Transfer-Encoding", "Upgrade",
    };

    public static bool Is(string name) => Names.Contains(name);
}
