using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Midway.Client;
using Midway.Client.Expressions;
using Midway.Server.Bodies;
using Midway.Server.Store;

namespace Midway.Server.Rules;

/// <summary>What the actions of a phase decided beyond editing the message itself.</summary>
public sealed class PhaseOutcome
{
    public int DelayMs { get; set; }
    public bool Pause { get; set; }
    public RuleAction? Mock { get; set; }
    public string? MockRule { get; set; }
    public RuleAction? Fail { get; set; }
    public string? FailRule { get; set; }
}

/// <summary>Applies rule actions to an exchange. Called under the record's lock.</summary>
public static class RuleActions
{
    public static void ApplyRequest(ExchangeRecord rec, CompiledRule rule, RuleAction action, PhaseOutcome outcome, bool bodyTooLarge)
    {
        var r = rule.Rule;
        switch (action.Type)
        {
            case ActionTypes.Tag:
                Tag(rec, action);
                break;
            case ActionTypes.Redirect:
                var target = Redirect(action.Url!, rec.Uri);
                rec.Modified(r.Id, r.Name, Phases.Request, $"redirected {rec.Uri.GetLeftPart(UriPartial.Authority)} → {target.GetLeftPart(UriPartial.Path)}");
                rec.Uri = target;
                break;
            case ActionTypes.SetHeader:
                SetHeader(rec.RequestHeaders, action.Name!, action.Value ?? "");
                rec.Modified(r.Id, r.Name, Phases.Request, $"header {action.Name}: {action.Value}");
                break;
            case ActionTypes.RemoveHeader:
                if (rec.RequestHeaders.RemoveAll(h => h.Key.Equals(action.Name, StringComparison.OrdinalIgnoreCase)) > 0)
                    rec.Modified(r.Id, r.Name, Phases.Request, $"removed header {action.Name}");
                break;
            case ActionTypes.SetQuery:
                rec.Uri = SetQuery(rec.Uri, action.Name!, action.Value);
                rec.Modified(r.Id, r.Name, Phases.Request, action.Value is null ? $"removed ?{action.Name}" : $"?{action.Name}={action.Value}");
                break;
            case ActionTypes.ReplaceBody or ActionTypes.SetBody or ActionTypes.SetJson:
                if (bodyTooLarge)
                {
                    rec.Modified(r.Id, r.Name, Phases.Request, $"{action.Type} skipped: body larger than the storage limit");
                    break;
                }

                var body = EditBody(rec.RequestBody, rec.RequestHeaders, action, out var what);
                if (body is not null)
                {
                    rec.SetRequestBody(body, body.Length, false);
                    rec.Modified(r.Id, r.Name, Phases.Request, what);
                }

                break;
            case ActionTypes.Delay:
                outcome.DelayMs += action.Ms ?? 0;
                rec.Modified(r.Id, r.Name, Phases.Request, $"delayed {action.Ms} ms");
                break;
            case ActionTypes.Mock:
                outcome.Mock ??= action;
                outcome.MockRule ??= r.Name;
                break;
            case ActionTypes.Fail:
                outcome.Fail ??= action;
                outcome.FailRule ??= r.Name;
                break;
        }
    }

    public static void ApplyResponse(ExchangeRecord rec, CompiledRule rule, RuleAction action, PhaseOutcome outcome, bool bodyTooLarge)
    {
        var r = rule.Rule;
        switch (action.Type)
        {
            case ActionTypes.Tag:
                Tag(rec, action);
                break;
            case ActionTypes.SetStatus when action.Status is { } status:
                rec.Modified(r.Id, r.Name, Phases.Response, $"status {rec.Status} → {status}");
                rec.Status = status;
                rec.Reason = null;
                break;
            case ActionTypes.SetHeader:
                SetHeader(rec.ResponseHeaders, action.Name!, action.Value ?? "");
                rec.Modified(r.Id, r.Name, Phases.Response, $"header {action.Name}: {action.Value}");
                break;
            case ActionTypes.RemoveHeader:
                if (rec.ResponseHeaders.RemoveAll(h => h.Key.Equals(action.Name, StringComparison.OrdinalIgnoreCase)) > 0)
                    rec.Modified(r.Id, r.Name, Phases.Response, $"removed header {action.Name}");
                break;
            case ActionTypes.ReplaceBody or ActionTypes.SetBody or ActionTypes.SetJson:
                if (bodyTooLarge)
                {
                    rec.Modified(r.Id, r.Name, Phases.Response, $"{action.Type} skipped: body larger than the storage limit");
                    break;
                }

                var body = EditBody(rec.ResponseBody ?? [], rec.ResponseHeaders, action, out var what);
                if (body is not null)
                {
                    rec.SetResponseBody(body, body.Length, false);
                    rec.Modified(r.Id, r.Name, Phases.Response, what);
                }

                break;
            case ActionTypes.Delay:
                outcome.DelayMs += action.Ms ?? 0;
                rec.Modified(r.Id, r.Name, Phases.Response, $"delayed response {action.Ms} ms");
                break;
            case ActionTypes.Mock:
                outcome.Mock ??= action;
                outcome.MockRule ??= r.Name;
                break;
            case ActionTypes.Fail:
                outcome.Fail ??= action;
                outcome.FailRule ??= r.Name;
                break;
        }
    }

    private static void Tag(ExchangeRecord rec, RuleAction action)
    {
        if (!string.IsNullOrWhiteSpace(action.Label) && !rec.Tags.Contains(action.Label)) rec.Tags.Add(action.Label);
        if (!string.IsNullOrWhiteSpace(action.Color)) rec.Color = action.Color;
    }

    /// <summary>
    /// A redirect URL replaces scheme, host and port, and its path becomes a prefix of the request's
    /// path; the request's query stays (<c>http://staging:8080</c>, <c>http://other/v2</c>). A URL
    /// with its own query is taken exactly as it is.
    /// </summary>
    public static Uri Redirect(string url, Uri current)
    {
        var target = new Uri(url);
        if (target.Query.Length > 1) return target;
        var basePath = target.AbsolutePath.TrimEnd('/');
        return new UriBuilder(target.Scheme, target.Host, target.Port, basePath + current.AbsolutePath, current.Query).Uri;
    }

    public static Uri SetQuery(Uri uri, string name, string? value)
    {
        var pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Uri.UnescapeDataString(p.Split('=')[0]).Equals(name, StringComparison.Ordinal)).ToList();
        if (value is not null) pairs.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value));
        return new UriBuilder(uri) { Query = string.Join('&', pairs) }.Uri;
    }

    public static void SetHeader(List<KeyValuePair<string, string>> headers, string name, string value)
    {
        var index = headers.FindIndex(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        headers.RemoveAll(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        headers.Insert(index < 0 ? headers.Count : Math.Min(index, headers.Count), new(name, value));
    }

    /// <summary>Edits a body as text. A compressed body is inflated first and sent uncompressed.</summary>
    private static byte[]? EditBody(byte[] current, List<KeyValuePair<string, string>> headers, RuleAction action, out string what)
    {
        var encoding = ExchangeRecord.Header(headers, "Content-Encoding");
        var text = Encoding.UTF8.GetString(BodyCodec.Decode(current, encoding, out _));
        string next;
        switch (action.Type)
        {
            case ActionTypes.SetBody:
                next = action.Body ?? "";
                what = $"body replaced ({next.Length} chars)";
                if (!string.IsNullOrWhiteSpace(action.ContentType)) SetHeader(headers, "Content-Type", action.ContentType);
                break;
            case ActionTypes.ReplaceBody:
                next = action.Regex == true
                    ? Regex.Replace(text, action.Find!, action.Replace ?? "", RegexOptions.None, TimeSpan.FromSeconds(1))
                    : text.Replace(action.Find!, action.Replace ?? "", StringComparison.Ordinal);
                if (next == text)
                {
                    what = "";
                    return null;
                }

                what = $"body: '{action.Find}' → '{action.Replace}'";
                break;
            default:
                if (!TrySetJson(text, action.Path!, action.Value ?? "null", out next))
                {
                    what = "";
                    return null;
                }

                what = $"{action.Path} = {action.Value}";
                break;
        }

        headers.RemoveAll(h => h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase));
        return Encoding.UTF8.GetBytes(next);
    }

    private static bool TrySetJson(string text, string path, string literal, out string result)
    {
        result = text;
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        }
        catch (JsonException)
        {
            return false;
        }

        JsonNode? value;
        try
        {
            value = JsonNode.Parse(literal);
        }
        catch (JsonException)
        {
            value = JsonValue.Create(literal); // not a JSON literal: take it as a string
        }

        var segments = JsonPath.Segments(path);
        if (segments.Count == 0 || root is null) return false;

        var node = root;
        for (var i = 0; i < segments.Count - 1; i++)
        {
            var segment = segments[i];
            JsonNode? next;
            if (segment.Index is { } index)
            {
                if (node is not JsonArray array || index >= array.Count) return false;
                next = array[index];
            }
            else
            {
                if (node is not JsonObject obj) return false;
                next = obj[segment.Name!];
                if (next is null) obj[segment.Name!] = next = new JsonObject();
            }

            node = next!;
        }

        var last = segments[^1];
        if (last.Index is { } lastIndex)
        {
            if (node is not JsonArray array || lastIndex > array.Count) return false;
            if (lastIndex == array.Count) array.Add(value);
            else array[lastIndex] = value;
        }
        else
        {
            if (node is not JsonObject obj) return false;
            obj[last.Name!] = value;
        }

        result = root.ToJsonString();
        return true;
    }
}
