using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Abstractions;


/// <summary>
/// Everything runs inline on the calling thread — used by the CLI and by tests that
/// don't spin up a dispatcher. <see cref="IsAvailable"/> is always true.
/// </summary>
public sealed class InlineUiMarshaller : IUiMarshaller
{
    public bool IsAvailable => true;
    public bool CheckAccess => true;

    public void Post(Action action) => action();
    public void Post(Func<Task> action) => _ = action();
    public Task PostAsync(Action action) { action(); return Task.CompletedTask; }
    public Task PostAsync(Func<Task> action) => action();
    public void Invoke(Action action) => action();
    public T Invoke<T>(Func<T> func) => func();
    public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
}
