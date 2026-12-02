using Xunit;

namespace LuaTools.Tests;

/// <summary>LT-ACF-002: per-resource reader/writer locks — concurrent shared readers, exclusive
/// writers, timeout and cancellation, and writer preference once a writer is queued.</summary>
public class ResourceLockServiceTests
{
    private readonly ResourceLockService _locks = new();

    [Fact]
    public async Task Shared_Locks_Run_Concurrently()
    {
        var first = await _locks.AcquireAsync("res", ResourceLockMode.Shared);
        var second = await _locks.AcquireAsync("res", ResourceLockMode.Shared,
            TimeSpan.FromSeconds(5)); // would time out if readers serialized
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task Exclusive_Blocks_Exclusive_Until_Release()
    {
        var held = await _locks.AcquireAsync("res");
        var order = new List<string>();
        var waiter = Task.Run(async () =>
        {
            await using var w = await _locks.AcquireAsync("res");
            order.Add("second");
        });

        await Task.Delay(100);
        order.Add("first");
        await held.DisposeAsync();
        await waiter.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["first", "second"], order);
    }

    [Fact]
    public async Task Exclusive_Blocks_Shared_Readers()
    {
        var held = await _locks.AcquireAsync("res");
        bool acquired = false;
        var waiter = Task.Run(async () =>
        {
            await using var r = await _locks.AcquireAsync("res", ResourceLockMode.Shared);
            acquired = true;
        });

        await Task.Delay(100);
        Assert.False(acquired);
        await held.DisposeAsync();
        await waiter.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(acquired);
    }

    [Fact]
    public async Task Queued_Writer_Blocks_New_Readers_Writer_Preference()
    {
        var reader = await _locks.AcquireAsync("res", ResourceLockMode.Shared);

        // Writer queues behind the reader.
        var writerTask = Task.Run(async () =>
        {
            await using var w = await _locks.AcquireAsync("res");
        });
        await Task.Delay(80);

        // A NEW reader must NOT jump the queued writer — otherwise writers starve.
        var lateReaderAcquired = new TaskCompletionSource();
        var readerTask = Task.Run(async () =>
        {
            await using var r = await _locks.AcquireAsync("res", ResourceLockMode.Shared);
            lateReaderAcquired.SetResult();
        });
        await Task.Delay(80);
        Assert.False(lateReaderAcquired.Task.IsCompleted);

        await reader.DisposeAsync();
        await Task.WhenAll(writerTask, readerTask).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Timeout_Throws_When_Lock_Is_Held()
    {
        var held = await _locks.AcquireAsync("busy");
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => _locks.AcquireAsync(
                "busy", ResourceLockMode.Exclusive, TimeSpan.FromMilliseconds(80)));
        }
        finally { await held.DisposeAsync(); }
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var held = await _locks.AcquireAsync("cancellable");
        using var cts = new CancellationTokenSource(80);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _locks.AcquireAsync(
            "cancellable", ResourceLockMode.Exclusive, null, cts.Token));
        await held.DisposeAsync();
    }

    [Fact]
    public async Task Different_Resources_Dont_Block()
    {
        var held = await _locks.AcquireAsync("res-a");
        var other = await _locks.AcquireAsync("res-b", ResourceLockMode.Exclusive,
            TimeSpan.FromSeconds(5));
        await held.DisposeAsync();
        await other.DisposeAsync();
    }

    [Fact]
    public async Task Double_Dispose_Is_Safe()
    {
        var held = await _locks.AcquireAsync("res");
        await held.DisposeAsync();
        await held.DisposeAsync(); // must not release twice or throw
        // And the lock is actually free again.
        var again = await _locks.AcquireAsync("res", ResourceLockMode.Exclusive, TimeSpan.FromSeconds(5));
        await again.DisposeAsync();
    }
}
