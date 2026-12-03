using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Midway.Client;
using Midway.Server.Store;

namespace Midway.Server.Har;

/// <summary>HAR 1.2 export and import (browsers' dev tools, Fiddler, Charles all speak it), plus Midway's own JSON.</summary>
public static class HarConverter
{
    public static string ToHar(IEnumerable<ExchangeRecord> records, string version)
    {
        var entries = new JsonArray();
        foreach (var record in records)
        {
            var e = record.ToDetail();
            if (e.Request is not { } request) continue;
            var total = e.DurationMs ?? 0;
            var wait = e.Timings is { UpstreamStart: { } s, UpstreamHeaders: { } h } ? (h - s).TotalMilliseconds : total;
            entries.Add(new JsonObject
            {
                ["startedDateTime"] = e.Time.ToString("O"),
                ["time"] = total,
                ["request"] = new JsonObject
                {
                    ["method"] = request.Method,
                    ["url"] = request.Url,
                    ["httpVersion"] = request.HttpVersion,
                    ["headers"] = Headers(request.Headers),
                    ["queryString"] = Query(e.Query),
                    ["cookies"] = new JsonArray(),
                    ["headersSize"] = -1,
                    ["bodySize"] = request.Body?.Size ?? 0,
                    ["postData"] = request.Body is { Size: > 0 } body
                        ? new JsonObject { ["mimeType"] = body.ContentType ?? "", ["text"] = body.Text ?? body.Base64 ?? "" }
                        : null,
                },
                ["response"] = new JsonObject
                {
                    ["status"] = e.Response?.Status ?? 0,
                    ["statusText"] = e.Response?.Reason ?? e.Error ?? "",
                    ["httpVersion"] = e.Response?.HttpVersion ?? "HTTP/1.1",
                    ["headers"] = Headers(e.Response?.Headers ?? []),
                    ["cookies"] = new JsonArray(),
                    ["content"] = new JsonObject
                    {
                        ["size"] = e.Response?.Body?.Size ?? 0,
                        ["mimeType"] = e.Response?.Body?.ContentType ?? "",
                        ["text"] = e.Response?.Body?.Text ?? e.Response?.Body?.Base64,
                        ["encoding"] = e.Response?.Body is { Text: null, Base64: not null } ? "base64" : null,
                    },
                    ["redirectURL"] = e.Response?.Headers.FirstOrDefault(p => p[0].Equals("Location", StringComparison.OrdinalIgnoreCase))?[1] ?? "",
                    ["headersSize"] = -1,
                    ["bodySize"] = e.Response?.Body?.Size ?? 0,
                },
                ["cache"] = new JsonObject(),
                ["timings"] = new JsonObject { ["send"] = 0, ["wait"] = Math.Round(wait, 1), ["receive"] = Math.Round(Math.Max(0, total - wait), 1) },
                ["_midway"] = new JsonObject { ["listener"] = e.Listener, ["state"] = e.State, ["tags"] = new JsonArray([.. e.Tags.Select(t => (JsonNode)t!)]) },
            });
        }

        var har = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["version"] = "1.2",
                ["creator"] = new JsonObject { ["name"] = "Midway", ["version"] = version },
                ["entries"] = entries,
            },
        };
        return har.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string ToJson(IEnumerable<ExchangeRecord> records) =>
        JsonSerializer.Serialize(records.Select(r => r.ToDetail()), new JsonSerializerOptions(MidwayJson.Options) { WriteIndented = true });

    /// <summary>Reads a HAR document or a Midway JSON export.</summary>
    public static List<ExchangeRecord> Import(string text)
    {
        var root = JsonNode.Parse(text);
        return root switch
        {
            JsonObject obj when obj["log"]?["entries"] is JsonArray entries => entries.OfType<JsonObject>().Select(FromHar).ToList(),
            JsonArray => (JsonSerializer.Deserialize<List<Exchange>>(text, MidwayJson.Options) ?? []).Select(FromExchange).ToList(),
            _ => throw new FormatException("neither a HAR document nor a Midway export"),
        };
    }

    private static ExchangeRecord FromHar(JsonObject entry)
    {
        var request = entry["request"]!.AsObject();
        var response = entry["response"]?.AsObject();
        var time = DateTimeOffset.TryParse((string?)entry["startedDateTime"], out var t) ? t : DateTimeOffset.UtcNow;
        var url = (string?)request["url"] ?? "http://localhost/";
        var record = new ExchangeRecord
        {
            Time = time,
            Listener = "import",
            Method = (string?)request["method"] ?? "GET",
            OriginalUrl = url,
            Uri = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : new Uri("http://localhost/"),
            HttpVersion = (string?)request["httpVersion"] ?? "HTTP/1.1",
            RequestHeaders = Pairs(request["headers"]),
            State = ExchangeStates.Completed,
        };
        var post = Encoding.UTF8.GetBytes((string?)request["postData"]?["text"] ?? "");
        record.SetRequestBody(post, post.Length, false);

        if (response is not null && ((int?)response["status"] ?? 0) > 0)
        {
            record.Status = (int)response["status"]!;
            record.Reason = (string?)response["statusText"];
            record.ResponseHttpVersion = (string?)response["httpVersion"] ?? "HTTP/1.1";
            record.ResponseHeaders = Pairs(response["headers"]);
            var content = response["content"];
            var text = (string?)content?["text"] ?? "";
            var bytes = (string?)content?["encoding"] == "base64" ? Convert.FromBase64String(text) : Encoding.UTF8.GetBytes(text);
            // HAR content is already decoded: drop the encoding header so the bytes read as they are.
            record.ResponseHeaders.RemoveAll(h => h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
            record.SetResponseBody(bytes, bytes.Length, false);
        }
        else
        {
            record.State = ExchangeStates.Failed;
        }

        record.Completed = time.AddMilliseconds((double?)entry["time"] ?? 0);
        return record;
    }

    private static ExchangeRecord FromExchange(Exchange e)
    {
        var record = new ExchangeRecord
        {
            Time = e.Time,
            Listener = string.IsNullOrEmpty(e.Listener) ? "import" : e.Listener,
            Kind = e.Kind,
            State = ExchangeStates.IsFinal(e.State) ? e.State : ExchangeStates.Aborted,
            Method = e.Method,
            OriginalUrl = e.OriginalUrl ?? e.Url,
            Uri = Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) ? uri : new Uri("http://localhost/"),
            RequestHeaders = Pairs(e.Request?.Headers),
            ClientIp = e.ClientIp,
            Error = e.Error,
            Color = e.Color,
            TraceId = e.TraceId,
            Completed = e.DurationMs is { } ms ? e.Time.AddMilliseconds(ms) : null,
        };
        record.Tags.AddRange(e.Tags);
        var requestBody = Bytes(e.Request?.Body);
        record.SetRequestBody(requestBody, e.Request?.Body?.Size ?? requestBody.Length, e.Request?.Body?.Truncated ?? false);
        if (e.Response is { } response)
        {
            record.Status = response.Status;
            record.Reason = response.Reason;
            record.ResponseHeaders = Pairs(response.Headers);
            record.ResponseHeaders.RemoveAll(h => h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
            var bytes = Bytes(response.Body);
            record.SetResponseBody(bytes, response.Body?.Size ?? bytes.Length, response.Body?.Truncated ?? false);
        }

        record.Frames.AddRange(e.FrameList ?? []);
        record.FrameCount = record.Frames.Count;
        return record;
    }

    /// <summary>Exported bodies are decoded text or base64; either way the bytes are stored without content encoding.</summary>
    private static byte[] Bytes(Body? body) =>
        body?.Text is { } text ? Encoding.UTF8.GetBytes(text)
        : body?.Base64 is { } b64 ? Convert.FromBase64String(b64)
        : [];

    private static JsonArray Headers(IEnumerable<string[]> headers) =>
        new([.. headers.Select(h => (JsonNode)new JsonObject { ["name"] = h[0], ["value"] = h.Length > 1 ? h[1] : "" })]);

    private static JsonArray Query(string query) =>
        new([.. query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var pair = p.Split('=', 2);
            return (JsonNode)new JsonObject { ["name"] = Uri.UnescapeDataString(pair[0]), ["value"] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : "" };
        })]);

    private static List<KeyValuePair<string, string>> Pairs(JsonNode? headers) =>
        headers is JsonArray array
            ? array.OfType<JsonObject>().Select(h => new KeyValuePair<string, string>((string?)h["name"] ?? "", (string?)h["value"] ?? ""))
                .Where(h => !h.Key.StartsWith(':')).ToList()
            : [];

    private static List<KeyValuePair<string, string>> Pairs(List<string[]>? headers) =>
        headers?.Where(h => h.Length >= 2).Select(h => new KeyValuePair<string, string>(h[0], h[1])).ToList() ?? [];
}
