using System;
using System.IO;
using System.Linq;
using LuaTools.Infrastructure.Operations;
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

    [Fact]
    public void Completed_Operation_Is_Not_Interrupted()
    {
        var store = new OperationJournalStore(_dir);
        var journal = store.Begin("install-mode", "Bst", new[] { "stage", "copy" }, SystemClock.Instance);
        journal.StepDone("stage");
        journal.StepDone("copy");
        journal.Complete();

        Assert.Empty(store.ScanInterrupted());
    }

    [Fact]
    public void Killed_Mid_Operation_Scans_As_Interrupted_With_Truthful_Progress()
    {
        // Simulates a process kill after step 1 of 3: no Complete/Fail ever runs. The scan
        // must surface the record with exactly the steps that completed — this is what makes
        // recovery possible instead of guesswork.
        var store = new OperationJournalStore(_dir);
        var journal = store.Begin("revert-vanilla", "steam", new[] { "stop-steam", "restore", "restart" }, SystemClock.Instance);
        journal.StepDone("stop-steam");
        // process dies here — no further calls

        var interrupted = store.ScanInterrupted();
        var rec = Assert.Single(interrupted);
        Assert.Equal("revert-vanilla", rec.Kind);
        Assert.Equal("in-progress", rec.State);
        Assert.Equal("done", rec.Steps.First(s => s.Name == "stop-steam").State);
        Assert.Equal("pending", rec.Steps.First(s => s.Name == "restore").State);
    }

    [Fact]
    public void Failed_Operation_Records_The_Error_And_Is_Not_Interrupted()
    {
        var store = new OperationJournalStore(_dir);
        var journal = store.Begin("install-mode", "Bst", new[] { "stage" }, SystemClock.Instance);
        journal.StepFailed("stage");
        journal.Fail("download broken");

        Assert.Empty(store.ScanInterrupted());
        OperationRecord rec = ReadOnlyRecord(store);
        Assert.Equal("failed", rec.State);
        Assert.Equal("download broken", rec.Error);
    }

    [Fact]
    public void Journal_File_Is_Valid_Json_After_Every_Step()
    {
        // The atomic-rewrite contract: a reader at any point in time sees a complete document,
        // never a torn one. (The atomicity itself is AtomicFileWriter's tested job; here we
        // prove every journal transition produces parseable output.)
        var store = new OperationJournalStore(_dir);
        var journal = store.Begin("install-mode", "Bst", new[] { "a", "b" }, SystemClock.Instance);
        Assert.Single(store.ScanInterrupted());
        journal.StepDone("a");
        Assert.Single(store.ScanInterrupted());
        journal.StepDone("b");
        journal.Complete();
        Assert.Empty(store.ScanInterrupted());
    }

    private OperationRecord ReadOnlyRecord(OperationJournalStore store)
    {
        string file = Directory.EnumerateFiles(_dir, "op-*.json").Single();
        return System.Text.Json.JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(file))!;
    }
}
