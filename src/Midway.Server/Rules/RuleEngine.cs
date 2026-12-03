using System.Text.Json;
using Midway.Client;
using Midway.Client.Expressions;
using Midway.Server.Infrastructure;

namespace Midway.Server.Rules;

/// <summary>A rule ready to run: its condition compiled, its phases known.</summary>
public sealed class CompiledRule(Rule rule, Func<IExchangeView, bool> condition, bool needsResponse)
{
    public Rule Rule { get; } = rule;
    public Func<IExchangeView, bool> Condition { get; } = condition;

    /// <summary>The condition looks at the response; actions without a phase then run at the response.</summary>
    public bool NeedsResponse { get; } = needsResponse;

    public string PhaseOf(RuleAction action) =>
        action.Phase ?? (NeedsResponse && action.Type is not ActionTypes.Redirect and not ActionTypes.SetQuery
            ? Phases.Response
            : ActionTypes.DefaultPhase(action.Type));

    /// <summary>True when the rule has something to do once the response is back.</summary>
    public bool HasResponseWork =>
        Rule.Actions.Any(a => PhaseOf(a) == Phases.Response || (a.Type == ActionTypes.Breakpoint && a.On is BreakOn.Response or BreakOn.Both));
}

/// <summary>The rules, in order: persisted user rules plus the ones the app host seeds.</summary>
public sealed class RuleEngine
{
    private static readonly HashSet<string> ResponseFields = ["status", "rh", "resbody", "resjson", "ressize", "type", "duration"];

    private readonly MidwayPaths _paths;
    private readonly EventHub _events;
    private readonly Lock _gate = new();
    private List<CompiledRule> _rules = [];

    public RuleEngine(MidwayPaths paths, EventHub events, IConfiguration config)
    {
        _paths = paths;
        _events = events;

        var persisted = JsonFile.Read<List<Rule>>(paths.Rules) ?? [];
        var seeded = ReadConfigRules(config);

        // Config rules are owned by the app host: rebuilt on every start, but they keep the place
        // somebody dragged them to in the UI.
        var merged = new List<Rule>();
        foreach (var rule in persisted)
        {
            if (rule.Source != "config") merged.Add(rule);
            else if (seeded.FirstOrDefault(s => s.Id == rule.Id) is { } fresh)
            {
                fresh.Enabled = rule.Enabled;
                merged.Add(fresh);
                seeded.Remove(fresh);
            }
        }

        merged.InsertRange(0, seeded);
        _rules = merged.Select(Compile).ToList();
    }

    public IReadOnlyList<CompiledRule> Snapshot
    {
        get { lock (_gate) return _rules; }
    }

    public List<Rule> All
    {
        get { lock (_gate) return _rules.Select(r => r.Rule).ToList(); }
    }

    /// <summary>Replaces the whole list (the UI reorders this way).</summary>
    /// <exception cref="ExpressionException">A condition is invalid.</exception>
    public List<Rule> SetAll(IEnumerable<Rule> rules)
    {
        var previous = All.ToDictionary(r => r.Id);
        var compiled = rules.Select(rule =>
        {
            Normalize(rule);
            if (previous.TryGetValue(rule.Id, out var old))
            {
                rule.Hits = old.Hits;
                rule.Source = old.Source;
            }

            return Compile(rule);
        }).ToList();
        return Commit(compiled);
    }

    /// <exception cref="ExpressionException">The condition is invalid.</exception>
    public Rule Add(Rule rule)
    {
        Normalize(rule);
        rule.Source = "user";
        rule.Hits = 0;
        var compiled = Compile(rule);
        lock (_gate)
        {
            if (_rules.Any(r => r.Rule.Id == rule.Id)) rule.Id = NewId();
            Commit([.. _rules, compiled]);
        }

        return rule;
    }

    /// <exception cref="ExpressionException">The condition is invalid.</exception>
    public Rule? Update(string id, Rule rule)
    {
        lock (_gate)
        {
            var index = _rules.FindIndex(r => r.Rule.Id == id);
            if (index < 0) return null;
            rule.Id = id;
            Normalize(rule);
            rule.Hits = _rules[index].Rule.Hits;
            rule.Source = _rules[index].Rule.Source;
            var next = _rules.ToList();
            next[index] = Compile(rule);
            Commit(next);
            return rule;
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var next = _rules.Where(r => r.Rule.Id != id).ToList();
            if (next.Count == _rules.Count) return false;
            Commit(next);
            return true;
        }
    }

    public void Hit(CompiledRule rule)
    {
        lock (_hitGate) rule.Rule.Hits++;
    }

    private readonly Lock _hitGate = new();

    /// <summary>Publishes hit counters; called now and then rather than on every hit.</summary>
    public void PublishHits() => _events.Publish("rules", All);

    private List<Rule> Commit(List<CompiledRule> next)
    {
        lock (_gate) _rules = next;
        var rules = next.Select(r => r.Rule).ToList();
        JsonFile.Write(_paths.Rules, rules.Select(r => r.Source == "config" ? new Rule { Id = r.Id, Source = "config", Enabled = r.Enabled, When = r.When } : r).ToList());
        _events.Publish("rules", rules);
        return rules;
    }

    private static CompiledRule Compile(Rule rule)
    {
        var parsed = MidwayExpression.Parse(rule.When);
        if (!parsed.Ok) throw new ExpressionException($"Rule '{rule.Name}': {parsed.Error!.Message}", parsed.Error.Position);
        foreach (var action in rule.Actions) Validate(rule, action);
        return new CompiledRule(rule, MidwayExpression.Compile(parsed.Ast), References(parsed.Ast, ResponseFields));
    }

    private static void Validate(Rule rule, RuleAction action)
    {
        string? problem = action.Type switch
        {
            ActionTypes.Breakpoint or ActionTypes.Mock or ActionTypes.Tag or ActionTypes.SetStatus or ActionTypes.Fail => null,
            ActionTypes.Redirect when string.IsNullOrWhiteSpace(action.Url) || !Uri.TryCreate(action.Url, UriKind.Absolute, out _) => "redirect needs an absolute url",
            ActionTypes.SetHeader or ActionTypes.RemoveHeader or ActionTypes.SetQuery when string.IsNullOrWhiteSpace(action.Name) => $"{action.Type} needs a name",
            ActionTypes.ReplaceBody when string.IsNullOrEmpty(action.Find) => "replaceBody needs find",
            ActionTypes.SetJson when string.IsNullOrWhiteSpace(action.Path) => "setJson needs a path",
            ActionTypes.Delay when action.Ms is null or < 0 => "delay needs ms",
            ActionTypes.Redirect or ActionTypes.SetHeader or ActionTypes.RemoveHeader or ActionTypes.SetQuery or ActionTypes.ReplaceBody
                or ActionTypes.SetBody or ActionTypes.SetJson or ActionTypes.Delay => null,
            _ => $"unknown action '{action.Type}'",
        };
        if (problem is not null) throw new ExpressionException($"Rule '{rule.Name}': {problem}", 0);
        if (action.Phase is not null and not Phases.Request and not Phases.Response)
            throw new ExpressionException($"Rule '{rule.Name}': phase must be request or response", 0);
        if (action is { Type: ActionTypes.SetStatus, Phase: Phases.Request })
            throw new ExpressionException($"Rule '{rule.Name}': setStatus only works on the response", 0);
        if (action is { Type: ActionTypes.ReplaceBody, Regex: true })
        {
            try { _ = new System.Text.RegularExpressions.Regex(action.Find!); }
            catch (ArgumentException e) { throw new ExpressionException($"Rule '{rule.Name}': {e.Message}", 0); }
        }
    }

    private static bool References(ExprNode? node, HashSet<string> fields) => node switch
    {
        AndNode a => a.Children.Any(c => References(c, fields)),
        OrNode o => o.Children.Any(c => References(c, fields)),
        NotNode n => References(n.Child, fields),
        CondNode c => fields.Contains(c.Field),
        _ => false,
    };

    private static void Normalize(Rule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = NewId();
        rule.When ??= "";
        rule.Actions ??= [];
        if (string.IsNullOrWhiteSpace(rule.Name))
            rule.Name = string.IsNullOrWhiteSpace(rule.When) ? "Every request" : rule.When;
    }

    private static string NewId() => "r" + Guid.NewGuid().ToString("N")[..8];

    private static List<Rule> ReadConfigRules(IConfiguration config)
    {
        var json = config["MIDWAY_RULES"];
        var rules = new List<Rule>();
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                rules = JsonSerializer.Deserialize<List<Rule>>(json, MidwayJson.Options) ?? [];
            }
            catch (JsonException e)
            {
                Console.Error.WriteLine($"midway: MIDWAY_RULES is not valid JSON ({e.Message}); ignoring it");
            }
        }

        for (var i = 0; i < rules.Count; i++)
        {
            rules[i].Source = "config";
            if (string.IsNullOrWhiteSpace(rules[i].Id)) rules[i].Id = $"config-{i + 1}";
            Normalize(rules[i]);
        }

        // An invalid seeded rule must not keep Midway from starting; it is reported and dropped.
        return rules.Where(r =>
        {
            try
            {
                Compile(r);
                return true;
            }
            catch (ExpressionException e)
            {
                Console.Error.WriteLine($"midway: ignoring rule from MIDWAY_RULES: {e.Message}");
                return false;
            }
        }).ToList();
    }
}
