using System.Windows.Threading;
using LuaTools.Application.Abstractions;

namespace LuaTools.Presentation.Services.Platform;

/// <summary>Wraps the WPF dispatcher. Safe to construct before <c>Application</c> exists —
/// <see cref="IsAvailable"/> reports false until the app starts.</summary>
public sealed class WpfUiMarshaller : IUiMarshaller
{
    private static Dispatcher? Current => System.Windows.Application.Current?.Dispatcher;

    public bool IsAvailable => Current is not null;
    public bool CheckAccess => Current?.CheckAccess() ?? false;

#pragma warning disable VSTHRD001 // This class IS the dispatcher seam (PORT-001): every marshal in the
    // app flows through here so dispatcher use stays centralized. JTF isn't available in plain WPF.
    public void Post(Action action)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) { action(); return; }
        _ = d.InvokeAsync(action);
    }

    public void Post(Func<Task> action)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) { _ = action(); return; }
        _ = d.InvokeAsync(action).Task.Unwrap();
    }

    public Task PostAsync(Action action)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) { action(); return Task.CompletedTask; }
        return d.InvokeAsync(action).Task;
    }

    public Task PostAsync(Func<Task> action)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) return action();
        return d.InvokeAsync(action).Task.Unwrap();
    }

    public void Invoke(Action action)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) { action(); return; }
        d.Invoke(action);
    }

    public T Invoke<T>(Func<T> func)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) return func();
        return d.Invoke(func);
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        var d = Current;
        if (d is null || d.CheckAccess()) return Task.FromResult(func());
        return d.InvokeAsync(func).Task;
    }
}
#pragma warning restore VSTHRD001

