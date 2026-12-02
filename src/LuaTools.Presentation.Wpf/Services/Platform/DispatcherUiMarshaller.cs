using System.Windows.Threading;
using LuaTools.Application.Abstractions;

namespace LuaTools.Presentation.Services.Platform;


/// <summary>Wraps a specific dispatcher (tests that run a real STA dispatcher).</summary>
#pragma warning disable VSTHRD001 // This class IS the dispatcher seam (PORT-001): every marshal in the
// app flows through here so dispatcher use stays centralized. JTF isn't available in plain WPF.
public sealed class DispatcherUiMarshaller : IUiMarshaller
{
    private readonly Dispatcher _dispatcher;

    public DispatcherUiMarshaller(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public bool IsAvailable => true;
    public bool CheckAccess => _dispatcher.CheckAccess();

    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess()) { action(); return; }
        _ = _dispatcher.InvokeAsync(action);
    }

    public void Post(Func<Task> action)
    {
        if (_dispatcher.CheckAccess()) { _ = action(); return; }
        _ = _dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    public Task PostAsync(Action action)
    {
        if (_dispatcher.CheckAccess()) { action(); return Task.CompletedTask; }
        return _dispatcher.InvokeAsync(action).Task;
    }

    public Task PostAsync(Func<Task> action) =>
        _dispatcher.CheckAccess() ? action() : _dispatcher.InvokeAsync(action).Task.Unwrap();

    public void Invoke(Action action)
    {
        if (_dispatcher.CheckAccess()) { action(); return; }
        _dispatcher.Invoke(action);
    }

    public T Invoke<T>(Func<T> func) =>
        _dispatcher.CheckAccess() ? func() : _dispatcher.Invoke(func);

    public Task<T> InvokeAsync<T>(Func<T> func) =>
        _dispatcher.CheckAccess() ? Task.FromResult(func()) : _dispatcher.InvokeAsync(func).Task;
}
#pragma warning restore VSTHRD001
