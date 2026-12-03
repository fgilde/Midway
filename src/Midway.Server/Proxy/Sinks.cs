using Microsoft.AspNetCore.Http.Features;
using Midway.Server.Infrastructure;

namespace Midway.Server.Proxy;

/// <summary>Where a response goes: back to an HTTP client, or nowhere (compose, replay).</summary>
public interface IResponseSink
{
    Task StartAsync(int status, string? reason, IEnumerable<KeyValuePair<string, string>> headers, long? contentLength);
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    void Abort();
}

public sealed class HttpContextSink(HttpContext context) : IResponseSink
{
    public Task StartAsync(int status, string? reason, IEnumerable<KeyValuePair<string, string>> headers, long? contentLength)
    {
        var response = context.Response;
        response.StatusCode = status;
        if (!string.IsNullOrEmpty(reason) && context.Features.Get<IHttpResponseFeature>() is { } feature) feature.ReasonPhrase = reason;
        foreach (var (name, value) in headers)
        {
            if (HopByHop.Is(name) || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            response.Headers.Append(name, value);
        }

        if (contentLength is { } length && status is not (204 or 304) && !HttpMethods.IsHead(context.Request.Method))
            response.ContentLength = length;
        return response.StartAsync(context.RequestAborted);
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (HttpMethods.IsHead(context.Request.Method)) return;
        await context.Response.Body.WriteAsync(data, ct);
        await context.Response.Body.FlushAsync(ct);
    }

    public void Abort() => context.Abort();
}

/// <summary>Swallows the response: the exchange is recorded, nobody waits for it.</summary>
public sealed class NullSink : IResponseSink
{
    public Task StartAsync(int status, string? reason, IEnumerable<KeyValuePair<string, string>> headers, long? contentLength) => Task.CompletedTask;
    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => Task.CompletedTask;
    public void Abort() { }
}

/// <summary>Reads one stream after another.</summary>
public sealed class ConcatStream(params Stream[] streams) : Stream
{
    private int _index;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public long BytesRead { get; private set; }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (_index < streams.Length)
        {
            var read = await streams[_index].ReadAsync(buffer, ct);
            if (read > 0)
            {
                BytesRead += read;
                return read;
            }

            _index++;
        }

        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
