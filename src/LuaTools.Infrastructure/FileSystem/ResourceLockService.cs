using System.Collections.Concurrent;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// In-process reader/writer locks keyed by resource name (a normalized file path, an app id, …).
/// <see cref="AppManifestStore"/> takes an <see cref="ResourceLockMode.Exclusive"/> lock per ACF so
/// two concurrent queue jobs can't interleave a read-modify-write of the same manifest. Steam
/// itself is out-of-process — cross-process races are caught by the store's hash check instead.
/// </summary>
/// <remarks>
/// Writer-preferring: a queued writer blocks new readers, so a long read burst can't starve a
/// pending write. Slots are retained for the process lifetime; the set of distinct resources is
/// bounded (one per touched manifest/registry file) so no eviction bookkeeping is worth the race.
/// </remarks>
public sealed class ResourceLockService
{
    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hold <paramref name="resource"/> in <paramref name="mode"/> until the returned
    /// handle is disposed. <paramref name="timeout"/> covers the whole wait — queueing on the
    /// gate and the reader/writer queue share the same budget. <see cref="TimeoutException"/>
    /// when it expires, <see cref="OperationCanceledException"/> on cancellation.</summary>
    public async Task<IAsyncDisposable> AcquireAsync(
        string resource, ResourceLockMode mode = ResourceLockMode.Exclusive,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(resource);
        var slot = _slots.GetOrAdd(resource, static _ => new Slot());
        var deadline = timeout is { } t ? SystemClock.Instance.UtcNow + t : (DateTimeOffset?)null;

        if (mode == ResourceLockMode.Shared)
            await AcquireSharedAsync(slot, deadline, cancellationToken).ConfigureAwait(false);
        else
            await AcquireExclusiveAsync(slot, deadline, cancellationToken).ConfigureAwait(false);

        return new Releaser(slot, mode);
    }

    private static TimeSpan? Remaining(DateTimeOffset? deadline)
    {
        if (deadline is not { } d) return null;
        var left = d - SystemClock.Instance.UtcNow;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private static async Task WaitAsync(SemaphoreSlim sem, DateTimeOffset? deadline, CancellationToken ct)
    {
        if (Remaining(deadline) is { } left)
        {
            if (!await sem.WaitAsync(left, ct).ConfigureAwait(false))
                throw new TimeoutException("timed out waiting for a resource lock");
        }
        else
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task AcquireSharedAsync(Slot s, DateTimeOffset? deadline, CancellationToken ct)
    {
        await WaitAsync(s.Gate, deadline, ct).ConfigureAwait(false);
        if (!s.Writer && s.WaitingWriters == 0)
        {
            s.Readers++;
            s.Gate.Release();
            return;
        }
        s.WaitingReaders++;
        s.Gate.Release();

        try { await WaitAsync(s.ReaderQueue, deadline, ct).ConfigureAwait(false); }
        catch
        {
            await s.Gate.WaitAsync(ct).ConfigureAwait(false);
            s.WaitingReaders--;
            s.Gate.Release();
            throw;
        }
        await s.Gate.WaitAsync(ct).ConfigureAwait(false);
        s.WaitingReaders--;
        s.Readers++;
        s.Gate.Release();
    }

    private static async Task AcquireExclusiveAsync(Slot s, DateTimeOffset? deadline, CancellationToken ct)
    {
        await WaitAsync(s.Gate, deadline, ct).ConfigureAwait(false);
        s.WaitingWriters++;
        if (!s.Writer && s.Readers == 0)
        {
            s.WaitingWriters--;
            s.Writer = true;
            s.Gate.Release();
            return;
        }
        s.Gate.Release();

        try { await WaitAsync(s.WriterQueue, deadline, ct).ConfigureAwait(false); }
        catch
        {
            await s.Gate.WaitAsync(ct).ConfigureAwait(false);
            s.WaitingWriters--;
            WakeNext(s);
            s.Gate.Release();
            throw;
        }
        // The releaser set Writer=true and decremented WaitingWriters for us.
    }

    /// <summary>Pick the next owner under the gate: a queued writer first, else admit every queued
    /// reader as a batch (committed readers still win over writers that arrive mid-handoff).</summary>
    private static void WakeNext(Slot s)
    {
        if (s.WaitingWriters > 0)
        {
            s.WaitingWriters--;
            s.Writer = true;
            s.WriterQueue.Release();
        }
        else
        {
            int n = s.WaitingReaders;
            for (int i = 0; i < n; i++) s.ReaderQueue.Release();
        }
    }

    private sealed class Slot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly SemaphoreSlim ReaderQueue = new(0, int.MaxValue);
        public readonly SemaphoreSlim WriterQueue = new(0, int.MaxValue);
        public int Readers;
        public int WaitingReaders;
        public int WaitingWriters;
        public bool Writer;
    }

    private sealed class Releaser(Slot slot, ResourceLockMode mode) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            await slot.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (mode == ResourceLockMode.Shared)
                {
                    slot.Readers--;
                    if (slot.Readers == 0) WakeNext(slot);
                }
                else
                {
                    slot.Writer = false;
                    WakeNext(slot);
                }
            }
            finally { slot.Gate.Release(); }
        }
    }
}
