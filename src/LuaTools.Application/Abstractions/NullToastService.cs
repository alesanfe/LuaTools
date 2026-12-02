namespace LuaTools.Application.Abstractions;

/// <summary>No-op <see cref="IToastService"/> — default for tests, the CLI, and headless runs.</summary>
public sealed class NullToastService : IToastService
{
    public static readonly NullToastService Instance = new();

    private NullToastService() { }

    public void Show(string title, string message, bool error = false) { }

    public void ShowError(string title, string message, string? details = null) { }

    public void ShowAction(string title, string message, string actionLabel, Action onAction, bool error = false) { }
}
