using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

// TEST-003: concurrency contract of the single-flight guard — one effective fetch per key,
// coherent results for every consumer, clean state after failures, no orphaned entries.
public class InFlightGuardTests
{
    private readonly InFlightGuard<long, string?> _g = new();

    [Fact]
    public async Task HundredConcurrent_SingleProducer_SameResult()
    {
        int produced = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 100).Select(_ => _g.RunAsync(
            42L,
            async _ => { Interlocked.Increment(ref produced); await gate.Task; return "hit"; },
            CancellationToken.None)).ToList();

        await Task.Delay(50);                    // let all 100 race in while producer is parked
        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, produced);               // exactly ONE effective fetch
        Assert.All(results, r => Assert.Equal("hit", r));
        Assert.Equal(0, _g.InFlightCount);       // no orphaned entries
    }

    [Fact]
    public async Task ConsumerCancel_DoesNotKillSharedProducer()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = new CancellationTokenSource();
        int produced = 0;

        var cancelling = _g.RunAsync(7L,
            async _ => { Interlocked.Increment(ref produced); await gate.Task; return "ok"; },
            cts.Token);
        var waiting = _g.RunAsync(7L,
            async _ => { Interlocked.Increment(ref produced); await gate.Task; return "ok"; },
            CancellationToken.None);

        await Task.Delay(50);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelling);

        gate.SetResult();
        Assert.Equal("ok", await waiting);       // the other consumer still gets the result
        Assert.Equal(1, produced);               // producer finished once, unharmed
        Assert.Equal(0, _g.InFlightCount);
    }

    [Fact]
    public async Task ProducerFailure_AllConsumersSeeError_StateClean()
    {
        var boom = new InvalidOperationException("producer died");
        var results = Enumerable.Range(0, 10).Select(_ =>
            _g.RunAsync(9L, _ => Task.FromException<string?>(boom), CancellationToken.None)).ToList();

        foreach (var t in results)
            await Assert.ThrowsAsync<InvalidOperationException>(() => t);

        Assert.Equal(0, _g.InFlightCount);       // faulted entry removed
    }

    [Fact]
    public async Task AfterFailure_NextCallRetriesProducer()
    {
        int attempts = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _g.RunAsync(3L,
            _ => { Interlocked.Increment(ref attempts); return Task.FromException<string?>(new InvalidOperationException()); },
            CancellationToken.None));

        var ok = await _g.RunAsync(3L,
            _ => { Interlocked.Increment(ref attempts); return Task.FromResult<string?>("recovered"); },
            CancellationToken.None);

        Assert.Equal("recovered", ok);
        Assert.Equal(2, attempts);               // not pinned to the faulted task
    }

    [Fact]
    public async Task DifferentKeys_IndependentProducers()
    {
        int produced = 0;
        var (a, b) = (
            await _g.RunAsync(1L, _ => { Interlocked.Increment(ref produced); return Task.FromResult<string?>("a"); }),
            await _g.RunAsync(2L, _ => { Interlocked.Increment(ref produced); return Task.FromResult<string?>("b"); }));

        Assert.Equal("a", a);
        Assert.Equal("b", b);
        Assert.Equal(2, produced);               // one fetch each — no false sharing
    }
}
