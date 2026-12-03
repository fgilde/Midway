using System.Buffers;
using System.IO.Pipelines;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Midway.Client;
using Midway.Server.Certificates;
using Midway.Server.Infrastructure;
using Midway.Server.Listeners;
using Midway.Server.Store;

namespace Midway.Server.Proxy;

/// <summary>
/// Connection middleware of forward listeners. A <c>CONNECT host:port</c> is answered here, below
/// HTTP: either Midway decrypts the TLS that follows with a certificate from its CA and hands the
/// plain connection back to Kestrel (so every request inside is an ordinary exchange), or it
/// tunnels the bytes blind and records the tunnel. Anything else passes through untouched.
/// </summary>
public sealed class ConnectHandler(ExchangeStore store, CertificateAuthority ca)
{
    public const string AuthorityItem = "midway.connect.authority";
    public const string TlsItem = "midway.connect.tls";

    private static readonly byte[] ConnectPrefix = "CONNECT "u8.ToArray();
    private static readonly byte[] HeaderEnd = "\r\n\r\n"u8.ToArray();
    private const int MaxHeaderBytes = 16 * 1024;

    public Func<ConnectionDelegate, ConnectionDelegate> Middleware(ListenerRuntime listener) => next => async connection =>
    {
        var input = connection.Transport.Input;
        ReadResult result;
        while (true)
        {
            result = await input.ReadAsync(connection.ConnectionClosed);
            if (result.Buffer.Length >= ConnectPrefix.Length || result.IsCompleted) break;
            input.AdvanceTo(result.Buffer.Start, result.Buffer.End);
        }

        if (!StartsWith(result.Buffer, ConnectPrefix))
        {
            input.AdvanceTo(result.Buffer.Start, result.Buffer.Start);
            await next(connection);
            return;
        }

        // Read the whole CONNECT request head.
        SequencePosition? end;
        while ((end = Find(result.Buffer, HeaderEnd)) is null)
        {
            if (result.IsCompleted || result.Buffer.Length > MaxHeaderBytes) return;
            input.AdvanceTo(result.Buffer.Start, result.Buffer.End);
            result = await input.ReadAsync(connection.ConnectionClosed);
        }

        var head = Encoding.ASCII.GetString(result.Buffer.Slice(0, end.Value).ToArray());
        input.AdvanceTo(end.Value);
        var authority = head.Split("\r\n")[0].Split(' ') is { Length: >= 2 } parts ? parts[1] : "";
        if (!TrySplit(authority, out var host, out var port))
        {
            await WriteAsync(connection, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n");
            return;
        }

        var def = listener.Definition;
        if (def.DecryptHttps && await PeeksTlsAsync(connection))
            await DecryptAsync(connection, next, listener, host, port);
        else
            await TunnelAsync(connection, def, host, port);
    };

    private async Task<bool> PeeksTlsAsync(ConnectionContext connection)
    {
        await WriteAsync(connection, "HTTP/1.1 200 Connection Established\r\n\r\n");
        var input = connection.Transport.Input;
        var result = await input.ReadAsync(connection.ConnectionClosed);
        var isTls = !result.Buffer.IsEmpty && result.Buffer.FirstSpan[0] == 0x16; // TLS handshake record
        input.AdvanceTo(result.Buffer.Start, result.Buffer.Start);
        return isTls;
    }

    private async Task DecryptAsync(ConnectionContext connection, ConnectionDelegate next, ListenerRuntime listener, string host, int port)
    {
        var transport = connection.Transport;
        var stream = new DuplexStream(transport.Input.AsStream(), transport.Output.AsStream());
        var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateSelectionCallback = (_, sni) => ca.ForHost(string.IsNullOrEmpty(sni) ? host : sni),
                ApplicationProtocols = [SslApplicationProtocol.Http11],
                ClientCertificateRequired = false,
            }, connection.ConnectionClosed);
        }
        catch (Exception e) when (e is AuthenticationException or IOException or OperationCanceledException)
        {
            var record = NewTunnelRecord(listener.Definition, connection, host, port);
            store.Add(record);
            lock (record.Sync)
            {
                record.State = ExchangeStates.Failed;
                var why = e is OperationCanceledException ? "the client hung up during the handshake" : e.InnerException?.Message ?? e.Message;
                record.Error = $"TLS handshake failed — does the client trust Midway's CA? ({why})";
                record.Completed = DateTimeOffset.UtcNow;
            }

            store.Changed(record);
            await ssl.DisposeAsync();
            return;
        }

        connection.Items[AuthorityItem] = port == 443 ? host : $"{host}:{port}";
        connection.Items[TlsItem] = new TlsInfo { Version = ssl.SslProtocol.ToString(), Sni = ssl.TargetHostName };
        connection.Transport = new DuplexPipe(PipeReader.Create(ssl), PipeWriter.Create(ssl));
        await using (ssl)
        {
            await next(connection);
        }
    }

    private async Task TunnelAsync(ConnectionContext connection, Listener def, string host, int port)
    {
        var record = NewTunnelRecord(def, connection, host, port);
        store.Add(record);

        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, connection.ConnectionClosed);
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            Finish(record, ExchangeStates.Failed, $"{host}:{port}: {e.Message}", 0, 0);
            connection.Abort();
            return;
        }

        if (!def.DecryptHttps) await WriteAsync(connection, "HTTP/1.1 200 Connection Established\r\n\r\n");
        lock (record.Sync)
        {
            record.Status = 200;
            record.Reason = "Connection Established";
            record.UpstreamStart = record.UpstreamHeaders = DateTimeOffset.UtcNow;
        }

        store.Changed(record);

        var network = tcp.GetStream();
        var client = new DuplexStream(connection.Transport.Input.AsStream(), connection.Transport.Output.AsStream());
        long up = 0, down = 0;
        using var done = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed);
        var a = CopyAsync(client, network, n => up += n, done.Token);
        var b = CopyAsync(network, client, n => down += n, done.Token);
        await Task.WhenAny(a, b);
        await done.CancelAsync();
        Finish(record, ExchangeStates.Completed, null, up, down);
    }

    private static async Task CopyAsync(Stream from, Stream to, Action<int> counted, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, ct)) > 0)
            {
                counted(read);
                await to.WriteAsync(buffer.AsMemory(0, read), ct);
                await to.FlushAsync(ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    private static ExchangeRecord NewTunnelRecord(Listener def, ConnectionContext connection, string host, int port)
    {
        var remote = connection.RemoteEndPoint as System.Net.IPEndPoint;
        return new ExchangeRecord
        {
            Listener = def.Id,
            Kind = ExchangeKinds.Tunnel,
            Method = "CONNECT",
            OriginalUrl = $"{host}:{port}",
            Uri = new Uri(port == 443 ? $"https://{host}/" : $"https://{host}:{port}/"),
            ClientIp = remote is null ? null : (remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address).ToString(),
            ClientPort = remote?.Port ?? 0,
        };
    }

    private void Finish(ExchangeRecord record, string state, string? error, long up, long down)
    {
        lock (record.Sync)
        {
            record.State = state;
            record.Error = error;
            record.Completed = DateTimeOffset.UtcNow;
            record.SetRequestBody([], up, false);
            record.SetResponseBody([], down, false);
        }

        store.Changed(record);
    }

    private static bool TrySplit(string authority, out string host, out int port)
    {
        host = authority;
        port = 443;
        var colon = authority.LastIndexOf(':');
        if (colon > 0 && !authority.EndsWith(']'))
        {
            host = authority[..colon];
            if (!int.TryParse(authority[(colon + 1)..], out port)) return false;
        }

        host = host.Trim('[', ']');
        return host.Length > 0 && port is > 0 and < 65536;
    }

    private static async Task WriteAsync(ConnectionContext connection, string text)
    {
        await connection.Transport.Output.WriteAsync(Encoding.ASCII.GetBytes(text), connection.ConnectionClosed);
        await connection.Transport.Output.FlushAsync(connection.ConnectionClosed);
    }

    private static bool StartsWith(ReadOnlySequence<byte> buffer, byte[] prefix)
    {
        if (buffer.Length < prefix.Length) return false;
        Span<byte> head = stackalloc byte[prefix.Length];
        buffer.Slice(0, prefix.Length).CopyTo(head);
        return head.SequenceEqual(prefix);
    }

    private static SequencePosition? Find(ReadOnlySequence<byte> buffer, byte[] needle)
    {
        var reader = new SequenceReader<byte>(buffer);
        return reader.TryReadTo(out ReadOnlySequence<byte> _, needle, advancePastDelimiter: true) ? reader.Position : null;
    }

    private sealed class DuplexPipe(PipeReader input, PipeWriter output) : IDuplexPipe
    {
        public PipeReader Input { get; } = input;
        public PipeWriter Output { get; } = output;
    }
}
