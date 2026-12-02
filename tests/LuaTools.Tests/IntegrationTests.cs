using System.IO;
using System.Windows.Threading;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// TEST-001: integration scenarios through the REAL queue — a live dispatcher thread runs the pump,
/// temp dirs isolate persistence and outputs. The pieces that must cooperate end-to-end:
/// enqueue → pump → download → install → history + queue snapshot + restart recovery.
/// </summary>
public class IntegrationTests : IClassFixture<IntegrationTests.DispatcherHost>
{
    private readonly DispatcherHost _host;
    public IntegrationTests(DispatcherHost host) => _host = host;

    /// <summary>An STA thread with a pumping dispatcher — DownloadQueue marshals work onto
    /// <see cref="Dispatcher.CurrentDispatcher"/>, so the queue must live on a real pump.
    /// Shared per test class: the single Application it creates outlives every queue
    /// (a disposed host would leave Application.Current pointing at a dead dispatcher).</summary>
    public sealed class DispatcherHost : IDisposable
    {
        private readonly Thread _thread;
        public Dispatcher D { get; }

        public DispatcherHost()
        {
            var ready = new ManualResetEventSlim();
            Dispatcher? d = null;
            _thread = new Thread(() =>
            {
                d = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            });
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.IsBackground = true; // never hold the test host alive
            _thread.Start();
            ready.Wait();
            D = d!;
        }

        public void Dispose()
        {
            D.InvokeShutdown();
            _thread.Join(5_000);
        }
    }

    private static string TmpDir() => Path.Combine(Path.GetTempPath(), "it_" + Guid.NewGuid().ToString("N"));

    private static DownloadQueue NewQueueOn(Dispatcher d, string dir) => d.Invoke(() =>
        new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(d)));

    private static DownloadJob Job(string key, Func<CancellationToken, Task<DownloadedFile>> download) => new(
        Kind: DownloadKind.Tool,
        DedupeKey: key,
        AppId: 1,
        Title: key,
        SubTitle: "",
        CoverPath: null,
        DownloadAsync: (_, _, ct) => download(ct),
        InstallAsync: (_, _, _) => Task.FromResult(new JobResult(true, null)),
        Source: "test://source",
        Verification: "sha256-verified");

    private static async Task<DownloadItem> WaitForAsync(Dispatcher d, Func<DownloadItem, bool> pred,
        Func<DownloadItem?> get, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        for (; ; )
        {
            var item = get();
            if (item is not null && pred(item)) return item;
            if (Environment.TickCount64 > deadline) throw new TimeoutException("state not reached");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Job_Runs_EndToEnd_Into_History_With_Provenance()
    {
        var host = _host;
        string dir = TmpDir();
        var q = NewQueueOn(host.D, dir);

        await q.StartAsync(default);

        var item = host.D.Invoke(() => q.Enqueue(Job("job-ok", ct =>
        {
            string path = Path.Combine(dir, "out.bin");
            File.WriteAllText(path, "payload");
            return Task.FromResult(new DownloadedFile(path, "out.bin"));
        })));

        var done = await WaitForAsync(host.D, i => i.Status == DownloadStatus.Completed,
            () => host.D.Invoke(() => q.Items.FirstOrDefault(i => i.Job.DedupeKey == "job-ok")));

        Assert.True((await done.Completion)?.Ok);

        var rec = host.D.Invoke(() => q.History.FirstOrDefault(h => h.Title == "job-ok"));
        Assert.NotNull(rec);
        Assert.Equal("sha256-verified", rec.Verification);
        Assert.Equal("test://source", rec.Source);

        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Restart_With_Pending_Job_Lands_In_History_As_Interrupted()
    {
        var host = _host;
        string dir = TmpDir();
        Directory.CreateDirectory(dir);

        // Simulate a crash: a queue.json snapshot exists with an active item.
        var snap = new QueueSnapshot(QueuePersistence.CurrentVersion,
        [
            new QueueItemSnapshot("job-left", "Tool", 1, "left-behind", "", "Downloading", 0,
                DateTimeOffset.UtcNow, dir)
        ]);
        File.WriteAllText(Path.Combine(dir, "queue.json"),
            System.Text.Json.JsonSerializer.Serialize(snap));

        var q = NewQueueOn(host.D, dir);
        await q.StartAsync(default);

        var rec = host.D.Invoke(() => q.History.FirstOrDefault(h => h.Title == "left-behind"));
        Assert.NotNull(rec);
        Assert.Equal(DownloadStatus.Cancelled, rec!.Status);

        // The snapshot was consumed — it won't be re-animated on the next start.
        Assert.False(File.Exists(Path.Combine(dir, "queue.json")));

        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Dedupe_Same_Key_Returns_Same_Item()
    {
        var host = _host;
        string dir = TmpDir();
        var q = NewQueueOn(host.D, dir);
        await q.StartAsync(default);

        var gate = new TaskCompletionSource();
        var a = host.D.Invoke(() => q.Enqueue(Job("dup", _ => gate.Task.ContinueWith(
            _ => new DownloadedFile("x", "x")))));
        var b = host.D.Invoke(() => q.Enqueue(Job("dup", _ => Task.FromResult(new DownloadedFile("y", "y")))));

        Assert.Same(a, b);
        Assert.Single(host.D.Invoke(() => q.Items.Where(i => i.Job.DedupeKey == "dup").ToList()));

        gate.SetResult();
        await WaitForAsync(host.D, i => i.Status == DownloadStatus.Completed, () => a);
        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Cancel_During_Download_Stops_The_Item()
    {
        var host = _host;
        string dir = TmpDir();
        var q = NewQueueOn(host.D, dir);
        await q.StartAsync(default);

        var started = new ManualResetEventSlim();
        var item = host.D.Invoke(() => q.Enqueue(Job("cancel-me", async ct =>
        {
            started.Set();
            await Task.Delay(Timeout.Infinite, ct); // blocks until cancelled
            return new DownloadedFile("x", "x");
        })));

        Assert.True(started.Wait(5_000));
        host.D.Invoke(() => q.Cancel(item));

        var done = await WaitForAsync(host.D, i => i.Status == DownloadStatus.Cancelled, () => item);
        Assert.Equal(DownloadStatus.Cancelled, done.Status);
        Assert.True(done.CanRetry);

        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Cancel_During_Install_Settles_As_Cancelled()
    {
        var host = _host;
        string dir = TmpDir();
        var q = NewQueueOn(host.D, dir);
        await q.StartAsync(default);

        // The install phase blocks on the token: cancellation must unwind the pump the same
        // way it does during the download phase — status Cancelled, retry still offered.
        var installing = new ManualResetEventSlim();
        var item = host.D.Invoke(() => q.Enqueue(new DownloadJob(
            Kind: DownloadKind.Tool,
            DedupeKey: "cancel-install",
            AppId: 1,
            Title: "cancel-install",
            SubTitle: "",
            CoverPath: null,
            DownloadAsync: (_, _, _) =>
            {
                string path = Path.Combine(dir, "payload.bin");
                File.WriteAllText(path, "x");
                return Task.FromResult(new DownloadedFile(path, "payload.bin"));
            },
            InstallAsync: async (_, _, ct) =>
            {
                installing.Set();
                await Task.Delay(Timeout.Infinite, ct);
                return new JobResult(true, null);
            },
            Source: "test://source",
            Verification: "sha256-verified")));

        Assert.True(installing.Wait(5_000));
        host.D.Invoke(() => q.Cancel(item));

        var done = await WaitForAsync(host.D, i => i.Status == DownloadStatus.Cancelled, () => item);
        Assert.True(done.CanRetry);

        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Provider_Failure_Propagates_As_Failed_With_Message()
    {
        var host = _host;
        string dir = TmpDir();
        var q = NewQueueOn(host.D, dir);
        await q.StartAsync(default);

        var item = host.D.Invoke(() => q.Enqueue(Job("fails", _ =>
            throw new InvalidOperationException("HTTP 503 from mirror"))));

        var done = await WaitForAsync(host.D, i => i.Status == DownloadStatus.Failed, () => item);
        Assert.True(done.CanRetry);
        Assert.NotNull(done.Message);

        await q.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }
}
