namespace LuaTools.Application.Abstractions;

/// <summary>
/// Transient user-facing notifications. The WPF implementation (<c>ToastService</c>) renders them
/// as snackbars; infrastructure below the presentation layer depends on this port so it can surface
/// outcomes without referencing WPF. All calls are fire-and-forget and safe from any thread.
/// </summary>
public interface IToastService
{
    /// <summary>Show a transient toast (auto-dismiss).</summary>
    void Show(string title, string message, bool error = false);

    /// <summary>Persistent error toast with a "copy details" affordance for failures worth keeping.</summary>
    void ShowError(string title, string message, string? details = null);

    /// <summary>Persistent toast with a user-invokable action button (e.g. "restart now").</summary>
    void ShowAction(string title, string message, string actionLabel, Action onAction, bool error = false);
}
