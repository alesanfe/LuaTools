namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: seam over "run this on the UI thread". Services that surface state to the UI
/// depend on this instead of <c>System.Windows.Application.Current</c> or a Dispatcher
/// directly — tests substitute an inline marshaller, a non-Windows port substitutes its own.
/// </summary>
public interface IUiMarshaller
{
    /// <summary>False when no UI thread exists yet (app not fully started). Callers decide
    /// whether that means "not ready" (HttpServerService returns 500) or "run inline".</summary>
    bool IsAvailable { get; }

    /// <summary>True when the caller is already on the UI thread.</summary>
    bool CheckAccess { get; }

    /// <summary>Fire-and-forget post; the action still runs on the UI thread (or inline).</summary>
    void Post(Action action);

    /// <summary>Fire-and-forget post of an async operation. The returned task's exceptions are
    /// unobserved — callers that need them should use <see cref="PostAsync(Func{Task})"/>.</summary>
    void Post(Func<Task> action);

    /// <summary>Awaitable post — completes after the action has run.</summary>
    Task PostAsync(Action action);

    /// <summary>Awaitable post of an async operation — completes when the async action finishes.</summary>
    Task PostAsync(Func<Task> action);

    /// <summary>Run synchronously on the UI thread.</summary>
    void Invoke(Action action);

    /// <summary>Run synchronously on the UI thread and return the result.</summary>
    T Invoke<T>(Func<T> func);

    /// <summary>Run on the UI thread and return the result asynchronously.</summary>
    Task<T> InvokeAsync<T>(Func<T> func);
}
