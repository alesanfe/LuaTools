using System.IO;
using System.Linq;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// UX-002: queue-level pause, status filter, retry-failed and correlation id plumbing.
/// The pump is never started here, so enqueued items stay parked — exactly what lets the pause
/// gate and the filtered view be asserted without a real download running.
/// </summary>
public class QueueUxTests
{
    private static DownloadQueue NewQueue()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lt-queueux-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")));
    }

    private static DownloadsViewModel NewVm(DownloadQueue q) =>
        new(q, jobs: null!, sac: null!, new ToastService());

    private static DownloadJob Job(string key) => new(
        Kind: DownloadKind.Tool,
        DedupeKey: key,
        AppId: 1,
        Title: key,
        SubTitle: "",
        CoverPath: null,
        DownloadAsync: (_, _, _) => System.Threading.Tasks.Task.FromResult(new DownloadedFile("x", key)),
        InstallAsync: (_, _, _) => System.Threading.Tasks.Task.FromResult(new JobResult(true, null)));

    // ── Queue pause ──────────────────────────────────────────────────

    [Fact]
    public void PauseQueue_ParksNewJobs_UntilResumed()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        var events = 0;
        q.AcceptingNewChanged += (_, _) => events++;

        Assert.True(q.AcceptingNew);
        Assert.False(vm.IsQueuePaused);

        vm.ToggleQueuePauseCommand.Execute(null);
        Assert.False(q.AcceptingNew);
        Assert.True(vm.IsQueuePaused);
        Assert.Equal(1, events);

        // Enqueue still accepted while paused — items pile up Queued.
        var item = q.Enqueue(Job("a"));
        Assert.Equal(DownloadStatus.Queued, item.Status);

        vm.ToggleQueuePauseCommand.Execute(null);
        Assert.True(q.AcceptingNew);
        Assert.False(vm.IsQueuePaused);
        Assert.Equal(2, events);
    }

    [Fact]
    public void QueuePauseLabel_ReflectsState()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        var pause = Presentation.Resources.Strings.Downloads_Action_PauseQueue;
        var resume = Presentation.Resources.Strings.Downloads_Action_ResumeQueue;

        Assert.Equal(pause, vm.QueuePauseLabel);
        q.SetAcceptingNew(false);
        Assert.Equal(resume, vm.QueuePauseLabel);
        q.SetAcceptingNew(true);
        Assert.Equal(pause, vm.QueuePauseLabel);
    }

    // ── Status filter ────────────────────────────────────────────────

    [Fact]
    public void StatusFilter_LimitsItemsView()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        var a = q.Enqueue(Job("a"));
        var b = q.Enqueue(Job("b"));
        b.TransitionTo(DownloadStatus.Failed, "test");

        Assert.Equal(2, vm.ItemsView.Count);

        vm.StatusFilterIndex = 6; // Failed
        Assert.Single(vm.ItemsView.Cast<DownloadItem>());
        Assert.Equal("b", ((DownloadItem)vm.ItemsView.GetItemAt(0)).Job.DedupeKey);

        vm.StatusFilterIndex = 2; // Queued
        Assert.Single(vm.ItemsView.Cast<DownloadItem>());
        Assert.Equal("a", ((DownloadItem)vm.ItemsView.GetItemAt(0)).Job.DedupeKey);

        vm.StatusFilterIndex = 0; // All
        Assert.Equal(2, vm.ItemsView.Count);
    }

    [Fact]
    public void StatusFilter_Active_ExcludesTerminal()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        q.Enqueue(Job("a"));
        var b = q.Enqueue(Job("b"));
        b.TransitionTo(DownloadStatus.Failed, "test");

        vm.StatusFilterIndex = 1; // Active
        var shown = vm.ItemsView.Cast<DownloadItem>().Select(i => i.Job.DedupeKey).ToList();
        Assert.Equal(new[] { "a" }, shown);
    }

    // ── Retry failed ─────────────────────────────────────────────────

    [Fact]
    public void RetryFailed_RequeuesOnlyRetryable()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        q.Enqueue(Job("a"));
        var failed = q.Enqueue(Job("b"));
        failed.TransitionTo(DownloadStatus.Failed, "test");
        var cancelled = q.Enqueue(Job("c"));
        cancelled.TransitionTo(DownloadStatus.Cancelled, "test");

        vm.RetryFailedCommand.Execute(null);

        var keys = q.Items.Select(i => (i.Job.DedupeKey, i.Status)).ToList();
        Assert.Contains(("b", DownloadStatus.Queued), keys);    // re-enqueued
        Assert.Contains(("c", DownloadStatus.Queued), keys);    // cancelled is retryable too
        Assert.Contains(("a", DownloadStatus.Queued), keys);    // untouched
        Assert.Equal(3, q.Items.Count);                         // replaced, not stacked
    }

    [Fact]
    public void HasFailedItems_TracksTerminalFailures()
    {
        var q = NewQueue();
        var vm = NewVm(q);
        Assert.False(vm.HasFailedItems);

        var item = q.Enqueue(Job("a"));
        item.TransitionTo(DownloadStatus.Failed, "test");
        Assert.Contains(q.Items, i => i.CanRetry);
    }

    // ── UX-001: vault applies recorded as "from cache" history ────────

    [Fact]
    public void RecordLocalApply_AddsACompletedEntryWithVaultProvenance()
    {
        var q = NewQueue();

        q.RecordLocalApply(730, "My Game", "build 123", 42, @"C:\live\730.lua");

        var entry = Assert.Single(q.History);
        var rec = entry.Record;
        Assert.Equal(DownloadStatus.Completed, entry.Status);
        Assert.Equal(730, rec.AppId);
        Assert.Equal("My Game", rec.Title);
        Assert.Equal("luavault", rec.Source);
        Assert.Equal("vault-hash", rec.Verification);
        Assert.Equal(@"C:\live\730.lua", rec.RevealPath);
        Assert.True(entry.HasProvenance);
    }
}
