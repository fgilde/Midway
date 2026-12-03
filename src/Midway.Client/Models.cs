using System.Text.Json.Serialization;

namespace Midway.Client;

/// <summary>How a listener treats what arrives on its port.</summary>
public static class ListenerModes
{
    /// <summary>Forward everything to <see cref="Listener.Target"/>, a base URL.</summary>
    public const string Reverse = "reverse";

    /// <summary>A classic HTTP proxy: absolute-form requests and <c>CONNECT</c>.</summary>
    public const string Forward = "forward";

    /// <summary>Answer every request itself with <see cref="Listener.Response"/>.</summary>
    public const string Capture = "capture";
}

/// <summary>A port Midway listens on.</summary>
public sealed class Listener
{
    /// <summary>Slug of the name, unique. Assigned by the server when empty.</summary>
    public string Id { get; set; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; set; } = "";

    /// <summary>One of <see cref="ListenerModes"/>.</summary>
    public string Mode { get; set; } = ListenerModes.Reverse;

    /// <summary>Port; 0 lets Midway pick a free one (the actual port is reported back).</summary>
    public int Port { get; set; }

    /// <summary><c>0.0.0.0</c> for all interfaces or <c>127.0.0.1</c> for this machine only.</summary>
    public string Bind { get; set; } = "0.0.0.0";

    /// <summary>Base URL requests are forwarded to (reverse mode).</summary>
    public string? Target { get; set; }

    /// <summary>Forward mode: decrypt HTTPS with Midway's CA instead of tunnelling it blind.</summary>
    public bool DecryptHttps { get; set; } = true;

    /// <summary>Capture mode: the answer to every request.</summary>
    public CaptureResponse? Response { get; set; }

    /// <summary>True while the listener accepts connections.</summary>
    public bool Running { get; set; }

    /// <summary><c>config</c> (from the environment or app host) or <c>user</c> (created in the UI).</summary>
    public string Source { get; set; } = "user";

    /// <summary>Last start error, e.g. a port that is already taken.</summary>
    public string? Error { get; set; }
}

/// <summary>The answer a capture listener gives.</summary>
public sealed class CaptureResponse
{
    /// <summary>HTTP status code.</summary>
    public int Status { get; set; } = 200;

    /// <summary>Content type of <see cref="Body"/>.</summary>
    public string ContentType { get; set; } = "application/json";

    /// <summary>Response body.</summary>
    public string Body { get; set; } = "{\"ok\":true}";

    /// <summary>Extra response headers as <c>[name, value]</c> pairs.</summary>
    public List<string[]> Headers { get; set; } = [];
}

/// <summary>Kinds of exchange.</summary>
public static class ExchangeKinds
{
    /// <summary>A request and its response.</summary>
    public const string Http = "http";

    /// <summary>A websocket connection and its frames.</summary>
    public const string WebSocket = "websocket";

    /// <summary>A CONNECT tunnel Midway did not decrypt.</summary>
    public const string Tunnel = "tunnel";
}

/// <summary>Where an exchange is in its life.</summary>
public static class ExchangeStates
{
    /// <summary>Sent upstream, no answer yet.</summary>
    public const string Pending = "pending";

    /// <summary>Held at a breakpoint before it went upstream.</summary>
    public const string PausedRequest = "pausedRequest";

    /// <summary>Held at a breakpoint before the answer went back.</summary>
    public const string PausedResponse = "pausedResponse";

    /// <summary>Answered by upstream.</summary>
    public const string Completed = "completed";

    /// <summary>Answered by a mock, upstream was never called.</summary>
    public const string Mocked = "mocked";

    /// <summary>Upstream could not be reached or failed.</summary>
    public const string Failed = "failed";

    /// <summary>Dropped on purpose, by a rule or at a breakpoint.</summary>
    public const string Aborted = "aborted";

    /// <summary>True when the exchange will not change any more.</summary>
    public static bool IsFinal(string state) =>
        state is Completed or Mocked or Failed or Aborted;
}

/// <summary>One recorded exchange as it appears in lists.</summary>
public class ExchangeSummary
{
    /// <summary>Running number, unique per Midway process.</summary>
    public long Id { get; set; }

    /// <summary>When the request arrived.</summary>
    public DateTimeOffset Time { get; set; }

    /// <summary>Id of the listener it came in on.</summary>
    public string Listener { get; set; } = "";

    /// <summary>One of <see cref="ExchangeKinds"/>.</summary>
    public string Kind { get; set; } = ExchangeKinds.Http;

    /// <summary>One of <see cref="ExchangeStates"/>.</summary>
    public string State { get; set; } = ExchangeStates.Pending;

    /// <summary>Request method.</summary>
    public string Method { get; set; } = "";

    /// <summary>The URL sent upstream, after redirects by rules.</summary>
    public string Url { get; set; } = "";

    /// <summary><c>http</c>, <c>https</c>, <c>ws</c> or <c>wss</c>.</summary>
    public string Scheme { get; set; } = "";

    /// <summary>Upstream host and port.</summary>
    public string Host { get; set; } = "";

    /// <summary>Path of <see cref="Url"/>.</summary>
    public string Path { get; set; } = "";

    /// <summary>Query string of <see cref="Url"/>, with its <c>?</c>.</summary>
    public string Query { get; set; } = "";

    /// <summary>Response status, null until there is one.</summary>
    public int? Status { get; set; }

    /// <summary>Total duration, null while pending.</summary>
    public double? DurationMs { get; set; }

    /// <summary>Request body size in bytes.</summary>
    public long RequestSize { get; set; }

    /// <summary>Response body size in bytes.</summary>
    public long? ResponseSize { get; set; }

    /// <summary>Request content type.</summary>
    public string? RequestContentType { get; set; }

    /// <summary>Response content type.</summary>
    public string? ResponseContentType { get; set; }

    /// <summary>Address of the caller.</summary>
    public string? ClientIp { get; set; }

    /// <summary>Why the exchange failed, when it did.</summary>
    public string? Error { get; set; }

    /// <summary>Labels set by <c>tag</c> rules.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Highlight colour set by a <c>tag</c> rule.</summary>
    public string? Color { get; set; }

    /// <summary>Ids of the rules that matched.</summary>
    public List<string> RuleHits { get; set; } = [];

    /// <summary>True when a rule or a breakpoint edit changed the request or response.</summary>
    public bool Modified { get; set; }

    /// <summary>W3C trace id from the <c>traceparent</c> header.</summary>
    public string? TraceId { get; set; }

    /// <summary>The earlier exchange this one repeats (a client retry), if any.</summary>
    public long? RetryOf { get; set; }

    /// <summary>Number of websocket frames.</summary>
    public int Frames { get; set; }
}

/// <summary>One recorded exchange with everything that is known about it.</summary>
public sealed class Exchange : ExchangeSummary
{
    /// <summary>The URL as the client sent it to Midway.</summary>
    public string OriginalUrl { get; set; } = "";

    /// <summary>The request as it went upstream.</summary>
    public RequestMessage Request { get; set; } = new();

    /// <summary>The response as it went back, null until there is one.</summary>
    public ResponseMessage? Response { get; set; }

    /// <summary>When each step happened.</summary>
    public Timings Timings { get; set; } = new();

    /// <summary>The caller.</summary>
    public ClientInfo Client { get; set; } = new();

    /// <summary>TLS details when Midway decrypted HTTPS.</summary>
    public TlsInfo? Tls { get; set; }

    /// <summary>What rules and breakpoint edits changed.</summary>
    public List<Modification> Modifications { get; set; } = [];

    /// <summary>Websocket frames, oldest first.</summary>
    public List<Frame> FrameList { get; set; } = [];
}

/// <summary>A request.</summary>
public sealed class RequestMessage
{
    /// <summary>Method.</summary>
    public string Method { get; set; } = "GET";

    /// <summary>Absolute URL.</summary>
    public string Url { get; set; } = "";

    /// <summary>e.g. <c>HTTP/1.1</c>.</summary>
    public string HttpVersion { get; set; } = "HTTP/1.1";

    /// <summary>Headers as <c>[name, value]</c> pairs, in order.</summary>
    public List<string[]> Headers { get; set; } = [];

    /// <summary>Body.</summary>
    public Body Body { get; set; } = new();

    /// <summary>First value of a header, case-insensitive.</summary>
    public string? Header(string name) => Headers.FirstOrDefault(h => string.Equals(h[0], name, StringComparison.OrdinalIgnoreCase))?[1];
}

/// <summary>A response.</summary>
public sealed class ResponseMessage
{
    /// <summary>Status code.</summary>
    public int Status { get; set; }

    /// <summary>Reason phrase.</summary>
    public string? Reason { get; set; }

    /// <summary>e.g. <c>HTTP/1.1</c>.</summary>
    public string HttpVersion { get; set; } = "HTTP/1.1";

    /// <summary>Headers as <c>[name, value]</c> pairs, in order.</summary>
    public List<string[]> Headers { get; set; } = [];

    /// <summary>Body.</summary>
    public Body Body { get; set; } = new();

    /// <summary>First value of a header, case-insensitive.</summary>
    public string? Header(string name) => Headers.FirstOrDefault(h => string.Equals(h[0], name, StringComparison.OrdinalIgnoreCase))?[1];
}

/// <summary>A message body, ready to display.</summary>
public sealed class Body
{
    /// <summary>Size in bytes as transferred.</summary>
    public long Size { get; set; }

    /// <summary>Content type.</summary>
    public string? ContentType { get; set; }

    /// <summary><c>Content-Encoding</c>, e.g. <c>gzip</c>.</summary>
    public string? Encoding { get; set; }

    /// <summary>True when Midway inflated the body for display.</summary>
    public bool Decoded { get; set; }

    /// <summary>The body as text when it is valid UTF-8.</summary>
    public string? Text { get; set; }

    /// <summary>The body as Base64 when it is not text.</summary>
    public string? Base64 { get; set; }

    /// <summary>True when only the first part of the body was kept.</summary>
    public bool Truncated { get; set; }

    /// <summary>The parts of a multipart body.</summary>
    public List<BodyPart>? Parts { get; set; }
}

/// <summary>One part of a multipart body.</summary>
public sealed class BodyPart
{
    /// <summary>Form field name.</summary>
    public string? Name { get; set; }

    /// <summary>File name of an upload.</summary>
    public string? FileName { get; set; }

    /// <summary>Content type.</summary>
    public string? ContentType { get; set; }

    /// <summary>Size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Part headers as <c>[name, value]</c> pairs.</summary>
    public List<string[]> Headers { get; set; } = [];

    /// <summary>Content as text when it is valid UTF-8.</summary>
    public string? Text { get; set; }

    /// <summary>Content as Base64 when it is not text.</summary>
    public string? Base64 { get; set; }
}

/// <summary>When each step of an exchange happened.</summary>
public sealed class Timings
{
    /// <summary>Request arrived.</summary>
    public DateTimeOffset Received { get; set; }

    /// <summary>Time spent at a request breakpoint.</summary>
    public double RequestPausedMs { get; set; }

    /// <summary>Request went upstream.</summary>
    public DateTimeOffset? UpstreamStart { get; set; }

    /// <summary>Upstream answered with headers.</summary>
    public DateTimeOffset? UpstreamHeaders { get; set; }

    /// <summary>Time spent at a response breakpoint.</summary>
    public double ResponsePausedMs { get; set; }

    /// <summary>Exchange finished.</summary>
    public DateTimeOffset? Completed { get; set; }
}

/// <summary>The caller of an exchange.</summary>
public sealed class ClientInfo
{
    /// <summary>IP address.</summary>
    public string? Ip { get; set; }

    /// <summary>Source port.</summary>
    public int Port { get; set; }
}

/// <summary>TLS details of a decrypted connection.</summary>
public sealed class TlsInfo
{
    /// <summary>Protocol version.</summary>
    public string? Version { get; set; }

    /// <summary>Server name the client asked for.</summary>
    public string? Sni { get; set; }
}

/// <summary>A change a rule or a breakpoint edit made.</summary>
public sealed class Modification
{
    /// <summary>The rule, null for an edit at a breakpoint.</summary>
    public string? RuleId { get; set; }

    /// <summary>Rule name, or <c>breakpoint</c>.</summary>
    public string? RuleName { get; set; }

    /// <summary><c>request</c> or <c>response</c>.</summary>
    public string Phase { get; set; } = "request";

    /// <summary>What changed, for people.</summary>
    public string Description { get; set; } = "";
}

/// <summary>A websocket frame.</summary>
public sealed class Frame
{
    /// <summary>When it passed through.</summary>
    public DateTimeOffset Time { get; set; }

    /// <summary><c>up</c> (client to server) or <c>down</c>.</summary>
    public string Direction { get; set; } = "up";

    /// <summary><c>text</c>, <c>binary</c> or <c>close</c>.</summary>
    public string Type { get; set; } = "text";

    /// <summary>Payload size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>Text payload.</summary>
    public string? Text { get; set; }

    /// <summary>Binary payload.</summary>
    public string? Base64 { get; set; }
}

/// <summary>Midway's runtime settings.</summary>
public sealed class Settings
{
    /// <summary>Exchanges kept in memory; the oldest go first.</summary>
    public int MaxExchanges { get; set; } = 5000;

    /// <summary>Bytes of each body that are stored. Bodies are always forwarded in full.</summary>
    public int MaxBodyBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Pause every request.</summary>
    public bool BreakAll { get; set; }

    /// <summary>A paused exchange continues unchanged after this many seconds; 0 waits forever.</summary>
    public int BreakpointTimeoutSeconds { get; set; } = 120;

    /// <summary>Accept any certificate from upstream (development certificates).</summary>
    public bool IgnoreUpstreamCertificateErrors { get; set; } = true;

    /// <summary>Store exchanges. When false Midway still proxies, but records nothing.</summary>
    public bool Recording { get; set; } = true;
}

/// <summary>What Midway says about itself.</summary>
public sealed class MidwayInfo
{
    /// <summary>Title of this instance.</summary>
    public string Name { get; set; } = "Midway";

    /// <summary>Build version.</summary>
    public string Version { get; set; } = "";

    /// <summary>Where rules, listeners, settings and the CA live.</summary>
    public string DataDir { get; set; } = "";

    /// <summary>The certificate authority Midway signs decrypted HTTPS with.</summary>
    public CaInfo? Ca { get; set; }

    /// <summary>Aspire dashboard to link trace ids to.</summary>
    public string? DashboardUrl { get; set; }
}

/// <summary>The CA certificate.</summary>
public sealed class CaInfo
{
    /// <summary>Subject.</summary>
    public string Subject { get; set; } = "";

    /// <summary>SHA-256 fingerprint.</summary>
    public string Fingerprint { get; set; } = "";

    /// <summary>Expiry.</summary>
    public DateTimeOffset NotAfter { get; set; }
}

/// <summary>What to do with a paused exchange.</summary>
public sealed class ResumeRequest
{
    /// <summary><c>continue</c>, <c>abort</c> or <c>mock</c>.</summary>
    public string Action { get; set; } = "continue";

    /// <summary>Edited request (request breakpoints).</summary>
    public RequestEdit? Request { get; set; }

    /// <summary>Edited response (response breakpoints), or the mock to answer with.</summary>
    public ResponseEdit? Response { get; set; }
}

/// <summary>A request as edited by hand. Null fields stay as they were.</summary>
public sealed class RequestEdit
{
    /// <summary>Method.</summary>
    public string? Method { get; set; }

    /// <summary>Absolute URL.</summary>
    public string? Url { get; set; }

    /// <summary>Headers, replacing all of them.</summary>
    public List<string[]>? Headers { get; set; }

    /// <summary>Body text, replacing the body.</summary>
    public string? Body { get; set; }
}

/// <summary>A response as edited by hand. Null fields stay as they were.</summary>
public sealed class ResponseEdit
{
    /// <summary>Status code.</summary>
    public int? Status { get; set; }

    /// <summary>Headers, replacing all of them.</summary>
    public List<string[]>? Headers { get; set; }

    /// <summary>Body text, replacing the body.</summary>
    public string? Body { get; set; }
}

/// <summary>A hand-made request to send through Midway.</summary>
public sealed class ComposeRequest
{
    /// <summary>Listener whose rules and recording apply; null = none in particular.</summary>
    public string? Listener { get; set; }

    /// <summary>Method.</summary>
    public string Method { get; set; } = "GET";

    /// <summary>Absolute URL.</summary>
    public string Url { get; set; } = "";

    /// <summary>Headers as <c>[name, value]</c> pairs.</summary>
    public List<string[]> Headers { get; set; } = [];

    /// <summary>Body text.</summary>
    public string? Body { get; set; }
}

/// <summary>Result of parsing an expression.</summary>
public sealed class ParseResult
{
    /// <summary>True when the expression is valid.</summary>
    public bool Ok { get; set; }

    /// <summary>The syntax tree; null for an empty expression or an error.</summary>
    public Expressions.ExprNode? Ast { get; set; }

    /// <summary>The expression written the canonical way.</summary>
    public string? Normalized { get; set; }

    /// <summary>What is wrong, when it is.</summary>
    public ParseError? Error { get; set; }

    /// <summary>Things that parse but probably are not meant, e.g. an unknown field searched as text.</summary>
    public List<string> Warnings { get; set; } = [];
}

/// <summary>A parse error.</summary>
public sealed class ParseError
{
    /// <summary>What is wrong.</summary>
    public string Message { get; set; } = "";

    /// <summary>Character offset in the expression.</summary>
    public int Position { get; set; }
}

/// <summary>An event from Midway's live stream.</summary>
/// <param name="Type">Event type, e.g. <c>exchange</c>.</param>
/// <param name="Data">Its JSON payload.</param>
public sealed record MidwayEvent(string Type, System.Text.Json.JsonElement Data);

internal static class HeaderListExtensions
{
    public static string? Get(this IEnumerable<string[]> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h[0], name, StringComparison.OrdinalIgnoreCase))?[1];
}

/// <summary>Serializer settings every part of Midway shares.</summary>
public static class MidwayJson
{
    /// <summary>camelCase, enums as strings, case-insensitive reading.</summary>
    public static System.Text.Json.JsonSerializerOptions Options { get; } = Create();

    private static System.Text.Json.JsonSerializerOptions Create()
    {
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
        options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
#if NET9_0_OR_GREATER
        options.AllowOutOfOrderMetadataProperties = true;
#endif
        return options;
    }
}
