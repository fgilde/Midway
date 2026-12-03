using System.Collections.Concurrent;
using System.Text.Json;

namespace Midway.Client.Expressions;

/// <summary>
/// The expression language of filters and rule conditions:
/// <c>POST /orders/** status&gt;=400 h.x-tenant:acme duration&gt;1s</c>.
/// </summary>
public static class MidwayExpression
{
    private static readonly ConcurrentDictionary<string, Func<IExchangeView, bool>> Cache = new();

    /// <summary>Parses an expression; never throws.</summary>
    public static ParseResult Parse(string? text)
    {
        var warnings = new List<string>();
        try
        {
            var ast = Parser.Parse(text, warnings);
            return new ParseResult { Ok = true, Ast = ast, Normalized = Formatter.Format(ast), Warnings = warnings };
        }
        catch (ExpressionException e)
        {
            return new ParseResult { Ok = false, Error = new ParseError { Message = e.Message, Position = e.Position }, Warnings = warnings };
        }
    }

    /// <summary>Writes a syntax tree back as text, the canonical way.</summary>
    public static string Format(ExprNode? node) => Formatter.Format(node);

    /// <summary>Turns a syntax tree into a predicate. Null matches everything.</summary>
    public static Func<IExchangeView, bool> Compile(ExprNode? node) => Evaluator.Compile(node);

    /// <summary>Parses and compiles an expression; cached. Empty matches everything.</summary>
    /// <exception cref="ExpressionException">The expression is invalid.</exception>
    public static Func<IExchangeView, bool> Compile(string? text)
    {
        text = text?.Trim() ?? "";
        if (Cache.TryGetValue(text, out var cached)) return cached;

        var ast = Parser.Parse(text, []);
        var compiled = Evaluator.Compile(ast);
        if (Cache.Count > 1000) Cache.Clear();
        return Cache[text] = compiled;
    }

    /// <summary>True when the exchange matches the expression.</summary>
    public static bool Matches(this Exchange exchange, string? expression) =>
        Compile(expression)(new ExchangeView(exchange));
}

/// <summary>Lets expressions run over an <see cref="Exchange"/> received from the API.</summary>
public sealed class ExchangeView(Exchange exchange) : IExchangeView
{
    private JsonElement? _requestJson, _responseJson;
    private bool _requestParsed, _responseParsed;

    /// <inheritdoc />
    public string Method => exchange.Method;
    /// <inheritdoc />
    public string Url => exchange.Url;
    /// <inheritdoc />
    public string Host => exchange.Host;
    /// <inheritdoc />
    public string Path => exchange.Path;
    /// <inheritdoc />
    public string Query => exchange.Query;
    /// <inheritdoc />
    public int? Status => exchange.Status;
    /// <inheritdoc />
    public double? DurationMs => exchange.DurationMs;
    /// <inheritdoc />
    public long RequestSize => exchange.RequestSize;
    /// <inheritdoc />
    public long? ResponseSize => exchange.ResponseSize;
    /// <inheritdoc />
    public string? RequestContentType => exchange.RequestContentType;
    /// <inheritdoc />
    public string? ResponseContentType => exchange.ResponseContentType;
    /// <inheritdoc />
    public string Listener => exchange.Listener;
    /// <inheritdoc />
    public string? ClientIp => exchange.ClientIp;
    /// <inheritdoc />
    public string Scheme => exchange.Scheme;
    /// <inheritdoc />
    public string Kind => exchange.Kind;
    /// <inheritdoc />
    public string State => exchange.State;
    /// <inheritdoc />
    public IReadOnlyList<string> Tags => exchange.Tags;
    /// <inheritdoc />
    public string? Error => exchange.Error;
    /// <inheritdoc />
    public string? TraceId => exchange.TraceId;
    /// <inheritdoc />
    public IEnumerable<KeyValuePair<string, string>> RequestHeaders => exchange.Request.Headers.Select(h => new KeyValuePair<string, string>(h[0], h[1]));
    /// <inheritdoc />
    public IEnumerable<KeyValuePair<string, string>> ResponseHeaders => (exchange.Response?.Headers ?? []).Select(h => new KeyValuePair<string, string>(h[0], h[1]));
    /// <inheritdoc />
    public string? RequestBodyText => exchange.Request.Body.Text;
    /// <inheritdoc />
    public string? ResponseBodyText => exchange.Response?.Body.Text;

    /// <inheritdoc />
    public JsonElement? RequestJson
    {
        get
        {
            if (!_requestParsed) { _requestJson = TryParse(RequestBodyText); _requestParsed = true; }
            return _requestJson;
        }
    }

    /// <inheritdoc />
    public JsonElement? ResponseJson
    {
        get
        {
            if (!_responseParsed) { _responseJson = TryParse(ResponseBodyText); _responseParsed = true; }
            return _responseJson;
        }
    }

    internal static JsonElement? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] is not ('{' or '[')) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
