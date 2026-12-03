using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Midway.Client.Expressions;

namespace Midway.Client;

/// <summary>Thrown by the assertion helpers of <see cref="MidwayClient"/>.</summary>
public sealed class MidwayAssertionException(string message, IReadOnlyList<ExchangeSummary> exchanges) : Exception(message)
{
    /// <summary>The exchanges that broke the assertion.</summary>
    public IReadOnlyList<ExchangeSummary> Exchanges { get; } = exchanges;
}

/// <summary>Thrown when Midway answers an API call with an error.</summary>
public sealed class MidwayApiException(HttpStatusCode status, string message) : Exception(message)
{
    /// <summary>HTTP status of the answer.</summary>
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Drives a running Midway: read and wait for traffic, assert on it, and add rules (mocks,
/// delays, failures, breakpoints) from code — the building blocks of integration tests.
/// </summary>
public sealed class MidwayClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _apiKey;

    /// <summary>Connects to Midway's control app, e.g. <c>http://localhost:4180</c>.</summary>
    /// <param name="baseAddress">Address of the UI and API.</param>
    /// <param name="apiKey">The <c>MIDWAY_API_KEY</c>, when one is set.</param>
    public MidwayClient(Uri baseAddress, string? apiKey = null)
        : this(new HttpClient { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan }, apiKey, ownsHttp: true)
    {
    }

    /// <summary>Uses an existing client; its <see cref="HttpClient.BaseAddress"/> must point at Midway.</summary>
    public MidwayClient(HttpClient http, string? apiKey = null) : this(http, apiKey, ownsHttp: false)
    {
    }

    private MidwayClient(HttpClient http, string? apiKey, bool ownsHttp)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.BaseAddress is null) throw new ArgumentException("The HttpClient needs a BaseAddress pointing at Midway.", nameof(http));
        _http = http;
        _ownsHttp = ownsHttp;
        _apiKey = apiKey;
    }

    /// <summary>Address of Midway's UI and API.</summary>
    public Uri BaseAddress => _http.BaseAddress!;

    /// <summary>How long the <c>WaitFor…</c> methods wait when no timeout is given.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // ---- info & settings ---------------------------------------------------------------------

    /// <summary>Version, data directory, CA.</summary>
    public Task<MidwayInfo> GetInfoAsync(CancellationToken ct = default) => GetAsync<MidwayInfo>("api/info", ct);

    /// <summary>Current settings.</summary>
    public Task<Settings> GetSettingsAsync(CancellationToken ct = default) => GetAsync<Settings>("api/settings", ct);

    /// <summary>Changes settings.</summary>
    public Task<Settings> UpdateSettingsAsync(Settings settings, CancellationToken ct = default) =>
        SendAsync<Settings>(HttpMethod.Put, "api/settings", settings, ct);

    /// <summary>Changes settings starting from the current ones.</summary>
    public async Task<Settings> UpdateSettingsAsync(Action<Settings> change, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(ct).ConfigureAwait(false);
        change(settings);
        return await UpdateSettingsAsync(settings, ct).ConfigureAwait(false);
    }

    // ---- listeners ---------------------------------------------------------------------------

    /// <summary>All listeners.</summary>
    public Task<List<Listener>> GetListenersAsync(CancellationToken ct = default) => GetAsync<List<Listener>>("api/listeners", ct);

    /// <summary>Creates and starts a listener.</summary>
    public Task<Listener> AddListenerAsync(Listener listener, CancellationToken ct = default) =>
        SendAsync<Listener>(HttpMethod.Post, "api/listeners", listener, ct);

    /// <summary>Creates a reverse-proxy listener in front of <paramref name="target"/>.</summary>
    public Task<Listener> AddReverseListenerAsync(string name, string target, int port = 0, CancellationToken ct = default) =>
        AddListenerAsync(new Listener { Name = name, Mode = ListenerModes.Reverse, Target = target, Port = port }, ct);

    /// <summary>Removes a listener.</summary>
    public Task RemoveListenerAsync(string id, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, $"api/listeners/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>The base URL clients use to reach a listener, as seen from this machine.</summary>
    public async Task<Uri> GetListenerUrlAsync(string id, CancellationToken ct = default)
    {
        var listener = (await GetListenersAsync(ct).ConfigureAwait(false)).FirstOrDefault(l => l.Id == id)
                       ?? throw new MidwayApiException(HttpStatusCode.NotFound, $"No listener '{id}'.");
        return new UriBuilder(BaseAddress.Scheme, BaseAddress.Host, listener.Port).Uri;
    }

    // ---- exchanges ---------------------------------------------------------------------------

    /// <summary>Recorded exchanges, oldest first, optionally filtered by an expression.</summary>
    /// <param name="filter">Expression, e.g. <c>"POST /orders status&gt;=400"</c>.</param>
    /// <param name="afterId">Only exchanges with a larger id.</param>
    /// <param name="limit">At most this many, the newest.</param>
    /// <param name="ct">Cancellation.</param>
    public Task<List<ExchangeSummary>> GetExchangesAsync(string? filter = null, long afterId = 0, int limit = 1000, CancellationToken ct = default) =>
        GetAsync<List<ExchangeSummary>>($"api/exchanges?filter={Uri.EscapeDataString(filter ?? "")}&afterId={afterId}&limit={limit}", ct);

    /// <summary>One exchange with headers and bodies.</summary>
    public Task<Exchange> GetExchangeAsync(long id, CancellationToken ct = default) => GetAsync<Exchange>($"api/exchanges/{id}", ct);

    /// <summary>Deletes recorded exchanges (all, or those matching <paramref name="filter"/>).</summary>
    public Task ClearAsync(string? filter = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/exchanges?filter={Uri.EscapeDataString(filter ?? "")}", null, ct);

    /// <summary>The id of the newest exchange, 0 when there is none. Pass it as <c>afterId</c> to only see what happens next.</summary>
    public async Task<long> GetLastIdAsync(CancellationToken ct = default) =>
        (await GetExchangesAsync(limit: 1, ct: ct).ConfigureAwait(false)).LastOrDefault()?.Id ?? 0;

    /// <summary>Sends an exchange again, optionally changed; returns the new exchange's id.</summary>
    public async Task<long> ReplayAsync(long id, RequestEdit? edit = null, CancellationToken ct = default) =>
        (await SendAsync<IdResult>(HttpMethod.Post, $"api/exchanges/{id}/replay", edit, ct).ConfigureAwait(false)).Id;

    /// <summary>Sends a hand-made request through Midway; returns the exchange's id.</summary>
    public async Task<long> ComposeAsync(ComposeRequest request, CancellationToken ct = default) =>
        (await SendAsync<IdResult>(HttpMethod.Post, "api/compose", request, ct).ConfigureAwait(false)).Id;

    /// <summary>All recorded exchanges (or those matching <paramref name="filter"/>) as a HAR document.</summary>
    public async Task<string> ExportHarAsync(string? filter = null, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(HttpMethod.Get, $"api/exchanges/export?format=har&filter={Uri.EscapeDataString(filter ?? "")}", null, ct).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until a finished exchange matches <paramref name="filter"/> and returns it in full.
    /// Exchanges recorded before the call count too, unless <paramref name="afterId"/> excludes them.
    /// </summary>
    /// <exception cref="TimeoutException">Nothing matched in time.</exception>
    public async Task<Exchange> WaitForExchangeAsync(string filter, TimeSpan? timeout = null, long afterId = 0, CancellationToken ct = default)
    {
        var hit = await PollAsync(filter, Scoped(filter, "state:completed or state:mocked or state:failed or state:aborted"), afterId, timeout, ct).ConfigureAwait(false);
        return await GetExchangeAsync(hit.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Waits until a finished exchange satisfies <paramref name="predicate"/>.</summary>
    /// <exception cref="TimeoutException">Nothing matched in time.</exception>
    public async Task<Exchange> WaitForExchangeAsync(Func<Exchange, bool> predicate, TimeSpan? timeout = null, long afterId = 0, CancellationToken ct = default)
    {
        using var cts = Deadline(timeout, ct);
        var seen = afterId;
        try
        {
            while (true)
            {
                foreach (var summary in await GetExchangesAsync(afterId: seen, ct: cts.Token).ConfigureAwait(false))
                {
                    if (!ExchangeStates.IsFinal(summary.State)) break;
                    seen = summary.Id;
                    var exchange = await GetExchangeAsync(summary.Id, cts.Token).ConfigureAwait(false);
                    if (predicate(exchange)) return exchange;
                }

                await Task.Delay(100, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No exchange matched the predicate within {Effective(timeout).TotalSeconds:0.#} s.");
        }
    }

    /// <summary>Waits until an exchange matching <paramref name="filter"/> is held at a breakpoint.</summary>
    /// <exception cref="TimeoutException">Nothing paused in time.</exception>
    public async Task<Exchange> WaitForPausedAsync(string? filter = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var hit = await PollAsync(filter ?? "", Scoped(filter, "state:pausedRequest or state:pausedResponse"), 0, timeout, ct).ConfigureAwait(false);
        return await GetExchangeAsync(hit.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Counts finished exchanges matching <paramref name="filter"/>.</summary>
    public async Task<int> CountAsync(string? filter = null, CancellationToken ct = default) =>
        (await GetExchangesAsync(filter, limit: int.MaxValue, ct: ct).ConfigureAwait(false)).Count;

    /// <summary>
    /// Throws when any exchange failed: a 5xx, an upstream error or an abort. Narrow it with
    /// <paramref name="scope"/>, e.g. <c>"listener:api"</c>.
    /// </summary>
    /// <exception cref="MidwayAssertionException">At least one exchange failed.</exception>
    public Task AssertNoFailuresAsync(string? scope = null, long afterId = 0, CancellationToken ct = default) =>
        AssertNoneAsync(Scoped(scope, "status>=500 or state:failed or state:aborted"), "failed", afterId, ct);

    /// <summary>Throws when any exchange matches <paramref name="filter"/>.</summary>
    /// <exception cref="MidwayAssertionException">At least one exchange matched.</exception>
    public async Task AssertNoneAsync(string filter, string? because = null, long afterId = 0, CancellationToken ct = default)
    {
        var hits = await GetExchangesAsync(filter, afterId, int.MaxValue, ct).ConfigureAwait(false);
        if (hits.Count == 0) return;
        var lines = hits.Take(20).Select(e => $"  #{e.Id} {e.Method} {e.Url} → {(e.Status?.ToString() ?? e.State)}{(e.Error is null ? "" : " (" + e.Error + ")")}");
        throw new MidwayAssertionException(
            $"{hits.Count} exchange(s) {because ?? "matched '" + filter + "'"}:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}", hits);
    }

    /// <summary>Throws unless exactly <paramref name="count"/> exchanges match <paramref name="filter"/>.</summary>
    /// <exception cref="MidwayAssertionException">The count differs.</exception>
    public async Task AssertCountAsync(string filter, int count, long afterId = 0, CancellationToken ct = default)
    {
        var hits = await GetExchangesAsync(filter, afterId, int.MaxValue, ct).ConfigureAwait(false);
        if (hits.Count != count)
            throw new MidwayAssertionException($"Expected {count} exchange(s) matching '{filter}', found {hits.Count}.", hits);
    }

    // ---- rules -------------------------------------------------------------------------------

    /// <summary>All rules, in the order they run.</summary>
    public Task<List<Rule>> GetRulesAsync(CancellationToken ct = default) => GetAsync<List<Rule>>("api/rules", ct);

    /// <summary>Replaces all rules.</summary>
    public Task<List<Rule>> SetRulesAsync(IEnumerable<Rule> rules, CancellationToken ct = default) =>
        SendAsync<List<Rule>>(HttpMethod.Put, "api/rules", rules.ToList(), ct);

    /// <summary>Adds a rule at the end and returns it with its id.</summary>
    public Task<Rule> AddRuleAsync(Rule rule, CancellationToken ct = default) => SendAsync<Rule>(HttpMethod.Post, "api/rules", rule, ct);

    /// <summary>Changes a rule.</summary>
    public Task<Rule> UpdateRuleAsync(Rule rule, CancellationToken ct = default) =>
        SendAsync<Rule>(HttpMethod.Put, $"api/rules/{Uri.EscapeDataString(rule.Id)}", rule, ct);

    /// <summary>Removes a rule.</summary>
    public Task RemoveRuleAsync(string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/rules/{Uri.EscapeDataString(id)}", null, ct);

    /// <summary>
    /// Adds a rule for as long as the returned handle lives:
    /// <c>await using var _ = await midway.UseRuleAsync(Rule.Matching("GET /prices").FailWithStatus(503));</c>
    /// </summary>
    public async Task<RuleHandle> UseRuleAsync(Rule rule, CancellationToken ct = default) =>
        new(this, await AddRuleAsync(rule, ct).ConfigureAwait(false));

    /// <summary>Answers matching requests with a fixed response for as long as the handle lives.</summary>
    public Task<RuleHandle> MockAsync(string when, int status, string? body = null, string? contentType = null, CancellationToken ct = default) =>
        UseRuleAsync(Rule.Matching(when).Named($"mock {when}").Mock(status, body, contentType), ct);

    /// <summary>Answers matching requests with JSON for as long as the handle lives.</summary>
    public Task<RuleHandle> MockJsonAsync(string when, object value, int status = 200, CancellationToken ct = default) =>
        UseRuleAsync(Rule.Matching(when).Named($"mock {when}").MockJson(value, status), ct);

    /// <summary>Delays matching requests for as long as the handle lives.</summary>
    public Task<RuleHandle> DelayAsync(string when, TimeSpan delay, CancellationToken ct = default) =>
        UseRuleAsync(Rule.Matching(when).Named($"delay {when}").Delay(delay), ct);

    /// <summary>Fails matching requests with a status for as long as the handle lives.</summary>
    public Task<RuleHandle> FailAsync(string when, int status = 503, CancellationToken ct = default) =>
        UseRuleAsync(Rule.Matching(when).Named($"fail {when}").FailWithStatus(status), ct);

    /// <summary>Pauses matching exchanges for as long as the handle lives.</summary>
    public Task<RuleHandle> BreakAsync(string when, BreakOn on = BreakOn.Request, CancellationToken ct = default) =>
        UseRuleAsync(Rule.Matching(when).Named($"break {when}").Breakpoint(on), ct);

    /// <summary>Checks an expression and returns its syntax tree and canonical form.</summary>
    public Task<ParseResult> ParseAsync(string expression, CancellationToken ct = default) =>
        SendAsync<ParseResult>(HttpMethod.Post, "api/expressions/parse", new { text = expression }, ct);

    // ---- breakpoints -------------------------------------------------------------------------

    /// <summary>Exchanges currently held at a breakpoint.</summary>
    public Task<List<Exchange>> GetPausedAsync(CancellationToken ct = default) => GetAsync<List<Exchange>>("api/paused", ct);

    /// <summary>Lets a paused exchange go on, edited or not, mocked or aborted.</summary>
    public Task ResumeAsync(long id, ResumeRequest decision, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/paused/{id}/resume", decision, ct);

    /// <summary>Lets a paused exchange go on unchanged.</summary>
    public Task ContinueAsync(long id, CancellationToken ct = default) => ResumeAsync(id, new ResumeRequest(), ct);

    /// <summary>Drops a paused exchange.</summary>
    public Task AbortAsync(long id, CancellationToken ct = default) => ResumeAsync(id, new ResumeRequest { Action = "abort" }, ct);

    /// <summary>Lets every paused exchange go on unchanged.</summary>
    public Task ContinueAllAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, "api/paused/resume-all", null, ct);

    // ---- live events -------------------------------------------------------------------------

    /// <summary>Midway's live event stream: new and changed exchanges, listeners, rules, pauses.</summary>
    public async IAsyncEnumerable<MidwayEvent> WatchAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var path = "api/events" + (_apiKey is null ? "" : "?key=" + Uri.EscapeDataString(_apiKey));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), Encoding.UTF8);

        string? type = null;
        var data = new StringBuilder();
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) yield break;
            if (line.Length == 0)
            {
                if (type is not null && data.Length > 0)
                {
                    using var doc = JsonDocument.Parse(data.ToString());
                    yield return new MidwayEvent(type, doc.RootElement.Clone());
                }

                type = null;
                data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal)) type = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal)) data.Append(line[5..].TrimStart());
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    // ---- plumbing ----------------------------------------------------------------------------

    private async Task<ExchangeSummary> PollAsync(string filter, string expression, long afterId, TimeSpan? timeout, CancellationToken ct)
    {
        using var cts = Deadline(timeout, ct);
        try
        {
            while (true)
            {
                var hits = await GetExchangesAsync(expression, afterId, 1, cts.Token).ConfigureAwait(false);
                if (hits.Count > 0) return hits[^1];
                await Task.Delay(100, cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No exchange matched '{filter}' within {Effective(timeout).TotalSeconds:0.#} s.");
        }
    }

    private static string Scoped(string? scope, string condition) =>
        string.IsNullOrWhiteSpace(scope) ? condition : $"({scope}) ({condition})";

    private TimeSpan Effective(TimeSpan? timeout) => timeout ?? DefaultTimeout;

    private CancellationTokenSource Deadline(TimeSpan? timeout, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Effective(timeout));
        return cts;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var response = await SendRawAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(MidwayJson.Options, ct).ConfigureAwait(false))!;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(MidwayJson.Options, ct).ConfigureAwait(false))!;
    }

    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendRawAsync(method, path, body, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: MidwayJson.Options);
        if (_apiKey is not null) request.Headers.Add("X-Midway-Key", _apiKey);
        var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return response;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string message;
        try
        {
            using var doc = JsonDocument.Parse(text);
            message = doc.RootElement.TryGetProperty("error", out var error) ? error.GetString() ?? text : text;
        }
        catch (JsonException)
        {
            message = text;
        }

        response.Dispose();
        throw new MidwayApiException(response.StatusCode, $"Midway answered {(int)response.StatusCode}: {message}");
    }

    private sealed record IdResult(long Id);
}

/// <summary>A rule that lives until the handle is disposed.</summary>
public sealed class RuleHandle : IAsyncDisposable
{
    private readonly MidwayClient _client;

    internal RuleHandle(MidwayClient client, Rule rule)
    {
        _client = client;
        Rule = rule;
    }

    /// <summary>The rule as Midway stored it.</summary>
    public Rule Rule { get; }

    /// <summary>Removes the rule.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _client.RemoveRuleAsync(Rule.Id).ConfigureAwait(false);
        }
        catch (MidwayApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            // already gone
        }
    }
}
