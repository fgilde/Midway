namespace Midway.Client.Expressions;

/// <summary>Value types of fields; they decide which operators make sense and how values compare.</summary>
public static class FieldTypes
{
    /// <summary>Text: <c>:</c> is contains or glob.</summary>
    public const string Text = "text";

    /// <summary>A fixed word (method, scheme, state): <c>:</c> is equals or glob.</summary>
    public const string Keyword = "keyword";

    /// <summary>HTTP status: accepts <c>4xx</c>.</summary>
    public const string Status = "status";

    /// <summary>Duration: <c>250ms</c>, <c>1.5s</c>, <c>2m</c>.</summary>
    public const string Duration = "duration";

    /// <summary>Size: <c>10kb</c>, <c>2mb</c>.</summary>
    public const string Size = "size";

    /// <summary>A value inside a JSON body.</summary>
    public const string Json = "json";
}

/// <summary>A field the expression language knows.</summary>
public sealed class FieldDefinition
{
    /// <summary>Canonical name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Other names accepted when parsing.</summary>
    public string[] Aliases { get; init; } = [];

    /// <summary>One of <see cref="FieldTypes"/>.</summary>
    public string Type { get; init; } = FieldTypes.Text;

    /// <summary>True for fields written <c>name.key</c> (headers, query parameters, JSON paths).</summary>
    public bool HasKey { get; init; }

    /// <summary><c>request</c>, <c>response</c> or <c>meta</c>, for grouping in a builder.</summary>
    public string Group { get; init; } = "request";

    /// <summary>What it means.</summary>
    public string Description { get; init; } = "";

    /// <summary>A typical use.</summary>
    public string Example { get; init; } = "";

    /// <summary>Operators that make sense for it.</summary>
    public string[] Ops { get; init; } = [];
}

/// <summary>The fields of the expression language.</summary>
public static class Fields
{
    private static readonly string[] TextOps = [":", "=", "!=", "~"];
    private static readonly string[] NumberOps = [":", "=", "!=", ">", ">=", "<", "<="];
    private static readonly string[] JsonOps = [":", "=", "!=", ">", ">=", "<", "<=", "~"];

    /// <summary>Every field, in the order a builder should offer them.</summary>
    public static IReadOnlyList<FieldDefinition> All { get; } =
    [
        new() { Name = "method", Aliases = ["m"], Type = FieldTypes.Keyword, Group = "request", Ops = TextOps, Description = "Request method", Example = "method:POST" },
        new() { Name = "url", Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Upstream URL", Example = "url:*stripe.com*" },
        new() { Name = "host", Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Upstream host and port", Example = "host:api" },
        new() { Name = "path", Aliases = ["p"], Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Request path", Example = "path:/orders/*" },
        new() { Name = "query", Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Raw query string", Example = "query:page=" },
        new() { Name = "q", Aliases = ["query"], HasKey = true, Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Query parameter", Example = "q.page>1" },
        new() { Name = "h", Aliases = ["header", "req.h", "req.header"], HasKey = true, Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Request header", Example = "h.authorization:Bearer*" },
        new() { Name = "body", Aliases = ["req.body"], Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Request body", Example = "body:\"error\"" },
        new() { Name = "json", Aliases = ["req.json"], HasKey = true, Type = FieldTypes.Json, Group = "request", Ops = JsonOps, Description = "Value in the request JSON", Example = "json.order.total>100" },
        new() { Name = "size", Aliases = ["req.size"], Type = FieldTypes.Size, Group = "request", Ops = NumberOps, Description = "Request body size", Example = "size>10kb" },
        new() { Name = "reqtype", Aliases = ["req.type"], Type = FieldTypes.Text, Group = "request", Ops = TextOps, Description = "Request content type", Example = "reqtype:json" },
        new() { Name = "status", Aliases = ["s"], Type = FieldTypes.Status, Group = "response", Ops = NumberOps, Description = "Response status", Example = "status:5xx" },
        new() { Name = "rh", Aliases = ["res.h", "res.header", "resheader"], HasKey = true, Type = FieldTypes.Text, Group = "response", Ops = TextOps, Description = "Response header", Example = "rh.cache-control:no-store" },
        new() { Name = "resbody", Aliases = ["res.body"], Type = FieldTypes.Text, Group = "response", Ops = TextOps, Description = "Response body", Example = "resbody:exception" },
        new() { Name = "resjson", Aliases = ["res.json"], HasKey = true, Type = FieldTypes.Json, Group = "response", Ops = JsonOps, Description = "Value in the response JSON", Example = "resjson.items[0].id=7" },
        new() { Name = "ressize", Aliases = ["res.size"], Type = FieldTypes.Size, Group = "response", Ops = NumberOps, Description = "Response body size", Example = "ressize>1mb" },
        new() { Name = "type", Aliases = ["ct", "res.type"], Type = FieldTypes.Text, Group = "response", Ops = TextOps, Description = "Response content type", Example = "type:json" },
        new() { Name = "duration", Aliases = ["d", "time"], Type = FieldTypes.Duration, Group = "response", Ops = NumberOps, Description = "Total duration", Example = "duration>1s" },
        new() { Name = "listener", Aliases = ["l", "route"], Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "Listener the request came in on", Example = "listener:api" },
        new() { Name = "client", Type = FieldTypes.Text, Group = "meta", Ops = TextOps, Description = "Caller IP address", Example = "client:172.17.*" },
        new() { Name = "scheme", Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "http, https, ws or wss", Example = "scheme:https" },
        new() { Name = "kind", Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "http, websocket or tunnel", Example = "kind:websocket" },
        new() { Name = "state", Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "pending, pausedRequest, pausedResponse, completed, mocked, failed, aborted", Example = "state:failed" },
        new() { Name = "tag", Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "A tag set by a rule", Example = "tag:slow" },
        new() { Name = "error", Type = FieldTypes.Text, Group = "meta", Ops = TextOps, Description = "Error message", Example = "error:refused" },
        new() { Name = "trace", Type = FieldTypes.Keyword, Group = "meta", Ops = TextOps, Description = "W3C trace id", Example = "trace:4bf92f35*" },
    ];

    private static readonly Dictionary<string, FieldDefinition> Plain = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(string Prefix, FieldDefinition Field)> Keyed = [];

    static Fields()
    {
        foreach (var field in All)
        {
            foreach (var name in field.Aliases.Prepend(field.Name))
            {
                if (field.HasKey) Keyed.Add((name + ".", field));
                else Plain.TryAdd(name, field);
            }
        }

        // Longest prefix first, so "req.h." wins over "req." style ambiguities.
        Keyed.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
    }

    /// <summary>Resolves a field as written (<c>h.X-Tenant</c>, <c>res.size</c>) to its definition and key.</summary>
    public static bool TryResolve(string written, out FieldDefinition field, out string? key)
    {
        key = null;
        if (Plain.TryGetValue(written, out field!)) return true;

        foreach (var (prefix, keyed) in Keyed)
        {
            if (written.Length > prefix.Length && written.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                field = keyed;
                key = written[prefix.Length..];
                return true;
            }
        }

        field = null!;
        return false;
    }

    /// <summary>The definition of a canonical field name.</summary>
    public static FieldDefinition Get(string canonicalName) =>
        All.First(f => f.Name.Equals(canonicalName, StringComparison.OrdinalIgnoreCase));
}
