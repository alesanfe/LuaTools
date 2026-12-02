using System;
using System.Threading;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// UI-0401: one owner for the "cancel previous + fresh CTS" idiom that was copy-pasted
/// across six ViewModel fields. <see cref="Reset"/> returns the token source for the new
/// run; a superseded run must check <see cref="Owns"/> before writing view state — that's
/// what makes the last keystroke win.
/// </summary>
internal sealed class DebounceGate : IDisposable
{
    private CancellationTokenSource? _cts;

    /// <summary>Cancels any in-flight run and returns the fresh token source for the new one.</summary>
    public CancellationTokenSource Reset()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        return _cts = new CancellationTokenSource();
    }

    /// <summary>The live token source of the current run — lets a follow-up call (e.g.
    /// "load next page") share the browse session instead of resetting it.</summary>
    public CancellationTokenSource? Current => _cts;

    /// <summary>True while <paramref name="cts"/> is still the latest run — the stale-run
    /// guard that prevents a late response from overwriting newer state.</summary>
    public bool Owns(CancellationTokenSource cts) => ReferenceEquals(_cts, cts);

    /// <summary>Cancel without starting a new run (view teardown, filter change).</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Cancel();
}
