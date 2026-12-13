using System.Windows.Input;

namespace LuaTools.Presentation.Services;

/// <summary>
/// Central keyboard-command registry (UX-KEY-001/002): one place owns every shortcut,
/// detects gesture conflicts at registration time, dispatches key events to the
/// enabled command whose context is active, and exposes the catalog for the command
/// palette and the shortcut cheat-sheet. Pure logic — no WPF types beyond
/// <see cref="Key"/>/<see cref="ModifierKeys"/> — so the whole registry is unit-testable.
/// </summary>
public sealed class ShortcutService
{
    private readonly List<AppCommand> _commands = [];
    private readonly object _gate = new();
    private string? _activeContext;

    /// <summary>Raised after the active page context changes (palette refreshes its list).</summary>
    public event EventHandler? ContextChanged;

    /// <summary>All registered commands, registration order.</summary>
    public IReadOnlyList<AppCommand> Commands => _commands;

    /// <summary>The page context currently receiving scoped commands (null = none).</summary>
    public string? ActiveContext => _activeContext;

    public void SetActiveContext(string? context)
    {
        if (string.Equals(_activeContext, context, StringComparison.OrdinalIgnoreCase)) return;
        _activeContext = context;
        ContextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Register a command. Re-registering the same <see cref="AppCommand.Id"/> replaces
    /// the previous entry (pages re-created by the navigator stay idempotent). Throws
    /// <see cref="InvalidOperationException"/> when another command in an overlapping
    /// scope already owns the same gesture — a duplicate shortcut is a bug, not a
    /// runtime condition (UX-KEY-004 detection).
    /// </summary>
    public void Register(AppCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            _commands.RemoveAll(c => string.Equals(c.Id, command.Id, StringComparison.Ordinal));
            var conflict = _commands.FirstOrDefault(c =>
                c.Gesture == command.Gesture && c.Modifiers == command.Modifiers &&
                ScopesOverlap(c.Context, command.Context));
            if (conflict is not null)
                throw new InvalidOperationException(
                    $"Shortcut conflict: '{command.Id}' ({FormatGesture(command.Gesture, command.Modifiers)}) " +
                    $"overlaps '{conflict.Id}' in scope '{conflict.Context ?? "global"}'.");
            _commands.Add(command);
        }
    }

    /// <summary>Remove a command by id (page unload cleanup). No-op when absent.</summary>
    public void Unregister(string id)
    {
        lock (_gate) _commands.RemoveAll(c => string.Equals(c.Id, id, StringComparison.Ordinal));
    }

    /// <summary>Two contexts overlap when equal, or either is global (null).</summary>
    private static bool ScopesOverlap(string? a, string? b) =>
        a is null || b is null || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Dispatch a key event: page-scoped commands win over global ones on the same
    /// gesture only when scopes don't overlap (registration forbids that anyway), so
    /// matching is simply "context applies + enabled + gesture equal". Returns true
    /// when a command consumed the key.
    /// </summary>
    public bool TryHandle(Key key, ModifierKeys modifiers)
    {
        AppCommand? match;
        lock (_gate)
            match = _commands.LastOrDefault(c =>
                c.Gesture == key && c.Modifiers == modifiers &&
                c.AppliesTo(_activeContext) && c.IsEnabled);
        if (match?.Execute is null) return false;

        _ = RunSafelyAsync(match);
        return true;
    }

    private static async Task RunSafelyAsync(AppCommand command)
    {
        try { if (command.Execute is not null) await command.Execute(); }
        catch
        { /* command bodies own their error surfacing (toast/dialog); the
                    dispatcher must never take the window down for a shortcut. */
        }
    }

    /// <summary>Commands visible to the palette/cheat-sheet: enabled-or-not, in the
    /// active context plus all globals. Disabled entries stay listed so the UI can
    /// explain why (UX-KEY-005 groundwork).</summary>
    public IReadOnlyList<AppCommand> PaletteCommands(string? context) =>
        _commands.Where(c => c.AppliesTo(context)).ToList();

    public static string FormatGesture(Key key, ModifierKeys modifiers)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join('+', parts);
    }
}
