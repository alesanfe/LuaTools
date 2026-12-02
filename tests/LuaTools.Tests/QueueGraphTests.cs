using System.IO;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-QUEUE-005: the operation graph — <see cref="DownloadJob.DependsOn"/> edges order queued
/// work, propagate failures as honest cancellations, refuse cycles at enqueue, and survive a
/// restart through <see cref="JobSpec.DependsOn"/>.
/// </summary>
public sealed class QueueGraphTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-qgraph-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    private DownloadQueue NewQueue()
    {
        Directory.CreateDirectory(_tmp);
        return new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(_tmp, "queue.json")));
    }

    private static DownloadJob Job(string key, IReadOnlyList<string>? deps = null,
        Func<CancellationToken, Task<DownloadedFile>>? run = null) => new(
        Kind: DownloadKind.Tool,
        DedupeKey: key,
        AppId: 1,
        Title: key,
        SubTitle: "",
        CoverPath: null,
        DownloadAsync: (_, _, ct) => run?.Invoke(ct) ?? Task.FromResult(new DownloadedFile("x", key)),
        InstallAsync: (_, _, _) => Task.FromResult(new JobResult(true, null)),
        DependsOn: deps);

    private static async Task WaitForAsync(Func<bool> pred, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < ms)
            await Task.Delay(15).ConfigureAwait(false);
        Assert.True(pred(), "timed out waiting for queue state");
    }

    [Fact]
    public async Task Dependent_Waits_Until_Dependency_Completes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var q = NewQueue();
        await q.StartAsync(default);
        try
        {
            var dep = q.Enqueue(Job("dep", run: async ct =>
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                return new DownloadedFile("x", "dep");
            }));
            var dependent = q.Enqueue(Job("child", deps: ["dep"]));

            await WaitForAsync(() => dep.Status == DownloadStatus.Downloading);
            await Task.Delay(150);
            Assert.Equal(DownloadStatus.Queued, dependent.Status); // still gated

            gate.TrySetResult();
            await WaitForAsync(() => dependent.Status is DownloadStatus.Downloading
                or DownloadStatus.Installing or DownloadStatus.Completed);
            await WaitForAsync(() => dependent.Status == DownloadStatus.Completed);
        }
        finally
        {
            gate.TrySetResult();
            await q.StopAsync(default);
        }
    }

    [Fact]
    public async Task Dependent_Cancels_When_Dependency_Fails()
    {
        var q = NewQueue();
        await q.StartAsync(default);
        try
        {
            var dep = q.Enqueue(Job("dep", run: _ => throw new InvalidOperationException("nope")));
            var dependent = q.Enqueue(Job("child", deps: ["dep"]));

            await WaitForAsync(() => dependent.Status == DownloadStatus.Cancelled);
            // NullAppStrings resolves to the key name — what matters is WHICH key was used.
            Assert.Equal(nameof(StringKey.Downloads_Err_Dependency), dependent.Message);
            // The dependent's delegates never ran — a failed prerequisite must not run dependents.
            Assert.Equal(0, dependent.BytesRead);
        }
        finally
        {
            await q.StopAsync(default);
        }
    }

    [Fact]
    public async Task Missing_Dependency_Counts_As_Satisfied()
    {
        // An edge is ordering, not proof-of-execution: a dep that finished and was dismissed
        // (or was never enqueued) does not block.
        var q = NewQueue();
        await q.StartAsync(default);
        try
        {
            var dependent = q.Enqueue(Job("child", deps: ["never-seen"]));
            await WaitForAsync(() => dependent.Status == DownloadStatus.Completed);
        }
        finally
        {
            await q.StopAsync(default);
        }
    }

    [Fact]
    public async Task Self_Dependency_Fails_At_Enqueue()
    {
        var q = NewQueue();
        await q.StartAsync(default);
        try
        {
            var item = q.Enqueue(Job("loop", deps: ["loop"]));
            Assert.Equal(DownloadStatus.Failed, item.Status);
            Assert.Contains(q.History, h => h.Status == DownloadStatus.Failed);
        }
        finally
        {
            await q.StopAsync(default);
        }
    }

    [Fact]
    public void Mutual_Cycle_Fails_At_Enqueue()
    {
        // A cycle can only persist when both items coexist unsettled — enqueue with the pump
        // down so both are present when the second arrives (deps missing at pump-time count as
        // satisfied, so an already-gone dep is not a cycle).
        var q = NewQueue(); // pump never started → everything stays Queued
        var a = q.Enqueue(Job("a", deps: ["b"]));
        var b = q.Enqueue(Job("b", deps: ["a"]));

        Assert.Equal(DownloadStatus.Queued, a.Status);
        Assert.Equal(DownloadStatus.Failed, b.Status); // cycle caught at enqueue
    }

    [Fact]
    public async Task Cascade_Of_Cancellations_Propagates()
    {
        // a fails → b (depends on a) cancels → c (depends on b) cancels. One settle kick per level.
        var q = NewQueue();
        await q.StartAsync(default);
        try
        {
            q.Enqueue(Job("a", run: _ => throw new InvalidOperationException("nope")));
            q.Enqueue(Job("b", deps: ["a"]));
            var c = q.Enqueue(Job("c", deps: ["b"]));

            await WaitForAsync(() => c.Status == DownloadStatus.Cancelled);
            // The failing job settles Failed; only its dependents cascade to Cancelled.
            Assert.Equal(DownloadStatus.Failed, q.Items[0].Status);
            Assert.Equal(DownloadStatus.Cancelled, q.Items[1].Status);
            Assert.Equal(DownloadStatus.Cancelled, q.Items[2].Status);
        }
        finally
        {
            await q.StopAsync(default);
        }
    }

    [Fact]
    public void JobSpec_DependsOn_RoundTrips()
    {
        var spec = new JobSpec(DownloadKind.Manifest, "k", 1, "t", "s",
            DependsOn: ["dep-a", "dep-b"]);
        string json = System.Text.Json.JsonSerializer.Serialize(spec);
        var back = System.Text.Json.JsonSerializer.Deserialize<JobSpec>(json);
        Assert.Equal(["dep-a", "dep-b"], back!.DependsOn);
    }
}
