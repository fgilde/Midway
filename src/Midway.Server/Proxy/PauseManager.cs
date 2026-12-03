using System.Collections.Concurrent;
using Midway.Client;
using Midway.Server.Infrastructure;
using Midway.Server.Store;

namespace Midway.Server.Proxy;

/// <summary>Holds exchanges at breakpoints until somebody (the UI, a test, a timeout) lets them go.</summary>
public sealed class PauseManager(EventHub events, ExchangeStore store)
{
    private readonly ConcurrentDictionary<long, (ExchangeRecord Record, TaskCompletionSource<ResumeRequest> Decision)> _paused = new();

    public IEnumerable<ExchangeRecord> Paused => _paused.Values.Select(p => p.Record).OrderBy(r => r.Id);

    /// <summary>Waits for a decision. Times out into "continue unchanged".</summary>
    /// <exception cref="OperationCanceledException">The client went away.</exception>
    public async Task<ResumeRequest> WaitAsync(ExchangeRecord record, string state, int timeoutSeconds, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<ResumeRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _paused[record.Id] = (record, decision);
        lock (record.Sync) record.State = state;
        store.Changed(record);
        events.Publish("paused", record.ToDetail());

        var started = DateTimeOffset.UtcNow;
        try
        {
            return timeoutSeconds > 0
                ? await decision.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct)
                : await decision.Task.WaitAsync(ct);
        }
        catch (TimeoutException)
        {
            lock (record.Sync) record.Modified(null, "breakpoint", state == ExchangeStates.PausedRequest ? Phases.Request : Phases.Response,
                $"continued unchanged after {timeoutSeconds} s at the breakpoint");
            return new ResumeRequest();
        }
        finally
        {
            _paused.TryRemove(record.Id, out _);
            var pausedMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds;
            lock (record.Sync)
            {
                if (state == ExchangeStates.PausedRequest) record.RequestPausedMs += pausedMs;
                else record.ResponsePausedMs += pausedMs;
                record.State = ExchangeStates.Pending;
            }

            events.Publish("resumed", new { id = record.Id });
            store.Changed(record);
        }
    }

    public bool Resume(long id, ResumeRequest decision) =>
        _paused.TryGetValue(id, out var paused) && paused.Decision.TrySetResult(decision);

    public int ResumeAll()
    {
        var count = 0;
        foreach (var paused in _paused.Values)
        {
            if (paused.Decision.TrySetResult(new ResumeRequest())) count++;
        }

        return count;
    }
}
