using Midway.Client;
using Midway.Client.Expressions;

namespace Midway.Tests;

public class ExpressionTests
{
    private static Exchange Ex(string method, string url, int? status = null, string? body = null, double? ms = null) => new()
    {
        Method = method,
        Url = url,
        Host = new Uri(url).Authority,
        Path = new Uri(url).AbsolutePath,
        Query = new Uri(url).Query,
        Status = status,
        DurationMs = ms,
        Request = new RequestMessage { Method = method, Url = url, Headers = [["Content-Type", "application/json"]], Body = body is null ? null : new Body { Text = body, Size = body.Length } },
    };

    [Theory]
    [InlineData("POST /orders/**", "POST", "http://a/orders/1/items", true)]
    [InlineData("POST /orders/**", "GET", "http://a/orders/1", false)]
    [InlineData("status:4xx", "GET", "http://a/x", false)]
    [InlineData("host:a path:/x", "GET", "http://a/x", true)]
    [InlineData("not path:/x", "GET", "http://a/x", false)]
    [InlineData("q.page:2", "GET", "http://a/x?page=2", true)]
    [InlineData("(method:PUT or method:GET) -path:/y", "GET", "http://a/x", true)]
    [InlineData("json.customer.name:\"Ada L*\"", "POST", "http://a/x", true)]
    public void Matches(string expression, string method, string url, bool expected)
    {
        var parsed = MidwayExpression.Parse(expression);
        Assert.True(parsed.Ok, parsed.Error?.Message);
        Assert.Equal(expected, Ex(method, url, body: "{\"customer\":{\"name\":\"Ada Lovelace\"}}").Matches(expression));
    }

    [Fact]
    public void StatusRangesDurationsAndSizes()
    {
        Assert.True(Ex("GET", "http://a/", 503).Matches("status>=500"));
        Assert.True(Ex("GET", "http://a/", 404).Matches("status:4xx"));
        Assert.True(Ex("GET", "http://a/", 200, ms: 1500).Matches("duration>1s"));
        Assert.False(Ex("GET", "http://a/", 200, ms: 100).Matches("duration>250ms"));
    }

    [Fact]
    public void ErrorsCarryAPosition()
    {
        var parsed = MidwayExpression.Parse("status>abc");
        Assert.False(parsed.Ok);
        Assert.NotNull(parsed.Error);
        Assert.True(parsed.Error!.Position >= 0);
    }

    [Fact]
    public void FormatRoundTrips()
    {
        var parsed = MidwayExpression.Parse("method:POST (status:5xx or duration>2s) -host:\"a b\"");
        Assert.True(parsed.Ok);
        var again = MidwayExpression.Parse(MidwayExpression.Format(parsed.Ast));
        Assert.Equal(parsed.Normalized, again.Normalized);
    }

    [Fact]
    public void UnknownFieldIsTextWithWarning()
    {
        var parsed = MidwayExpression.Parse("colour:red");
        Assert.True(parsed.Ok);
        Assert.NotEmpty(parsed.Warnings);
    }
}
