using System.Security.Cryptography;
using Midway.Client;
using Midway.Client.Expressions;
using Midway.Server.Infrastructure;

namespace Midway.Server.Store;

/// <summary>The recorded exchanges, newest last, bounded by <see cref="Settings.MaxExchanges"/>.</summary>
public sealed class ExchangeStore(SettingsStore settings, EventHub events)
{
    private static readonly TimeSpan RetryWindow = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly LinkedList<ExchangeRecord> _order = new();
    private readonly Dictionary<long, LinkedListNode<ExchangeRecord>> _byId = [];
    private readonly Dictionary<string, (long Id, DateTimeOffset Time)> _lastByKey = [];
    private long _nextId;

    /// <summary>Gives the record its id and, when recording is on, keeps it.</summary>
    public void Add(ExchangeRecord record)
    {
        record.Id = Interlocked.Increment(ref _nextId);
        if (!settings.Current.Recording) return;

        lock (_gate)
        {
            DetectRetry(record);
            _byId[record.Id] = _order.AddLast(record);
            Evict();
        }

        events.Publish("exchange", record.ToSummary());
    }

    /// <summary>Adds an already finished record (an import) with its own state.</summary>
    public void AddImported(ExchangeRecord record)
    {
        record.Id = Interlocked.Increment(ref _nextId);
        lock (_gate)
        {
            _byId[record.Id] = _order.AddLast(record);
            Evict();
        }

        events.Publish("exchange", record.ToSummary());
    }

    /// <summary>Tells everybody the record changed.</summary>
    public void Changed(ExchangeRecord record)
    {
        bool kept;
        lock (_gate) kept = _byId.ContainsKey(record.Id);
        if (kept) events.Publish("exchange", record.ToSummary());
    }

    public ExchangeRecord? Get(long id)
    {
        lock (_gate) return _byId.TryGetValue(id, out var node) ? node.Value : null;
    }

    /// <summary>Records matching an expression, oldest first, at most <paramref name="limit"/> of the newest.</summary>
    /// <exception cref="ExpressionException">The filter is invalid.</exception>
    public List<ExchangeRecord> Query(string? filter, long afterId = 0, int limit = 1000)
    {
        var match = MidwayExpression.Compile(filter);
        List<ExchangeRecord> snapshot;
        lock (_gate) snapshot = [.. _order];

        var result = new List<ExchangeRecord>();
        for (var i = snapshot.Count - 1; i >= 0 && result.Count < limit; i--)
        {
            var record = snapshot[i];
            if (record.Id <= afterId) break;
            bool hit;
            lock (record.Sync) hit = match(record);
            if (hit) result.Add(record);
        }

        result.Reverse();
        return result;
    }

    /// <summary>Removes all records, or those matching <paramref name="filter"/>.</summary>
    public void Clear(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            lock (_gate)
            {
                _order.Clear();
                _byId.Clear();
                _lastByKey.Clear();
            }

            events.Publish("cleared", new { ids = (long[]?)null });
            return;
        }

        var ids = Query(filter, limit: int.MaxValue).Select(r => r.Id).ToArray();
        lock (_gate)
        {
            foreach (var id in ids)
            {
                if (_byId.Remove(id, out var node)) _order.Remove(node);
            }
        }

        events.Publish("cleared", new { ids });
    }

    private void Evict()
    {
        var max = settings.Current.MaxExchanges;
        var node = _order.First;
        while (_order.Count > max && node is not null)
        {
            var next = node.Next;
            // Something still running or paused stays until it is done; it is what someone is looking at.
            if (ExchangeStates.IsFinal(node.Value.State))
            {
                _byId.Remove(node.Value.Id);
                _order.Remove(node);
            }

            node = next;
        }
    }

    /// Aspire's resilience handler gives up after ~10 s and sends the same request again. Marking
    /// the repeat lets the UI show one attempt with its retries instead of a confusing pile.
    private void DetectRetry(ExchangeRecord record)
    {
        var key = record.Listener + " " + record.Method + " " + record.Url + " " + Convert.ToHexString(SHA256.HashData(record.RequestBody));
        if (_lastByKey.TryGetValue(key, out var last) && record.Time - last.Time < RetryWindow &&
            _byId.TryGetValue(last.Id, out var previousNode))
        {
            var previous = previousNode.Value;
            bool retryWorthy;
            lock (previous.Sync)
            {
                retryWorthy = previous.State is ExchangeStates.Failed or ExchangeStates.Aborted or ExchangeStates.Pending
                    or ExchangeStates.PausedRequest or ExchangeStates.PausedResponse || previous.Status >= 500;
            }

            if (retryWorthy) record.RetryOf = previous.RetryOf ?? previous.Id;
        }

        _lastByKey[key] = (record.Id, record.Time);
        if (_lastByKey.Count > 10_000) _lastByKey.Clear();
    }
}
