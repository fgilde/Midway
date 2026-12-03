using System.Text.Json;
using Midway.Client;
using Midway.Client.Expressions;
using Midway.Server.Bodies;

namespace Midway.Server.Store;

/// <summary>
/// One exchange as Midway keeps it: raw bytes, mutable while it runs. Every change happens under
/// <see cref="Sync"/>, and readers take snapshots (<see cref="ToSummary"/>, <see cref="ToDetail"/>)
/// under the same lock.
/// </summary>
public sealed class ExchangeRecord : IExchangeView
{
    public Lock Sync { get; } = new();

    public long Id { get; set; }
    public DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;
    public string Listener { get; init; } = "";
    public string Kind { get; set; } = ExchangeKinds.Http;
    public string State { get; set; } = ExchangeStates.Pending;

    public string Method { get; set; } = "GET";
    public string OriginalUrl { get; set; } = "";
    public Uri Uri { get; set; } = new("http://localhost/");
    public string HttpVersion { get; set; } = "HTTP/1.1";
    public List<KeyValuePair<string, string>> RequestHeaders { get; set; } = [];
    public byte[] RequestBody { get; private set; } = [];
    public long RequestSize { get; private set; }
    public bool RequestTruncated { get; private set; }

    public int? Status { get; set; }
    public string? Reason { get; set; }
    public string ResponseHttpVersion { get; set; } = "HTTP/1.1";
    public List<KeyValuePair<string, string>> ResponseHeaders { get; set; } = [];
    public byte[]? ResponseBody { get; private set; }
    public long? ResponseSize { get; private set; }
    public bool ResponseTruncated { get; private set; }

    public string? ClientIp { get; init; }
    public int ClientPort { get; init; }
    public TlsInfo? Tls { get; set; }
    public string? Error { get; set; }
    public List<string> Tags { get; } = [];
    public string? Color { get; set; }
    public List<string> RuleHits { get; } = [];
    public List<Modification> Modifications { get; } = [];
    public string? TraceId { get; set; }
    public long? RetryOf { get; set; }
    public List<Frame> Frames { get; } = [];
    public int FrameCount { get; set; }

    public DateTimeOffset? UpstreamStart { get; set; }
    public DateTimeOffset? UpstreamHeaders { get; set; }
    public DateTimeOffset? Completed { get; set; }
    public double RequestPausedMs { get; set; }
    public double ResponsePausedMs { get; set; }

    private string? _requestText, _responseText;
    private bool _requestTextDone, _responseTextDone;
    private JsonElement? _requestJson, _responseJson;
    private bool _requestJsonDone, _responseJsonDone;

    public void SetRequestBody(byte[] stored, long size, bool truncated)
    {
        RequestBody = stored;
        RequestSize = size;
        RequestTruncated = truncated;
        _requestTextDone = _requestJsonDone = false;
    }

    public void SetResponseBody(byte[] stored, long size, bool truncated)
    {
        ResponseBody = stored;
        ResponseSize = size;
        ResponseTruncated = truncated;
        _responseTextDone = _responseJsonDone = false;
    }

    public void Modified(string? ruleId, string? ruleName, string phase, string description) =>
        Modifications.Add(new Modification { RuleId = ruleId, RuleName = ruleName, Phase = phase, Description = description });

    // ---- IExchangeView --------------------------------------------------------------------

    public string Url => Uri.AbsoluteUri;
    public string Host => Uri.IsDefaultPort ? Uri.Host : $"{Uri.Host}:{Uri.Port}";
    public string Path => Uri.AbsolutePath;
    public string Query => Uri.Query;
    public string Scheme => Kind == ExchangeKinds.WebSocket ? (Uri.Scheme == "https" ? "wss" : "ws") : Uri.Scheme;
    public double? DurationMs => Completed is { } done ? Math.Round((done - Time).TotalMilliseconds, 1) : null;
    public string? RequestContentType => Header(RequestHeaders, "Content-Type");
    public string? ResponseContentType => Header(ResponseHeaders, "Content-Type");
    IReadOnlyList<string> IExchangeView.Tags => Tags;
    IEnumerable<KeyValuePair<string, string>> IExchangeView.RequestHeaders => RequestHeaders;
    IEnumerable<KeyValuePair<string, string>> IExchangeView.ResponseHeaders => ResponseHeaders;

    public string? RequestBodyText
    {
        get
        {
            if (!_requestTextDone)
            {
                _requestText = BodyCodec.Text(RequestBody, Header(RequestHeaders, "Content-Encoding"), RequestTruncated);
                _requestTextDone = true;
            }

            return _requestText;
        }
    }

    public string? ResponseBodyText
    {
        get
        {
            if (ResponseBody is null) return null;
            if (!_responseTextDone)
            {
                _responseText = BodyCodec.Text(ResponseBody, Header(ResponseHeaders, "Content-Encoding"), ResponseTruncated);
                _responseTextDone = true;
            }

            return _responseText;
        }
    }

    public JsonElement? RequestJson
    {
        get
        {
            if (!_requestJsonDone) { _requestJson = ExchangeView.TryParse(RequestBodyText); _requestJsonDone = true; }
            return _requestJson;
        }
    }

    public JsonElement? ResponseJson
    {
        get
        {
            if (!_responseJsonDone) { _responseJson = ExchangeView.TryParse(ResponseBodyText); _responseJsonDone = true; }
            return _responseJson;
        }
    }

    public static string? Header(IEnumerable<KeyValuePair<string, string>> headers, string name) =>
        headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    // ---- snapshots --------------------------------------------------------------------------

    public ExchangeSummary ToSummary()
    {
        lock (Sync)
        {
            var summary = new ExchangeSummary();
            Fill(summary);
            return summary;
        }
    }

    public Exchange ToDetail()
    {
        lock (Sync)
        {
            var detail = new Exchange
            {
                OriginalUrl = OriginalUrl,
                Request = new RequestMessage
                {
                    Method = Method, Url = Url, HttpVersion = HttpVersion, Headers = Pairs(RequestHeaders),
                    Body = BodyCodec.ToBody(RequestBody, RequestSize, RequestTruncated, RequestContentType, Header(RequestHeaders, "Content-Encoding")),
                },
                Response = Status is null ? null : new ResponseMessage
                {
                    Status = Status.Value, Reason = Reason, HttpVersion = ResponseHttpVersion, Headers = Pairs(ResponseHeaders),
                    Body = BodyCodec.ToBody(ResponseBody ?? [], ResponseSize ?? 0, ResponseTruncated, ResponseContentType, Header(ResponseHeaders, "Content-Encoding")),
                },
                Timings = new Timings
                {
                    Received = Time, RequestPausedMs = Math.Round(RequestPausedMs, 1), UpstreamStart = UpstreamStart,
                    UpstreamHeaders = UpstreamHeaders, ResponsePausedMs = Math.Round(ResponsePausedMs, 1), Completed = Completed,
                },
                Client = new ClientInfo { Ip = ClientIp, Port = ClientPort },
                Tls = Tls,
                Modifications = [.. Modifications],
                FrameList = [.. Frames],
            };
            Fill(detail);
            return detail;
        }
    }

    private void Fill(ExchangeSummary s)
    {
        s.Id = Id;
        s.Time = Time;
        s.Listener = Listener;
        s.Kind = Kind;
        s.State = State;
        s.Method = Method;
        s.Url = Url;
        s.Scheme = Scheme;
        s.Host = Host;
        s.Path = Path;
        s.Query = Query;
        s.Status = Status;
        s.DurationMs = DurationMs;
        s.RequestSize = RequestSize;
        s.ResponseSize = ResponseSize;
        s.RequestContentType = RequestContentType;
        s.ResponseContentType = ResponseContentType;
        s.ClientIp = ClientIp;
        s.Error = Error;
        s.Tags = [.. Tags];
        s.Color = Color;
        s.RuleHits = [.. RuleHits];
        s.Modified = Modifications.Count > 0;
        s.TraceId = TraceId;
        s.RetryOf = RetryOf;
        s.Frames = FrameCount;
    }

    private static List<string[]> Pairs(IEnumerable<KeyValuePair<string, string>> headers) =>
        headers.Select(h => new[] { h.Key, h.Value }).ToList();
}
