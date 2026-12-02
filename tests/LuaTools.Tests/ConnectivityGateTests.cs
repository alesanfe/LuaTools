using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Network;
using LuaTools.Presentation.ViewModels;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// RES-004: the shared gate gives one honest answer per host class — the ViewModel wiring
/// is thin (CanExecute + a hint property), so the matrix is tested here rather than by
/// standing up full VMs.
/// </summary>
public class ConnectivityGateTests
{
    private static ConnectivityService With(Func<string, CancellationToken, Task<ProbeResult>> probe)
        => new(probe, noTimer: true);

    private static Task<ProbeResult> P(ProbeResult r) => Task.FromResult(r);

    [Fact]
    public void Null_Service_Does_Not_Gate()
    {
        var gate = new ConnectivityGate(null, new CapturingUi(), () => { });
        Assert.True(gate.NetworkAvailable);
        Assert.True(gate.BackendReachable);
    }

    [Fact]
    public async Task Online_Exposes_Both_Gates()
    {
        var c = With((_, _ct) => P(ProbeResult.Reachable));
        await c.CheckNowAsync();
        var gate = new ConnectivityGate(c, new CapturingUi(), () => { });
        Assert.True(gate.NetworkAvailable);
        Assert.True(gate.BackendReachable);
    }

    /// <summary>Backend down is NOT offline: GitHub/Steam actions must stay enabled
    /// while lua.tools-only actions (game search, fixes listing) are gated.</summary>
    [Fact]
    public async Task BackendUnavailable_Keeps_Network_Gate_Open_But_Closes_Backend()
    {
        var c = With((_, _ct) => P(ProbeResult.ServerFault));
        await c.CheckNowAsync();
        var gate = new ConnectivityGate(c, new CapturingUi(), () => { });
        Assert.True(gate.NetworkAvailable);
        Assert.False(gate.BackendReachable);
    }

    [Fact]
    public async Task Offline_Closes_Both_Gates()
    {
        var c = With((_, _ct) => P(ProbeResult.Unreachable));
        await c.CheckNowAsync();
        var gate = new ConnectivityGate(c, new CapturingUi(), () => { });
        Assert.False(gate.NetworkAvailable);
        Assert.False(gate.BackendReachable);
    }

    /// <summary>The connectivity timer fires off-thread; the gate must marshal the callback
    /// through <see cref="IUiMarshaller.Post"/> — not invoke it on the probe's thread.</summary>
    [Fact]
    public async Task Status_Change_Routes_Callback_Through_The_Ui_Marshaller()
    {
        var c = With((_, _ct) => P(ProbeResult.Unreachable));
        var ui = new CapturingUi();
        int notified = 0;
        _ = new ConnectivityGate(c, ui, () => notified++);
        await c.CheckNowAsync(); // Online → Offline fires StatusChanged once
        Assert.Equal(1, ui.Posted);
        ui.RunPosted();
        Assert.Equal(1, notified);
    }

    private sealed class CapturingUi : IUiMarshaller
    {
        private readonly List<Action> _pending = [];
        public int Posted => _pending.Count;
        public bool IsAvailable => true;
        public bool CheckAccess => true;
        public void Post(Action action) => _pending.Add(action);
        public void Post(Func<Task> action) => _pending.Add(() => action());
        public Task PostAsync(Action action) { _pending.Add(action); return Task.CompletedTask; }
        public Task PostAsync(Func<Task> action) => action();
        public void Invoke(Action action) => action();
        public T Invoke<T>(Func<T> func) => func();
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
        public void RunPosted() { foreach (var a in _pending) a(); _pending.Clear(); }
    }
}
