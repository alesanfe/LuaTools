namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: the OS file/folder pickers behind a seam. ViewModels keep the decision (which dialog,
/// what to do with the path) but never construct OS dialog types — tests substitute scripted
/// answers, a non-Windows port substitutes the whole picker layer.
/// </summary>
/// <remarks>
/// <paramref name="filter"/> parameters keep the Win32 shape
/// (<c>"Lua (*.lua)|*.lua|All (*.*)|*.*"</c>): it is a UI-level contract shared by every picker on
/// every platform worth porting to, not a WPF implementation detail leaking outward.
/// </remarks>
public interface IDialogService
{
    /// <summary>Save-file picker. The chosen absolute path, or null when cancelled.</summary>
    string? PickSaveFile(string? title, string? filter, string? defaultFileName, string? initialDirectory = null);

    /// <summary>Open-file picker, single selection. The chosen absolute path, or null when cancelled.</summary>
    string? PickOpenFile(string? title, string? filter, string? initialDirectory = null);

    /// <summary>Open-file picker, multi selection. The chosen paths (empty when cancelled).</summary>
    IReadOnlyList<string> PickOpenFiles(string? title, string? filter, string? initialDirectory = null);

    /// <summary>Folder picker. The chosen absolute path, or null when cancelled.</summary>
    string? PickFolder(string? title, string? initialDirectory = null);

    /// <summary>Informational modal — user acknowledges and continues.</summary>
    Task ShowInformationAsync(string title, string message, CancellationToken cancellationToken = default);

    /// <summary>Warning modal — non-blocking notice the user must acknowledge.</summary>
    Task ShowWarningAsync(string title, string message, CancellationToken cancellationToken = default);

    /// <summary>Error modal. <paramref name="details"/> holds technical diagnostics shown behind
    /// an expander + copy button — never in the main message.</summary>
    Task ShowErrorAsync(string title, string message, string? details = null, CancellationToken cancellationToken = default);

    /// <summary>Two-choice confirm. Returns true only for <paramref name="confirmText"/>;
    /// Escape, the close button and <paramref name="cancelText"/> all return false.
    /// <paramref name="isDestructive"/> marks the confirm button as dangerous and moves the
    /// default/focused button to cancel.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText,
        bool isDestructive = false, CancellationToken cancellationToken = default);

    /// <summary>Three-choice confirm (e.g. "delete / keep / cancel"). The cancel slot is the
    /// Escape/close result — callers must map it to the harmless branch.</summary>
    Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText,
        string cancelText, bool isDestructive = false, CancellationToken cancellationToken = default);
}

/// <summary>Result of <see cref="IDialogService.ChooseAsync"/>: which button the user pressed.</summary>
public enum DialogChoice
{
    /// <summary>First action (the "Yes" slot).</summary>
    Primary,
    /// <summary>Second action (the "No" slot).</summary>
    Secondary,
    /// <summary>Escape / close / explicit cancel — the harmless outcome.</summary>
    Cancel,
}
