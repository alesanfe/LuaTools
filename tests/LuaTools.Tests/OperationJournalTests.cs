using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LuaTools.Infrastructure.Operations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LuaTools.Tests;

/// <summary>DEBT-004: the journal is the recovery contract — whatever happens to the process,
/// the on-disk record must truthfully say what was intended and where execution stopped.</summary>
public sealed class OperationJournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lt-journal-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private OperationJournalStore FreshStore() => new(_dir);

    [Fact]
    public void Completed_Operation_Is_Not_Interrupted()
    {
        var store = FreshStore();
        var journal = store.Begin("install-mode", "Bst", new[] { "stage", "copy" }, SystemClock.Instance);
        journal.StepDone("stage");
        journal.StepDone("copy");
        journal.Complete();

        Assert.Empty(store.ScanInterrupted());
        Assert.Empty(FreshStore().ScanInterrupted());
    }

    [Fact]
    public void Killed_Mid_Operation_Scans_As_Interrupted_With_Truthful_Progress()
    {
        // Simulates a process kill after step 1 of 3: no Complete/Fail ever runs. The owning store
        // still treats the operation as live; a NEW store instance models the post-restart scan.
        var owner = FreshStore();
        var journal = owner.Begin("revert-vanilla", "steam", new[] { "stop-steam", "restore", "restart" }, SystemClock.Instance);
        journal.StepDone("stop-steam");
        // process dies here — no further calls

        Assert.Empty(owner.ScanInterrupted()); // same-process scan must never mislabel the live operation
        var interrupted = FreshStore().ScanInterrupted();
        var rec = Assert.Single(interrupted);
        Assert.Equal("revert-vanilla", rec.Kind);
        Assert.Equal("in-progress", rec.State);
        Assert.Equal("done", rec.Steps.First(s => s.Name == "stop-steam").State);
        Assert.Equal("pending", rec.Steps.First(s => s.Name == "restore").State);
    }

    [Fact]
    public void ScanInProgress_Includes_Live_Operations_Without_Marking_Them_Interrupted()
    {
        var owner = FreshStore();
        var journal = owner.Begin("install-mode", "Bst", new[] { "stage" }, SystemClock.Instance);

        var live = Assert.Single(owner.ScanInProgress());
        Assert.Equal(journal.Id, live.Id);
        Assert.True(owner.IsLive(journal.Id));
        Assert.Empty(owner.ScanInterrupted());

        journal.Complete();
        Assert.Empty(owner.ScanInProgress());
        Assert.False(owner.IsLive(journal.Id));
    }

    [Fact]
    public void Failed_Operation_Records_The_Error_And_Is_Not_Interrupted()
    {
        var store = FreshStore();
        var journal = store.Begin("install-mode", "Bst", new[] { "stage" }, SystemClock.Instance);
        journal.StepFailed("stage");
        journal.Fail("download broken");

        Assert.Empty(FreshStore().ScanInterrupted());
        OperationRecord rec = ReadOnlyRecord();
        Assert.Equal("failed", rec.State);
        Assert.Equal("download broken", rec.Error);
    }

    [Fact]
    public void Journal_File_Is_Valid_Json_After_Every_Step()
    {
        // The atomic-rewrite contract: a reader at any point in time sees a complete document,
        // never a torn one. (The atomicity itself is AtomicFileWriter's tested job; here we
        // prove every journal transition produces parseable output.)
        var store = FreshStore();
        var journal = store.Begin("install-mode", "Bst", new[] { "a", "b" }, SystemClock.Instance);
        Assert.Single(FreshStore().ScanInterrupted());
        journal.StepDone("a");
        Assert.Single(FreshStore().ScanInterrupted());
        journal.StepDone("b");
        journal.Complete();
        Assert.Empty(FreshStore().ScanInterrupted());
    }

    [Fact]
    public void Operation_Ids_Are_Unique_Even_In_The_Same_Second_And_Process()
    {
        var clock = new FrozenClock(new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.Zero));
        var store = FreshStore();

        var first = store.Begin("install-mode", "Bst", new[] { "stage" }, clock);
        var second = store.Begin("install-mode", "Bst", new[] { "stage" }, clock);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, Directory.EnumerateFiles(_dir, "op-*.json").Count());
    }

    [Fact]
    public void Options_RoundTrip_Through_The_Journal()
    {
        var store = FreshStore();
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clean-luas"] = "true",
            ["steam-was-running"] = "false",
        };
        store.Begin("revert-vanilla", "steam", new[] { "stop-steam" }, SystemClock.Instance, options);

        var rec = Assert.Single(FreshStore().ScanInterrupted());
        Assert.NotNull(rec.Options);
        Assert.Equal("true", rec.Options!["clean-luas"]);
        Assert.Equal("false", rec.Options["steam-was-running"]);
    }

    [Fact]
    public void Recovery_Handoff_Supersedes_The_Interrupted_Record_Without_Rewriting_Progress()
    {
        var crashed = FreshStore()
            .Begin("install-mode", "Bst", new[] { "stage", "copy" }, SystemClock.Instance);
        crashed.StepDone("stage");

        var recoveryStore = FreshStore();
        var recovery = recoveryStore.Begin("install-mode", "Bst", new[] { "stage", "copy" }, SystemClock.Instance);
        Assert.True(recoveryStore.TryMarkRecoveryStarted(crashed.Id, "resume", recovery.Id, SystemClock.Instance));

        var scan = FreshStore().ScanInterrupted();
        var rec = Assert.Single(scan);
        Assert.Equal(recovery.Id, rec.Id); // the live recovery op is visible to a new process, the original no longer is

        OperationRecord original = ReadOnlyRecord(crashed.Id);
        Assert.Equal("superseded", original.State);
        Assert.Equal("resume", original.RecoveryAction);
        Assert.Equal(recovery.Id, original.RecoveryOperationId);
        Assert.NotNull(original.RecoveryUtc);
        Assert.Equal("done", original.Steps.First(s => s.Name == "stage").State);
        Assert.Equal("pending", original.Steps.First(s => s.Name == "copy").State);
    }

    [Fact]
    public void Malformed_Or_PathTraversal_Journal_Ids_Are_Not_Recovery_Input()
    {
        Directory.CreateDirectory(_dir);
        var hostile = new OperationRecord("../outside", "install-mode", "Bst",
            "2026-12-13T20:00:00.0000000+00:00", "in-progress", null,
            new[] { new OperationStep("stage", "pending") });
        File.WriteAllText(Path.Combine(_dir, "op-hostile.json"), JsonSerializer.Serialize(hostile));

        var mismatched = hostile with { Id = "op-different" };
        File.WriteAllText(Path.Combine(_dir, "op-mismatch.json"), JsonSerializer.Serialize(mismatched));

        Assert.Empty(FreshStore().ScanInterrupted());
        Assert.False(FreshStore().TryMarkRecoveryStarted("../outside", "resume", "op-valid-1", SystemClock.Instance));
    }

    [Fact]
    public void Production_DI_Registration_Wires_The_Journal_Store()
    {
        // Regression guard for the feature's silent-failure mode: Microsoft DI fills optional
        // constructor parameters when the service is registered, but only if IPlatformPaths is
        // actually in the production graph. Use the real registration chain, then redirect paths
        // and settings into this test's temp directory before anything is instantiated.
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddCoreServices()
            .AddObservability()
            .AddCaching()
            .AddManifestSources();
        LuaTools.Presentation.ServiceCollectionExtensions.AddAuthentication(services);
        services.AddSteamIntegration();
        services.AddSingleton<LuaTools.Application.Abstractions.IPlatformPaths>(new TestPaths(_dir));
        services.AddSingleton(new LuaTools.Infrastructure.Configuration.SettingsService(
            Path.Combine(_dir, "settings.json"), secretsDir: _dir));

        using var provider = services.BuildServiceProvider();
        var unlocker = provider.GetRequiredService<LuaTools.Infrastructure.Platform.UnlockerService>();

        Assert.NotNull(unlocker.JournalStore);
        Assert.Same(provider.GetRequiredService<OperationJournalStore>(), unlocker.JournalStore);
    }

    private sealed class TestPaths(string dataDir) : LuaTools.Application.Abstractions.IPlatformPaths
    {
        public string DataDir => dataDir;
        public string CacheDir => dataDir;
        public string ConfigDir => dataDir;
        public string LogsDir => dataDir;
        public string SecretsDir => dataDir;
        public string VaultDir => dataDir;
        public string DepotCacheDir => dataDir;
        public string QueueFile => Path.Combine(dataDir, "queue.json");
    }

    private OperationRecord ReadOnlyRecord(string? id = null)
    {
        string file = id is null
            ? Directory.EnumerateFiles(_dir, "op-*.json").Single()
            : Path.Combine(_dir, id + ".json");
        return JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(file))!;
    }

    private sealed class FrozenClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
        public DateTimeOffset Now { get; } = now;
    }
}
