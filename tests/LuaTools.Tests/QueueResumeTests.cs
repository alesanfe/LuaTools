using System.IO;
using System.Text.Json;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>REL-002: persisted queue snapshots + specs → real resume on restart.</summary>
public class QueueResumeTests : IClassFixture<IntegrationTests.DispatcherHost>
{
    private readonly IntegrationTests.DispatcherHost _host;
    public QueueResumeTests(IntegrationTests.DispatcherHost host) => _host = host;

    private static string TmpDir() => Path.Combine(Path.GetTempPath(), "qr_" + Guid.NewGuid().ToString("N"));

    private static DownloadJob TrivialJob(JobSpec spec)
    {
        string staged = Path.Combine(Path.GetTempPath(), "resume_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(staged, "x");
        return new DownloadJob(spec.Kind, spec.DedupeKey, spec.AppId, spec.Title, spec.SubTitle, null,
            (_, _, _) => Task.FromResult(new DownloadedFile(staged, "staged")),
            (f, _, _) => Task.FromResult(new JobResult(true, "done")),
            Spec: spec);
    }

    [Fact]
    public async Task A_Specd_Snapshot_Is_Rebuilt_And_Run_On_Start()
    {
        string dir = TmpDir();
        Directory.CreateDirectory(dir);
        var spec = new JobSpec(DownloadKind.Manifest, "manifest:1234", 1234, "Game", "src");
        var snapshot = new QueueSnapshot(QueuePersistence.CurrentVersion,
        [
            new QueueItemSnapshot(spec.DedupeKey, "Manifest", 1234, "Game", "src",
                "Queued", 0, DateTimeOffset.UtcNow, null, spec)
        ]);
        File.WriteAllText(Path.Combine(dir, "queue.json"), JsonSerializer.Serialize(snapshot));

        var queue = _host.D.Invoke(() => new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(_host.D),
            jobRebuilder: TrivialJob));

        await queue.StartAsync(default);

        // The spec'd snapshot became a real item (and completed: TrivialJob has no real work).
        // On a fast box it can finish before this read — then it already lives in history, which
        // is equally good evidence the rebuild ran. Under suite load the dispatcher can lag behind
        // StartAsync, so poll briefly instead of reading once.
        var item = (DownloadItem?)null;
        var done = false;
        for (int i = 0; i < 40 && item is null && !done; i++)
        {
            item = _host.D.Invoke(() => queue.Items.FirstOrDefault(j => j.Job.DedupeKey == "manifest:1234"));
            done = item is null && _host.D.Invoke(() => queue.History.Any(h => h.Id == "manifest:1234"));
            if (item is null && !done) await Task.Delay(50);
        }
        Assert.True(item is not null || done, "rebuilt item is neither queued nor in history");

        // …and the persisted snapshot was consumed: a second restart must not replay it. The
        // file may still exist (a finish/save can rewrite it), but it holds zero active items.
        // The save runs on the dispatcher *after* the state change this test just waited for —
        // under suite load it can lag a cycle, so poll the file (bounded) like above.
        string file = Path.Combine(dir, "queue.json");
        var consumed = false;
        for (int i = 0; i < 40 && !consumed; i++)
        {
            if (!File.Exists(file)) { consumed = true; break; }
            string text;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs))
                text = sr.ReadToEnd();
            var replay = JsonSerializer.Deserialize<QueueSnapshot>(text);
            consumed = replay is null || replay.Items.Count == 0;
            if (!consumed) await Task.Delay(50);
        }
        Assert.True(consumed, "snapshot still lists an active item — a restart would replay it");

        await queue.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    /// <summary>LT-QUEUE-003: a depot snapshot's checkpoint survives the restart — the resumed
    /// item keeps the verified depots and is flagged to re-hash the interrupted one.</summary>
    [Fact]
    public async Task A_Depot_Snapshot_Restores_Its_Checkpoint()
    {
        string dir = TmpDir();
        Directory.CreateDirectory(dir);
        var spec = new JobSpec(DownloadKind.Depot, "depot:5", 5, "G", "s",
            Depots: [new DepotSpec(501, null, null, 1)],
            OutDir: dir);
        var snapshot = new QueueSnapshot(QueuePersistence.CurrentVersion,
        [
            new QueueItemSnapshot(spec.DedupeKey, "Depot", 5, "G", "s",
                "Downloading", 1024, DateTimeOffset.UtcNow, dir, spec, [501, 502])
        ]);
        File.WriteAllText(Path.Combine(dir, "queue.json"), JsonSerializer.Serialize(snapshot));

        var queue = _host.D.Invoke(() => new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(_host.D),
            jobRebuilder: TrivialJob));
        await queue.StartAsync(default);

        var item = _host.D.Invoke(() => queue.Items.FirstOrDefault(j => j.Job.DedupeKey == "depot:5"));
        Assert.NotNull(item);
        Assert.Equal([501L, 502L], item!.CompletedDepots.OrderBy(x => x).ToList());
        Assert.True(item.NeedsValidate);

        await queue.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    /// <summary>LT-QUEUE-002: mid-run transitions persist too — a crash while an item sits in
    /// Downloading must replay Downloading, not just the Queued state from enqueue time.</summary>
    [Fact]
    public async Task A_Running_Transition_Lands_On_Disk()
    {
        string dir = TmpDir();
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "queue.json");
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var spec = new JobSpec(DownloadKind.Manifest, "manifest:block", 1, "G", "s");
        var queue = _host.D.Invoke(() => new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), file),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(_host.D)));
        await queue.StartAsync(default);

        var job = new DownloadJob(spec.Kind, spec.DedupeKey, spec.AppId, spec.Title, spec.SubTitle, null,
            async (_, _, ct) => { await gate.Task; return new DownloadedFile("x", "x"); },
            (f, _, _) => Task.FromResult(new JobResult(true, "done")),
            Spec: spec);
        _host.D.Invoke(() => queue.Enqueue(job));

        // Debounced persist (~250 ms) + dispatcher lag — poll for the Downloading state.
        // Read with ReadWrite|Delete share: File.ReadAllText (share=Read) would deny the atomic
        // writer's File.Replace and make the queued write land as a swallowed IOException —
        // the reader must not sabotage the thing it's observing.
        // 10 s window, not 3: under full-suite load the shared test dispatcher backs up and the
        // debounced persist lands late — the write is guaranteed to arrive, only its timing isn't.
        var seen = false;
        for (int i = 0; i < 200 && !seen; i++)
        {
            if (File.Exists(file))
            {
                string text;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    text = sr.ReadToEnd();
                var snap = JsonSerializer.Deserialize<QueueSnapshot>(text);
                seen = snap?.Items.Any(it => it.Status == "Downloading") == true;
            }
            if (!seen) await Task.Delay(50);
        }
        gate.TrySetResult(true);
        Assert.True(seen, "queue.json never recorded the Downloading transition");

        await queue.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task A_Specless_Snapshot_Still_Gets_An_Interrupted_History_Entry()
    {
        string dir = TmpDir();
        Directory.CreateDirectory(dir);
        var snapshot = new QueueSnapshot(QueuePersistence.CurrentVersion,
        [
            new QueueItemSnapshot("old:1", "Manifest", 7, "Legacy", "src",
                "Downloading", 42, DateTimeOffset.UtcNow, null) // no Spec — pre-REL-002 shape
        ]);
        File.WriteAllText(Path.Combine(dir, "queue.json"), JsonSerializer.Serialize(snapshot));

        var queue = _host.D.Invoke(() => new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(_host.D),
            jobRebuilder: TrivialJob));

        await queue.StartAsync(default);

        var hist = _host.D.Invoke(() => queue.History.FirstOrDefault(h => h.Record.Id == "interrupted-old:1"));
        Assert.NotNull(hist);
        await queue.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task A_Rebuild_Failure_Degrades_To_Interrupted_History()
    {
        string dir = TmpDir();
        Directory.CreateDirectory(dir);
        var spec = new JobSpec(DownloadKind.Depot, "depot:9", 9, "G", "s"); // no Depots/OutDir → rebuild throws
        var snapshot = new QueueSnapshot(QueuePersistence.CurrentVersion,
        [
            new QueueItemSnapshot("depot:9", "Depot", 9, "G", "s", "Queued", 0, DateTimeOffset.UtcNow, null, spec)
        ]);
        File.WriteAllText(Path.Combine(dir, "queue.json"), JsonSerializer.Serialize(snapshot));

        var queue = _host.D.Invoke(() => new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            uiOverride: new LuaTools.Presentation.Services.Platform.DispatcherUiMarshaller(_host.D),
            jobRebuilder: _ => throw new DownloadAbortedException("bad spec")));

        await queue.StartAsync(default);
        var hist = _host.D.Invoke(() => queue.History.FirstOrDefault(h => h.Record.Id == "interrupted-depot:9"));
        Assert.NotNull(hist);
        await queue.StopAsync(default);
        try { Directory.Delete(dir, true); } catch { }
    }
}
