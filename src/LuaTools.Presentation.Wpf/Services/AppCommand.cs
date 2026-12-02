using System.Windows.Input;

namespace LuaTools.Presentation.Services;

/// <summary>
/// A keyboard-invocable command in the central registry (UX-KEY-002). Page-scoped
/// commands carry a <see cref="Context"/> tag that only matches while that page is
/// active; global commands have <c>Context == null</c> and fire anywhere.
/// </summary>
/// <param name="Id">Stable identifier (never localized — used by tests and telemetry).</param>
/// <param name="NameKey">Strings resource key for the display name.</param>
/// <param name="Gesture">Physical key; <see cref="Modifiers"/> are the required modifiers.</param>
/// <param name="Execute">Async body; invoked fire-and-forget by the dispatcher.</param>
/// <param name="CanExecute">Fresh predicate evaluated at dispatch time (null = always).</param>
public sealed record AppCommand(
    string Id,
    string NameKey,
    Key Gesture,
    ModifierKeys Modifiers = ModifierKeys.None,
    string? Context = null,
    CommandCategory Category = CommandCategory.App,
    CommandRisk Risk = CommandRisk.Safe,
    Func<bool>? CanExecute = null,
    Func<Task>? Execute = null)
{
    /// <summary>Human-readable gesture for UI ("Ctrl+Shift+P"). Keys stay untranslated —
    /// they name physical keys, matching every desktop toolkit's convention.</summary>
    public string GestureText => ShortcutService.FormatGesture(Gesture, Modifiers);

    public bool IsEnabled => CanExecute?.Invoke() != false;

    /// <summary>Whether this command can fire in the given active context.</summary>
    public bool AppliesTo(string? activeContext) =>
        Context is null || string.Equals(Context, activeContext, StringComparison.OrdinalIgnoreCase);
}
