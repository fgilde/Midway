using System.Text.Json.Serialization;

namespace Midway.Client;

/// <summary>Action types a rule can carry.</summary>
public static class ActionTypes
{
    /// <summary>Pause; the UI or the API decides how to go on.</summary>
    public const string Breakpoint = "breakpoint";
    /// <summary>Answer without calling upstream.</summary>
    public const string Mock = "mock";
    /// <summary>Send upstream elsewhere.</summary>
    public const string Redirect = "redirect";
    /// <summary>Add or replace a header.</summary>
    public const string SetHeader = "setHeader";
    /// <summary>Remove a header.</summary>
    public const string RemoveHeader = "removeHeader";
    /// <summary>Change or remove a query parameter.</summary>
    public const string SetQuery = "setQuery";
    /// <summary>Find and replace in the body.</summary>
    public const string ReplaceBody = "replaceBody";
    /// <summary>Replace the body.</summary>
    public const string SetBody = "setBody";
    /// <summary>Set a value in a JSON body.</summary>
    public const string SetJson = "setJson";
    /// <summary>Change the response status.</summary>
    public const string SetStatus = "setStatus";
    /// <summary>Wait.</summary>
    public const string Delay = "delay";
    /// <summary>Simulate a failure.</summary>
    public const string Fail = "fail";
    /// <summary>Mark the exchange.</summary>
    public const string Tag = "tag";

    /// <summary>The phase an action runs in when it does not say.</summary>
    public static string DefaultPhase(string type) => type == SetStatus ? Phases.Response : Phases.Request;
}

/// <summary>When an action runs.</summary>
public static class Phases
{
    /// <summary>When the request arrives, before it goes upstream.</summary>
    public const string Request = "request";
    /// <summary>When the response is back, before it goes to the client.</summary>
    public const string Response = "response";
}

/// <summary>Where a breakpoint stops.</summary>
public enum BreakOn
{
    /// <summary>Before the request goes upstream.</summary>
    Request,
    /// <summary>Before the response goes back.</summary>
    Response,
    /// <summary>Both.</summary>
    Both,
}

/// <summary>How a <c>fail</c> action fails.</summary>
public static class FailKinds
{
    /// <summary>Drop the connection.</summary>
    public const string Abort = "abort";
    /// <summary>Never answer; the client times out.</summary>
    public const string Timeout = "timeout";
    /// <summary>Answer with an error status.</summary>
    public const string Status = "status";
}

/// <summary>One thing a rule does.</summary>
public sealed class RuleAction
{
    /// <summary>One of <see cref="ActionTypes"/>.</summary>
    public string Type { get; set; } = "";
    /// <summary><c>request</c> or <c>response</c>; see <see cref="ActionTypes.DefaultPhase"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Phase { get; set; }
    /// <summary>Breakpoint: where to stop.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BreakOn? On { get; set; }
    /// <summary>Mock, setStatus, fail: status code.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Status { get; set; }
    /// <summary>Mock: response headers as <c>[name, value]</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string[]>? Headers { get; set; }
    /// <summary>Mock, setBody: the body.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Body { get; set; }
    /// <summary>Mock, setBody: content type.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentType { get; set; }
    /// <summary>Redirect: a base URL or an absolute URL.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }
    /// <summary>setHeader, removeHeader, setQuery: the name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }
    /// <summary>setHeader, setQuery: the value; setJson: a JSON literal.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value { get; set; }
    /// <summary>replaceBody: what to find.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Find { get; set; }
    /// <summary>replaceBody: the replacement.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Replace { get; set; }
    /// <summary>replaceBody: <see cref="Find"/> is a regular expression.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Regex { get; set; }
    /// <summary>setJson: JSONPath like <c>$.order.total</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; set; }
    /// <summary>Delay: milliseconds.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Ms { get; set; }
    /// <summary>Fail: one of <see cref="FailKinds"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; set; }
    /// <summary>Tag: the label.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }
    /// <summary>Tag: a CSS colour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; set; }

    /// <summary>The phase this action runs in.</summary>
    [JsonIgnore]
    public string EffectivePhase => Phase ?? ActionTypes.DefaultPhase(Type);
}

/// <summary>
/// A condition and what to do when it matches. Built fluently:
/// <c>Rule.Matching("POST /orders/**").Named("slow orders").Delay(800).Tag("slow")</c>.
/// </summary>
public sealed class Rule
{
    /// <summary>Unique id, assigned by the server when empty.</summary>
    public string Id { get; set; } = "";
    /// <summary>Display name.</summary>
    public string Name { get; set; } = "";
    /// <summary>Disabled rules are kept but never run.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>The condition, in the expression language. Empty matches everything.</summary>
    public string When { get; set; } = "";
    /// <summary>No rule after this one runs for an exchange it matched.</summary>
    public bool Stop { get; set; }
    /// <summary><c>user</c> or <c>config</c> (from the app host or environment).</summary>
    public string Source { get; set; } = "user";
    /// <summary>How often it matched since start.</summary>
    public long Hits { get; set; }
    /// <summary>What it does, in order.</summary>
    public List<RuleAction> Actions { get; set; } = [];

    /// <summary>Starts a rule with a condition, e.g. <c>"POST /orders/**"</c> or <c>"status&gt;=500"</c>.</summary>
    public static Rule Matching(string expression) => new() { When = expression };

    /// <summary>Starts a rule that applies to everything.</summary>
    public static Rule Always() => new();

    /// <summary>Gives the rule a name.</summary>
    public Rule Named(string name) { Name = name; return this; }

    /// <summary>Gives the rule a fixed id, so code can address it later.</summary>
    public Rule WithId(string id) { Id = id; return this; }

    /// <summary>Stops processing further rules after this one.</summary>
    public Rule StopHere() { Stop = true; return this; }

    /// <summary>Keeps the rule but switches it off.</summary>
    public Rule Disabled() { Enabled = false; return this; }

    /// <summary>Adds an action.</summary>
    public Rule Do(RuleAction action) { Actions.Add(action); return this; }

    /// <summary>Pauses matching exchanges.</summary>
    public Rule Breakpoint(BreakOn on = BreakOn.Request) => Do(new() { Type = ActionTypes.Breakpoint, On = on });

    /// <summary>Answers without calling upstream.</summary>
    public Rule Mock(int status, string? body = null, string? contentType = null, params (string Name, string Value)[] headers) =>
        Do(new()
        {
            Type = ActionTypes.Mock, Status = status, Body = body,
            ContentType = contentType ?? (body is not null && body.TrimStart().StartsWith('{') ? "application/json" : body is null ? null : "text/plain"),
            Headers = headers.Length == 0 ? null : headers.Select(h => new[] { h.Name, h.Value }).ToList(),
        });

    /// <summary>Answers with JSON without calling upstream.</summary>
    public Rule MockJson(object value, int status = 200) =>
        Mock(status, System.Text.Json.JsonSerializer.Serialize(value, MidwayJson.Options), "application/json");

    /// <summary>Sends matching requests to another base URL or absolute URL.</summary>
    public Rule Redirect(string url) => Do(new() { Type = ActionTypes.Redirect, Url = url });

    /// <summary>Adds or replaces a request header (or a response header with <paramref name="phase"/>).</summary>
    public Rule SetHeader(string name, string value, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.SetHeader, Name = name, Value = value, Phase = phase });

    /// <summary>Removes a request header (or a response header with <paramref name="phase"/>).</summary>
    public Rule RemoveHeader(string name, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.RemoveHeader, Name = name, Phase = phase });

    /// <summary>Sets a query parameter; null removes it.</summary>
    public Rule SetQuery(string name, string? value) => Do(new() { Type = ActionTypes.SetQuery, Name = name, Value = value });

    /// <summary>Find and replace in the request body (or the response body with <paramref name="phase"/>).</summary>
    public Rule ReplaceBody(string find, string replace, bool regex = false, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.ReplaceBody, Find = find, Replace = replace, Regex = regex, Phase = phase });

    /// <summary>Replaces the request body (or the response body with <paramref name="phase"/>).</summary>
    public Rule SetBody(string body, string? contentType = null, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.SetBody, Body = body, ContentType = contentType, Phase = phase });

    /// <summary>Sets a value in the JSON body; <paramref name="jsonValue"/> is a JSON literal like <c>42</c> or <c>"x"</c>.</summary>
    public Rule SetJson(string path, string jsonValue, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.SetJson, Path = path, Value = jsonValue, Phase = phase });

    /// <summary>Changes the response status.</summary>
    public Rule SetStatus(int status) => Do(new() { Type = ActionTypes.SetStatus, Status = status, Phase = Phases.Response });

    /// <summary>Waits before forwarding (or before answering with <paramref name="phase"/> = response).</summary>
    public Rule Delay(int milliseconds, string phase = Phases.Request) =>
        Do(new() { Type = ActionTypes.Delay, Ms = milliseconds, Phase = phase });

    /// <summary>Waits before forwarding.</summary>
    public Rule Delay(TimeSpan delay) => Delay((int)delay.TotalMilliseconds);

    /// <summary>Answers with an error status instead of calling upstream.</summary>
    public Rule FailWithStatus(int status = 502) => Do(new() { Type = ActionTypes.Fail, Kind = FailKinds.Status, Status = status });

    /// <summary>Drops the connection.</summary>
    public Rule Abort() => Do(new() { Type = ActionTypes.Fail, Kind = FailKinds.Abort });

    /// <summary>Never answers, so the client runs into its timeout.</summary>
    public Rule Hang() => Do(new() { Type = ActionTypes.Fail, Kind = FailKinds.Timeout });

    /// <summary>Marks matching exchanges in the list.</summary>
    public Rule Tag(string label, string? color = null) => Do(new() { Type = ActionTypes.Tag, Label = label, Color = color });
}
