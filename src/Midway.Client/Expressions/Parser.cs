using System.Globalization;
using System.Text;

namespace Midway.Client.Expressions;

/// <summary>Thrown by <see cref="MidwayExpression.Compile(string?)"/> for an invalid expression.</summary>
public sealed class ExpressionException(string message, int position) : FormatException(message)
{
    /// <summary>Character offset of the problem.</summary>
    public int Position { get; } = position;
}

internal sealed class Parser
{
    private static readonly HashSet<string> HttpMethods =
        ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    private readonly List<Token> _tokens;
    private readonly List<string> _warnings;
    private int _index;

    private Parser(List<Token> tokens, List<string> warnings)
    {
        _tokens = tokens;
        _warnings = warnings;
    }

    public static ExprNode? Parse(string? text, List<string> warnings)
    {
        var tokens = Lex(text ?? "");
        if (tokens.Count == 0) return null;

        var parser = new Parser(tokens, warnings);
        var node = parser.ParseOr();
        if (parser._index < tokens.Count)
        {
            var token = tokens[parser._index];
            throw new ExpressionException(token.Kind == TokenKind.RParen ? "Unexpected ')'" : $"Unexpected '{token.Text}'", token.Position);
        }

        return node;
    }

    private Token? Peek => _index < _tokens.Count ? _tokens[_index] : null;

    private bool PeekWord(params string[] words) =>
        Peek is { Kind: TokenKind.Word, Quoted: false } token &&
        words.Any(w => token.Text.Equals(w, StringComparison.OrdinalIgnoreCase));

    private ExprNode ParseOr()
    {
        var children = new List<ExprNode> { ParseAnd() };
        while (PeekWord("or", "||"))
        {
            _index++;
            children.Add(ParseAnd());
        }

        return children.Count == 1 ? children[0] : new OrNode(children);
    }

    private ExprNode ParseAnd()
    {
        var children = new List<ExprNode> { ParseUnary() };
        while (Peek is { } next && next.Kind != TokenKind.RParen && !PeekWord("or", "||"))
        {
            if (PeekWord("and", "&&")) _index++;
            children.Add(ParseUnary());
        }

        // Flatten "a (b c)" into one and-list; the meaning is the same and the tree is simpler.
        var flat = children.SelectMany(c => c is AndNode and ? and.Children : [c]).ToList();
        return flat.Count == 1 ? flat[0] : new AndNode(flat);
    }

    private ExprNode ParseUnary()
    {
        var token = Peek ?? throw new ExpressionException("Expression ends too early", _tokens[^1].End);

        if (PeekWord("not", "!"))
        {
            _index++;
            return new NotNode(ParseUnary());
        }

        if (token is { Kind: TokenKind.Word, Quoted: false } && token.Text.Length > 1 && token.Text[0] is '-' or '!')
        {
            _index++;
            var rest = token with { Text = token.Text[1..], Position = token.Position + 1 };
            return new NotNode(ParseWord(rest));
        }

        return ParsePrimary();
    }

    private ExprNode ParsePrimary()
    {
        var token = Peek ?? throw new ExpressionException("Expression ends too early", _tokens[^1].End);

        switch (token.Kind)
        {
            case TokenKind.LParen:
                _index++;
                if (Peek is null || Peek.Kind == TokenKind.RParen)
                    throw new ExpressionException("Empty parentheses", token.Position);
                var inner = ParseOr();
                if (Peek is not { Kind: TokenKind.RParen })
                    throw new ExpressionException("Missing ')'", Peek?.Position ?? _tokens[^1].End);
                _index++;
                return inner;
            case TokenKind.RParen:
                throw new ExpressionException("Unexpected ')'", token.Position);
        }

        _index++;

        // "POST /orders/**" — the way people write routes.
        if (!token.Quoted && HttpMethods.Contains(token.Text) &&
            Peek is { Kind: TokenKind.Word, Quoted: false } next && next.Text.StartsWith('/'))
        {
            _index++;
            return new AndNode([new CondNode("method", null, ":", token.Text), new CondNode("path", null, ":", next.Text)]);
        }

        return ParseWord(token);
    }

    private ExprNode ParseWord(Token token)
    {
        if (token.Quoted) return new TextNode(token.Text);
        if (token.Text.StartsWith('/')) return new CondNode("path", null, ":", token.Text);

        var text = token.Text;
        var opIndex = text.IndexOfAny([':', '=', '!', '<', '>', '~']);
        if (opIndex <= 0) return new TextNode(Unquote(text));

        var written = text[..opIndex];
        var op = text[opIndex..] switch
        {
            var s when s.StartsWith(">=") => ">=",
            var s when s.StartsWith("<=") => "<=",
            var s when s.StartsWith("!=") => "!=",
            var s when s.StartsWith('!') => null, // "a!b" is not an operator
            var s => s[..1],
        };

        if (op is null || !IsIdentifier(written)) return new TextNode(Unquote(text));

        if (!Fields.TryResolve(written, out var field, out var key))
        {
            if (!text[(opIndex + op.Length)..].StartsWith("//"))
                _warnings.Add($"'{written}' is not a field — searched as text");
            return new TextNode(Unquote(text));
        }

        var valuePosition = token.Position + opIndex + op.Length;
        var value = Unquote(text[(opIndex + op.Length)..]);
        if (value.Length == 0)
            throw new ExpressionException($"Missing value after '{written}{op}'", valuePosition);
        if (!field.Ops.Contains(op))
            throw new ExpressionException($"'{op}' does not work with {field.Name}", token.Position + opIndex);

        ValidateValue(field, op, value, valuePosition);

        if (field.Name is "h" or "rh") key = key!.ToLowerInvariant();
        if (field.Name == "method" && value != "*") value = value.ToUpperInvariant();
        if (field.Name is "json" or "resjson" && key!.StartsWith("$.")) key = key[2..];

        return new CondNode(field.Name, key, op, value);
    }

    private static void ValidateValue(FieldDefinition field, string op, string value, int position)
    {
        if (value == "*" && op == ":") return;

        switch (field.Type)
        {
            case FieldTypes.Status when op is ":" or "=" or "!=":
                if (!Values.TryStatusRange(value, out _, out _))
                    throw new ExpressionException($"'{value}' is not a status — use e.g. 404 or 4xx", position);
                break;
            case FieldTypes.Status:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    throw new ExpressionException($"'{value}' is not a number", position);
                break;
            case FieldTypes.Duration:
                if (!Values.TryDuration(value, out _))
                    throw new ExpressionException($"'{value}' is not a duration — use e.g. 250ms, 1.5s or 2m", position);
                break;
            case FieldTypes.Size:
                if (!Values.TrySize(value, out _))
                    throw new ExpressionException($"'{value}' is not a size — use e.g. 500, 10kb or 2mb", position);
                break;
        }

        if (op == "~")
        {
            try
            {
                _ = new System.Text.RegularExpressions.Regex(value);
            }
            catch (ArgumentException e)
            {
                throw new ExpressionException($"Invalid regular expression: {e.Message}", position);
            }
        }
    }

    private static bool IsIdentifier(string s) =>
        s.Length > 0 && char.IsLetter(s[0]) && s.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '[' or ']' or '$');

    private static string Unquote(string s)
    {
        if (s.Length < 2 || s[0] != '"' || s[^1] != '"') return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 1; i < s.Length - 1; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length - 1) i++;
            sb.Append(s[i]);
        }

        return sb.ToString();
    }

    private enum TokenKind { Word, LParen, RParen }

    private sealed record Token(TokenKind Kind, string Text, int Position, bool Quoted)
    {
        public int End => Position + Text.Length;
    }

    private static List<Token> Lex(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '(') { tokens.Add(new Token(TokenKind.LParen, "(", i, false)); i++; continue; }
            if (c == ')') { tokens.Add(new Token(TokenKind.RParen, ")", i, false)); i++; continue; }

            var start = i;
            var sb = new StringBuilder();
            var wholeQuoted = c == '"';
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('(' or ')'))
            {
                if (text[i] == '"')
                {
                    var quoteStart = i;
                    sb.Append('"');
                    i++;
                    while (i < text.Length && text[i] != '"')
                    {
                        if (text[i] == '\\' && i + 1 < text.Length) sb.Append(text[i++]);
                        sb.Append(text[i++]);
                    }

                    if (i >= text.Length) throw new ExpressionException("Missing closing quote", quoteStart);
                    sb.Append('"');
                    i++;
                    // "a b"c is not one quoted value any more
                    if (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('(' or ')')) wholeQuoted = false;
                    continue;
                }

                sb.Append(text[i++]);
            }

            var word = sb.ToString();
            tokens.Add(wholeQuoted && word.Length >= 2 && word[^1] == '"'
                ? new Token(TokenKind.Word, Unquote(word), start, true)
                : new Token(TokenKind.Word, word, start, false));
        }

        return tokens;
    }
}

internal static class Values
{
    public static bool TryStatusRange(string value, out int from, out int to)
    {
        from = to = 0;
        if (value.Length == 3 && char.IsDigit(value[0]) && value[1..].Equals("xx", StringComparison.OrdinalIgnoreCase))
        {
            from = (value[0] - '0') * 100;
            to = from + 99;
            return true;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out from))
        {
            to = from;
            return true;
        }

        return false;
    }

    public static bool TryDuration(string value, out double ms) =>
        TryNumberWithUnit(value, out ms, ("ms", 1), ("s", 1000), ("m", 60_000), ("h", 3_600_000), ("", 1));

    public static bool TrySize(string value, out double bytes) =>
        TryNumberWithUnit(value, out bytes, ("kb", 1024), ("mb", 1024 * 1024), ("gb", 1024d * 1024 * 1024), ("k", 1024), ("m", 1024 * 1024), ("b", 1), ("", 1));

    private static bool TryNumberWithUnit(string value, out double result, params (string Unit, double Factor)[] units)
    {
        result = 0;
        foreach (var (unit, factor) in units)
        {
            if (!value.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) continue;
            var number = value[..^unit.Length];
            if (number.Length == 0 || !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) continue;
            result = n * factor;
            return true;
        }

        return false;
    }
}
