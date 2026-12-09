using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Processes;
using LuaTools.Presentation.Resources;
using LuaTools.Presentation.Services;
using LuaTools.Presentation.ViewModels;
using LuaTools.Presentation.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// J-01: the eight audit candidates, unit tier. E2E tier lives in GuiE2ETests
/// (Plugin card automation names, batch-bar live region, Builds header at 200%).
/// </summary>
public class BacklogCandidateTests
{
    // ── Mode_Unknown_State (G-03) ─────────────────────────────────────

    [Fact]
    public void Mode_Unknown_State_Shows_Unavailable_Not_NotInstalled()
    {
        var card = new ModeCardViewModel(UnlockerMode.Bst, "BST", "desc");
        ModeViewModel.Apply(card, new ModeState(UnlockerMode.Bst, ModeStatus.Unknown,
            IsActive: true, LatestVersion: null));
        Assert.Equal(Strings.Mode_StatusUnavailable, card.StatusText);
        Assert.NotEqual(Strings.Mode_NotInstalled, card.StatusText);
    }

    [Fact]
    public void Mode_Inactive_Card_Shows_NotActive_Not_Misleading_Status()
    {
        var card = new ModeCardViewModel(UnlockerMode.Bst, "BST", "desc");
        ModeViewModel.Apply(card, new ModeState(UnlockerMode.Bst, ModeStatus.UpdateAvailable,
            IsActive: false, LatestVersion: "2.0"));
        Assert.Equal(Strings.Mode_NotActive, card.StatusText);
    }

    // ── Downloads_Loading_Vs_Empty (G-02) ─────────────────────────────

    private static DownloadQueue NewQueue()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lt-cand-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return new DownloadQueue(new CacheService(), NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")));
    }

    [Fact]
    public void Downloads_Empty_Queue_Is_Empty_Not_Loading()
    {
        var q = NewQueue();
        var vm = new DownloadsViewModel(q, jobs: null!, sac: null!, new ToastService());
        // An idle queue IS empty — never a perpetual "loading" placeholder.
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasItems);
    }

    [Fact]
    public void Downloads_Enqueued_Job_Clears_Empty()
    {
        var q = NewQueue();
        var vm = new DownloadsViewModel(q, jobs: null!, sac: null!, new ToastService());
        q.Enqueue(new DownloadJob(DownloadKind.Tool, "k", 1, "t", "", null,
            (_, _, _) => Task.FromResult(new DownloadedFile("x", "k")),
            (_, _, _) => Task.FromResult(new JobResult(true, null))));
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasItems);
    }

    // ── Dialog_MessageBox_Fluent (A-01) ───────────────────────────────

    [Fact]
    public async Task NullDialog_Always_Resolves_To_The_Safe_Outcome()
    {
        var d = NullDialogService.Instance;
        Assert.False(await d.ConfirmAsync("t", "m", "yes", "no"));
        Assert.Equal(DialogChoice.Cancel, await d.ChooseAsync("t", "m", "a", "b", "c"));
        Assert.Null(d.PickOpenFile("t", "*.*"));
        Assert.Null(d.PickSaveFile("t", "*.*", "f"));
        Assert.Null(d.PickFolder("t"));
        await d.ShowErrorAsync("t", "m");  // must not throw
    }

    [Fact]
    public void AppMessageDialog_Exists_And_Implements_The_Service_Contract()
    {
        // The Fluent modal type the WPF service constructs instead of Win32 MessageBox.
        Assert.True(typeof(AppMessageDialog).IsSubclassOf(typeof(System.Windows.Window)));
        var svc = typeof(IDialogService);
        Assert.NotNull(svc.GetMethod("ShowInformationAsync"));
        Assert.NotNull(svc.GetMethod("ShowWarningAsync"));
        Assert.NotNull(svc.GetMethod("ShowErrorAsync"));
        Assert.NotNull(svc.GetMethod("ConfirmAsync"));
        Assert.NotNull(svc.GetMethod("ChooseAsync"));
    }

    // ── DebounceGate (UI-0401: last keystroke wins, superseded runs can't write) ──

    [Fact]
    public void DebounceGate_Reset_Cancels_Previous_And_Owns_Latest()
    {
        var gate = new DebounceGate();
        var first = gate.Reset();
        var second = gate.Reset();

        Assert.True(first.IsCancellationRequested);   // superseded run is cancelled
        Assert.False(second.IsCancellationRequested);
        Assert.True(gate.Owns(second));               // last writer wins
        Assert.False(gate.Owns(first));
        Assert.Same(second, gate.Current);
    }

    [Fact]
    public void DebounceGate_Cancel_Clears_Current_And_Is_Idempotent()
    {
        var gate = new DebounceGate();
        var cts = gate.Reset();
        gate.Cancel();

        Assert.True(cts.IsCancellationRequested);
        Assert.Null(gate.Current);
        gate.Cancel();  // second cancel must not throw
        gate.Dispose();
    }

    // ── Manage contextual loading (UI-0802: phase text + stall notice + retry) ──

    private static ManageViewModel NewManageVm(string tmp, out SettingsService settings)
    {
        // Isolated settings file — the default ctor would persist overrides into
        // the real user profile and contaminate other tests.
        settings = new SettingsService(Path.Combine(tmp, "settings.json"));
        var steam = new SteamService(settings);
        var cache = new CacheService();
        return new ManageViewModel(
            steam,
            new SteamAppListCache(),
            new SteamAppInfoCache(cache, NullLogger<SteamAppInfoCache>.Instance),
            new CoverCache(),
            new ToastService(),
            settings,
            new SteamlessService(new GithubProxy(new NegativeCacheService()),
                new SteamLibraryService(steam), new SteamDepotInfo(), cache),
            NullDialogService.Instance,
            ui: new InlineUiMarshaller());
    }

    [Fact]
    public async Task Manage_Load_NoStplugin_Sets_Empty_Without_Retry()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "lt-man-" + Path.GetRandomFileName());
        Directory.CreateDirectory(tmp);
        var vm = NewManageVm(tmp, out var settings);
        settings.SteamPathOverride = tmp; // real folder, but no config\stplug-in inside

        await vm.LoadAsync();

        Assert.True(vm.IsEmpty);
        Assert.Equal(Strings.Manage_Empty_NoLuas, vm.EmptyMessage);
        Assert.Null(vm.EmptyActionText);  // an empty library is not a failure — no retry button
        Assert.Null(vm.LoadingPhase);     // cleared once the load finished
        Assert.False(vm.LoadingStalled);
    }

    [Fact]
    public async Task Manage_RetryLoad_Reruns_The_Scan()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "lt-man-" + Path.GetRandomFileName());
        var plugDir = Path.Combine(tmp, "config", "stplug-in");
        Directory.CreateDirectory(plugDir);
        File.WriteAllText(Path.Combine(plugDir, "730.lua"), "-- lua\n");
        var vm = NewManageVm(tmp, out var settings);
        settings.SteamPathOverride = tmp;

        await vm.RetryLoadCommand.ExecuteAsync(null);

        Assert.False(vm.IsEmpty);
        Assert.Null(vm.EmptyActionText);
        Assert.Null(vm.LoadingPhase);
        Assert.False(vm.LoadingStalled);
    }
}
