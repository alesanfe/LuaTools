using Microsoft.Win32;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;


/// <summary>Always-cancel picker for headless hosts (tests, CLI): every pick returns "no"
/// and every confirm resolves to the safe outcome (false / Cancel).</summary>
public sealed class NullDialogService : IDialogService
{
    public static readonly NullDialogService Instance = new();
    public string? PickSaveFile(string? title, string? filter, string? defaultFileName, string? initialDirectory = null) => null;
    public string? PickOpenFile(string? title, string? filter, string? initialDirectory = null) => null;
    public IReadOnlyList<string> PickOpenFiles(string? title, string? filter, string? initialDirectory = null) => [];
    public string? PickFolder(string? title, string? initialDirectory = null) => null;

    public Task ShowInformationAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ShowWarningAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ShowErrorAsync(string title, string message, string? details = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText,
        bool isDestructive = false, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText,
        string cancelText, bool isDestructive = false, CancellationToken cancellationToken = default)
        => Task.FromResult(DialogChoice.Cancel);
}
