using System.IO;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-QUEUE-001: the queue's concurrency policy — global cap, per-kind (provider) cap, per-drive
/// cap — plus the pump honoring it and re-reading settings live.
/// </summary>
public sealed class QueueConcurrencyPolicyTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-qcap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { /* best effort */ }
    }

    private SettingsService NewSettings() =>
        new(Path.Combine(_tmp, "settings.json"), Path.Combine(_tmp, "secrets"));

    private static DownloadItem Item(DownloadKind kind, string? outputPath = null, string? source = null) =>
        new(Job(kind, "k-" + Guid.NewGuid().ToString("N"), outputPath, source));

    private static DownloadJob Job(DownloadKind kind, string key, string? outputPath = null, string? source = null) => new(
        Kind: kind,
        DedupeKey: key,
        AppId: 1,
        Title: key,
        SubTitle: "",
        CoverPath: null,
        DownloadAsync: (_, _, _) => Task.FromResult(new DownloadedFile("x", key)),
        InstallAsync: (_, _, _) => Task.FromResult(new JobResult(true, null)),
        OutputPath: outputPath,
        Source: source);

    // ── Policy units ─────────────────────────────────────────────────

    [Fact]
    public void Unlimited_Admits_Everything()
    {
        var p = QueueConcurrencyPolicy.Unlimited;
        var inFlight = Enumerable.Range(0, 50).Select(_ => Item(DownloadKind.Manifest)).ToList();
        Assert.True(p.Admits(Item(DownloadKind.Depot), inFlight));
    }

    [Fact]
    public void Global_Cap_Stops_At_The_Limit()
    {
        var p = new QueueConcurrencyPolicy(GlobalMax: 2, DepotMax: 0, PerDriveMax: 0);
        var two = new List<DownloadItem> { Item(DownloadKind.Manifest), Item(DownloadKind.Dlc) };
        Assert.False(p.Admits(Item(DownloadKind.Tool), two));
        Assert.True(p.Admits(Item(DownloadKind.Tool), two.Take(1).ToList()));
    }

    [Fact]
    public void Depot_Cap_Counts_Only_Depot_Items()
    {
        var p = new QueueConcurrencyPolicy(0, DepotMax: 1, PerDriveMax: 0);
        var manifestInFlight = new List<DownloadItem> { Item(DownloadKind.Manifest), Item(DownloadKind.Manifest) };
        Assert.True(p.Admits(Item(DownloadKind.Depot), manifestInFlight)); // manifests don't occupy depot slots

        var depotInFlight = new List<DownloadItem> { Item(DownloadKind.Depot) };
        Assert.False(p.Admits(Item(DownloadKind.Depot), depotInFlight));
        Assert.True(p.Admits(Item(DownloadKind.Manifest), depotInFlight)); // other kinds unaffected
    }

    [Fact]
    public void Drive_Cap_Groups_By_Output_Root()
    {
        var p = new QueueConcurrencyPolicy(0, 0, PerDriveMax: 1);
        var onC = new List<DownloadItem> { Item(DownloadKind.Depot, @"C:\SteamLibrary\out") };

        Assert.False(p.Admits(Item(DownloadKind.Depot, @"c:\other\dir"), onC));   // same drive (case-insensitive)
        Assert.True(p.Admits(Item(DownloadKind.Depot, @"D:\libs\out"), onC));     // different drive
        Assert.True(p.Admits(Item(DownloadKind.Depot, null), onC));               // no path → no drive → free axis
    }

    [Fact]
    public void Host_Cap_Groups_By_Job_Source()
    {
        var p = new QueueConcurrencyPolicy(0, 0, 0, PerHostMax: 1);
        var luaToolsInFlight = new List<DownloadItem> { Item(DownloadKind.Manifest, source: "lua.tools") };

        Assert.False(p.Admits(Item(DownloadKind.Dlc, source: "Lua.Tools"), luaToolsInFlight)); // same host family (case-insensitive)
        Assert.True(p.Admits(Item(DownloadKind.Manifest, source: "hubcap"), luaToolsInFlight)); // different host
        Assert.True(p.Admits(Item(DownloadKind.Tool, source: null), luaToolsInFlight));         // unknown host → free axis
    }

    [Fact]
    public void FromSettings_Maps_Defaults_And_Overrides()
    {
        var s = NewSettings();
        var defaults = QueueConcurrencyPolicy.FromSettings(s);
        Assert.Equal(0, defaults.GlobalMax);   // unlimited, historical behavior
        Assert.Equal(1, defaults.DepotMax);    // downloader serializes anyway — keep the row honest
        Assert.Equal(0, defaults.PerDriveMax);
        Assert.Equal(0, defaults.PerHostMax);

        s.MaxConcurrentDownloads = 3;
        s.MaxConcurrentDepotDownloads = 2;
        s.MaxConcurrentPerDrive = 1;
        s.MaxConcurrentPerHost = 2;
        var p = QueueConcurrencyPolicy.FromSettings(s);
        Assert.Equal(3, p.GlobalMax);
        Assert.Equal(2, p.DepotMax);
        Assert.Equal(1, p.PerDriveMax);
        Assert.Equal(2, p.PerHostMax);
    }

    [Fact]
    public void Lone_Setting_Still_Writes_The_File()
    {
        // The empty-check used to be a hand-maintained field list — any field left out meant a
        // user whose ONLY change was that setting silently lost it. Now reflection covers all
        // of AppSettings; pin the newest field so a regression is caught.
        var file = Path.Combine(_tmp, "lone.json");
        var s = new SettingsService(file) { MaxConcurrentPerHost = 4 };
        Assert.True(File.Exists(file));
        var reloaded = new SettingsService(file);
        Assert.Equal(4, reloaded.MaxConcurrentPerHost);
    }

    // ── Pump integration ─────────────────────────────────────────────

    [Fact]
    public async Task Pump_Honors_The_Global_Cap()
    {
        var dir = Path.Combine(_tmp, "q");
        Directory.CreateDirectory(dir);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        DownloadJob BlockingJob(string key) => new(
            Kind: DownloadKind.Tool,
            DedupeKey: key,
            AppId: 1,
            Title: key,
            SubTitle: "",
            CoverPath: null,
            DownloadAsync: async (_, _, ct) =>
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                return new DownloadedFile("x", key);
            },
            InstallAsync: (_, _, _) => Task.FromResult(new JobResult(true, null)));

        var q = new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            policySource: () => new QueueConcurrencyPolicy(GlobalMax: 1, DepotMax: 0, PerDriveMax: 0));

        await q.StartAsync(default);
        try
        {
            var first = q.Enqueue(BlockingJob("a"));
            var second = q.Enqueue(BlockingJob("b"));

            await WaitForAsync(() => first.Status == DownloadStatus.Downloading);
            Assert.Equal(DownloadStatus.Queued, second.Status); // cap holds the second back

            gate.TrySetResult();
            await WaitForAsync(() => !first.IsActive && !second.IsActive);
            Assert.Equal(DownloadStatus.Completed, first.Status);
            Assert.Equal(DownloadStatus.Completed, second.Status); // started once the slot freed
        }
        finally
        {
            gate.TrySetResult();
            await q.StopAsync(default);
        }
    }

    private static async Task WaitForAsync(Func<bool> pred, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!pred() && sw.ElapsedMilliseconds < ms)
            await Task.Delay(15).ConfigureAwait(false);
        Assert.True(pred(), "timed out waiting for queue state");
    }
}
