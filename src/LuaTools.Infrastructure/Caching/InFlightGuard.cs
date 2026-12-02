using System.Collections.Concurrent;

namespace LuaTools.Infrastructure.Caching;

/// <summary>
/// TEST-003: single-flight per key — N concurrent consumers share ONE producer task.
/// Correctness notes vs a naive <c>ConcurrentDictionary.GetOrAdd(k, _ => producer(ct))</c>:
/// <list type="bullet">
/// <item><c>GetOrAdd</c> may execute the value factory on racing threads; the discarded task
/// would still run → two real fetches. The <see cref="Lazy{T}"/> wrapper makes the producer
/// start exactly once.</item>
/// <item>The producer must NOT bind the first consumer's token — their cancellation would kill
/// the shared work for everyone. It runs on <see cref="CancellationToken.None"/>; each consumer
/// applies their own token to their await only.</item>
/// <item>The entry is removed when the producer settles, whatever the outcome — success,
/// failure or fault — so no orphaned in-flight rows survive, and the next caller retries.</item>
/// </list>
/// </summary>
public sealed class InFlightGuard<TKey, TResult> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Lazy<Task<TResult>>> _inFlight = new();

    /// <summary>Live producers (for diagnostics/tests — should settle to 0).</summary>
    public int InFlightCount => _inFlight.Count;

    /// <summary>Share the producer for <paramref name="key"/>; cancelling <paramref name="ct"/>
    /// abandons only THIS consumer's wait — the shared work continues for the others.</summary>
    public async Task<TResult> RunAsync(
        TKey key, Func<CancellationToken, Task<TResult>> producer, CancellationToken ct = default)
    {
#pragma warning disable VSTHRD011 // .Value only STARTS the async factory — it never blocks on it
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TResult>>( // (ProduceAsync() returns a hot
            () => ProduceAsync(), LazyThreadSafetyMode.ExecutionAndPublication)); // task), so no deadlock.
        return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
#pragma warning restore VSTHRD011

        async Task<TResult> ProduceAsync()
        {
            try { return await producer(CancellationToken.None).ConfigureAwait(false); }
            finally { _inFlight.TryRemove(key, out _); }
        }
    }
}
