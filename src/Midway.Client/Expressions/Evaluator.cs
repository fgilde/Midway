using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Midway.Client.Expressions;

/// <summary>What an expression can look at. The server implements it over its own records, the client over <see cref="Exchange"/>.</summary>
public interface IExchangeView
{
    /// <summary>Request method.</summary>
    string Method { get; }

    /// <summary>Upstream URL.</summary>
    string Url { get; }

    /// <summary>Upstream host and port.</summary>
    string Host { get; }

    /// <summary>Path.</summary>
    string Path { get; }

    /// <summary>Query string with its <c>?</c>.</summary>
    string Query { get; }

    /// <summary>Response status, null before there is one.</summary>
    int? Status { get; }

    /// <summary>Duration, null while pending.</summary>
    double? DurationMs { get; }

    /// <summary>Request body size.</summary>
    long RequestSize { get; }

    /// <summary>Response body size.</summary>
    long? ResponseSize { get; }

    /// <summary>Request content type.</summary>
    string? RequestContentType { get; }

    /// <summary>Response content type.</summary>
    string? ResponseContentType { get; }

    /// <summary>Listener id.</summary>
    string Listener { get; }

    /// <summary>Caller IP.</summary>
    string? ClientIp { get; }

    /// <summary>Scheme.</summary>
    string Scheme { get; }

    /// <summary>Exchange kind.</summary>
    string Kind { get; }

    /// <summary>Exchange state.</summary>
    string State { get; }

    /// <summary>Tags.</summary>
    IReadOnlyList<string> Tags { get; }

    /// <summary>Error message.</summary>
    string? Error { get; }

    /// <summary>Trace id.</summary>
    string? TraceId { get; }

    /// <summary>Request headers.</summary>
    IEnumerable<KeyValuePair<string, string>> RequestHeaders { get; }

    /// <summary>Response headers; empty before there is a response.</summary>
    IEnumerable<KeyValuePair<string, string>> ResponseHeaders { get; }

    /// <summary>Request body as text, null when binary or empty.</summary>
    string? RequestBodyText { get; }

    /// <summary>Response body as text, null when binary, empty or not there yet.</summary>
    string? ResponseBodyText { get; }

    /// <summary>Request body parsed as JSON, null when it is not JSON.</summary>
    JsonElement? RequestJson { get; }

    /// <summary>Response body parsed as JSON, null when it is not JSON.</summary>
    JsonElement? ResponseJson { get; }
}

internal static class Evaluator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public static Func<IExchangeView, bool> Compile(ExprNode? node) => node switch
    {
        null => _ => true,
        AndNode and => CompileAll(and.Children),
        OrNode or => CompileAny(or.Children),
        NotNode not => Negate(Compile(not.Child)),
        TextNode text => CompileText(text.Value),
        CondNode cond => CompileCondition(cond),
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    private static Func<IExchangeView, bool> CompileAll(IReadOnlyList<ExprNode> children)
    {
        var parts = children.Select(Compile).ToArray();
        return x => parts.All(p => p(x));
    }

    private static Func<IExchangeView, bool> CompileAny(IReadOnlyList<ExprNode> children)
    {
        var parts = children.Select(Compile).ToArray();
        return x => parts.Any(p => p(x));
    }

    private static Func<IExchangeView, bool> Negate(Func<IExchangeView, bool> inner) => x => !inner(x);

    private static Func<IExchangeView, bool> CompileText(string value) => x =>
        Contains(x.Method, value) || Contains(x.Url, value) ||
        x.RequestHeaders.Any(h => Contains(h.Key, value) || Contains(h.Value, value)) ||
        x.ResponseHeaders.Any(h => Contains(h.Key, value) || Contains(h.Value, value)) ||
        Contains(x.RequestBodyText, value) || Contains(x.ResponseBodyText, value);

    private static bool Contains(string? haystack, string needle) =>
        haystack is not null && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static Func<IExchangeView, bool> CompileCondition(CondNode c)
    {
        var field = Fields.Get(c.Field);
        var key = c.Key ?? "";
        Func<IExchangeView, double?> requestSize = x => x.RequestSize, responseSize = x => x.ResponseSize;

        return field.Type switch
        {
            FieldTypes.Status => CompileNumber(c, x => x.Status, v => Values.TryStatusRange(v, out var from, out var to) ? (from, to) : null),
            FieldTypes.Duration => CompileNumber(c, x => x.DurationMs, v => Values.TryDuration(v, out var ms) ? (ms, ms) : null),
            FieldTypes.Size => CompileNumber(c, c.Field == "size" ? requestSize : responseSize, v => Values.TrySize(v, out var b) ? (b, b) : null),
            FieldTypes.Json => CompileValues(c, false, x => JsonValue(c.Field == "json" ? x.RequestJson : x.ResponseJson, key)),
            _ => c.Field switch
            {
                "method" => CompileValues(c, true, x => [x.Method]),
                "url" => CompileValues(c, false, x => [x.Url]),
                "host" => CompileValues(c, false, x => [x.Host]),
                "path" => CompileValues(c, false, x => [x.Path]),
                "query" => CompileValues(c, false, x => [x.Query.TrimStart('?')]),
                "q" => CompileValues(c, false, x => QueryValues(x.Query, key)),
                "h" => CompileValues(c, false, x => HeaderValues(x.RequestHeaders, key)),
                "rh" => CompileValues(c, false, x => HeaderValues(x.ResponseHeaders, key)),
                "body" => CompileValues(c, false, x => [x.RequestBodyText]),
                "resbody" => CompileValues(c, false, x => [x.ResponseBodyText]),
                "reqtype" => CompileValues(c, false, x => [x.RequestContentType]),
                "type" => CompileValues(c, false, x => [x.ResponseContentType]),
                "listener" => CompileValues(c, true, x => [x.Listener]),
                "client" => CompileValues(c, false, x => [x.ClientIp]),
                "scheme" => CompileValues(c, true, x => [x.Scheme]),
                "kind" => CompileValues(c, true, x => [x.Kind]),
                "state" => CompileValues(c, true, x => [x.State]),
                "tag" => CompileValues(c, true, x => x.Tags),
                "error" => CompileValues(c, false, x => [x.Error]),
                "trace" => CompileValues(c, true, x => [x.TraceId]),
                _ => throw new ArgumentOutOfRangeException(nameof(c), c.Field, "Unknown field"),
            },
        };
    }

    /// Compares text values. A field with several values (repeated headers, tags) matches when any
    /// value matches — except for "!=", which means "none of them equals".
    private static Func<IExchangeView, bool> CompileValues(CondNode c, bool keyword, Func<IExchangeView, IEnumerable<string?>> get)
    {
        var value = c.Value;

        if (c.Op == ":" && value == "*")
            return x => get(x).Any(v => !string.IsNullOrEmpty(v));

        Func<string, bool> test = c.Op switch
        {
            ":" when IsGlob(value) => Glob(value).IsMatch,
            ":" when keyword => a => a.Equals(value, StringComparison.OrdinalIgnoreCase),
            ":" => a => a.Contains(value, StringComparison.OrdinalIgnoreCase),
            "=" or "!=" => a => a.Equals(value, StringComparison.OrdinalIgnoreCase) || NumbersEqual(a, value),
            "~" => new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout).IsMatch,
            _ => a => CompareOrdered(a, value, c.Op),
        };

        if (c.Op == "!=")
            return x => !get(x).Any(v => v is not null && test(v));

        return x => get(x).Any(v => v is not null && SafeTest(test, v));
    }

    private static bool SafeTest(Func<string, bool> test, string value)
    {
        try
        {
            return test(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static Func<IExchangeView, bool> CompileNumber(CondNode c, Func<IExchangeView, double?> get, Func<string, (double From, double To)?> parse)
    {
        if (c.Op == ":" && c.Value == "*") return x => get(x) is not null;

        var range = parse(c.Value) ?? throw new ExpressionException($"'{c.Value}' is not valid for {c.Field}", 0);
        return c.Op switch
        {
            ":" or "=" => x => get(x) is { } v && v >= range.From && v <= range.To,
            "!=" => x => get(x) is { } v && (v < range.From || v > range.To),
            ">" => x => get(x) > range.To,
            ">=" => x => get(x) >= range.From,
            "<" => x => get(x) < range.From,
            "<=" => x => get(x) <= range.To,
            _ => _ => false,
        };
    }

    private static bool IsGlob(string value) => value.Contains('*') || value.Contains('?');

    private static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout);

    private static bool TryNumber(string s, out double d) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    private static bool NumbersEqual(string a, string b) =>
        TryNumber(a, out var x) && TryNumber(b, out var y) && x.Equals(y);

    private static bool CompareOrdered(string actual, string value, string op)
    {
        var cmp = TryNumber(actual, out var a) && TryNumber(value, out var b)
            ? a.CompareTo(b)
            : string.Compare(actual, value, StringComparison.OrdinalIgnoreCase);
        return op switch { ">" => cmp > 0, ">=" => cmp >= 0, "<" => cmp < 0, "<=" => cmp <= 0, _ => false };
    }

    private static IEnumerable<string?> HeaderValues(IEnumerable<KeyValuePair<string, string>> headers, string name) =>
        headers.Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => (string?)h.Value);

    internal static IEnumerable<string?> QueryValues(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var k = Decode(eq < 0 ? pair : pair[..eq]);
            if (k.Equals(name, StringComparison.OrdinalIgnoreCase))
                yield return eq < 0 ? "" : Decode(pair[(eq + 1)..]);
        }
    }

    private static string Decode(string s)
    {
        try
        {
            return Uri.UnescapeDataString(s.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return s;
        }
    }

    private static IEnumerable<string?> JsonValue(JsonElement? root, string path)
    {
        if (root is not { } element) yield break;
        foreach (var segment in JsonPath.Segments(path))
        {
            if (segment.Index is { } index)
            {
                if (element.ValueKind != JsonValueKind.Array || index >= element.GetArrayLength()) yield break;
                element = element[index];
            }
            else
            {
                if (element.ValueKind != JsonValueKind.Object || !JsonPath.TryGetProperty(element, segment.Name!, out element)) yield break;
            }
        }

        yield return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Null => "null",
            _ => element.GetRawText(),
        };
    }
}

/// <summary>The small JSONPath subset Midway understands: <c>$.a.b[0].c</c>.</summary>
public static class JsonPath
{
    private static readonly Regex SegmentPattern = new(@"([^.\[\]]+)|\[(\d+)\]", RegexOptions.Compiled);

    /// <summary>A step: a property name or an array index.</summary>
    public readonly record struct Segment(string? Name, int? Index);

    /// <summary>Splits a path into its steps. A leading <c>$</c> is optional.</summary>
    public static IReadOnlyList<Segment> Segments(string path)
    {
        var trimmed = path.StartsWith('$') ? path[1..] : path;
        return SegmentPattern.Matches(trimmed)
            .Select(m => m.Groups[2].Success
                ? new Segment(null, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
                : new Segment(m.Groups[1].Value, null))
            .ToList();
    }

    /// <summary>Property lookup, exact first, then ignoring case.</summary>
    public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }
}

internal static class Formatter
{
    private const int OrLevel = 1, AndLevel = 2, NotLevel = 3;

    public static string Format(ExprNode? node) => node is null ? "" : Format(node, 0);

    private static string Format(ExprNode node, int parent) => node switch
    {
        OrNode or => Wrap(string.Join(" or ", or.Children.Select(c => Format(c, OrLevel))), parent > OrLevel),
        AndNode and => Wrap(string.Join(" ", and.Children.Select(c => Format(c, AndLevel))), parent > AndLevel && and.Children.Count > 1),
        NotNode { Child: CondNode or TextNode } not => "-" + Format(not.Child, NotLevel),
        NotNode not => "not " + Format(not.Child, NotLevel),
        CondNode c => c.Field + (c.Key is null ? "" : "." + c.Key) + c.Op + QuoteValue(c.Value),
        TextNode t => QuoteText(t.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    private static string Wrap(string s, bool wrap) => wrap ? "(" + s + ")" : s;

    private static bool NeedsQuotes(string s) =>
        s.Length == 0 || s.Any(c => char.IsWhiteSpace(c) || c is '(' or ')' or '"');

    private static string QuoteValue(string s) => NeedsQuotes(s) ? Quote(s) : s;

    /// Free text needs quotes whenever it could read back as something else: a keyword, a negation,
    /// a path, a condition or a method shorthand.
    private static string QuoteText(string s) =>
        NeedsQuotes(s) || s[0] is '-' or '!' or '/' || s.IndexOfAny([':', '=', '<', '>', '~']) >= 0 ||
        s.ToLowerInvariant() is "and" or "or" or "not" or "&&" or "||" ||
        (s.All(char.IsUpper) && s.Length >= 3)
            ? Quote(s)
            : s;

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            if (c is '"' or '\\') sb.Append('\\');
            sb.Append(c);
        }

        return sb.Append('"').ToString();
    }
}
