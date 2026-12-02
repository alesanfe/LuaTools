using System.Windows;
using Microsoft.Win32;
using LuaTools.Application.Abstractions;
using LuaTools.Presentation.Views;

namespace LuaTools.Presentation.Services.Platform;

/// <summary>WPF implementation over <see cref="Microsoft.Win32"/> pickers and the in-app
/// Fluent <see cref="AppMessageDialog"/>. Message dialogs are serialized through a semaphore
/// (never two modals at once) and marshalled onto the UI thread via <see cref="IUiMarshaller"/>.</summary>
public sealed class WpfDialogService : IDialogService
{
    private readonly IUiMarshaller _ui;

    /// <summary>Serializes modal dialogs — a second Show waits for the first to close
    /// instead of stacking or appearing behind it.</summary>
    private readonly SemaphoreSlim _modalGate = new(1, 1);

    public WpfDialogService(IUiMarshaller ui) => _ui = ui;

    public string? PickSaveFile(string? title, string? filter, string? defaultFileName, string? initialDirectory = null)
    {
        var dlg = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultFileName,
            InitialDirectory = initialDirectory,
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public string? PickOpenFile(string? title, string? filter, string? initialDirectory = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            InitialDirectory = initialDirectory,
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public IReadOnlyList<string> PickOpenFiles(string? title, string? filter, string? initialDirectory = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            InitialDirectory = initialDirectory,
            Multiselect = true,
        };
        return dlg.ShowDialog() == true ? dlg.FileNames : [];
    }

    public string? PickFolder(string? title, string? initialDirectory = null)
    {
        var dlg = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = initialDirectory,
        };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public Task ShowInformationAsync(string title, string message, CancellationToken cancellationToken = default)
        => ShowModalAsync(title, message, AppMessageDialog.MessageKind.Information,
            Resources.Strings.Dialog_OK, secondaryText: null, cancelText: null, details: null,
            isDestructive: false, cancellationToken);

    public Task ShowWarningAsync(string title, string message, CancellationToken cancellationToken = default)
        => ShowModalAsync(title, message, AppMessageDialog.MessageKind.Warning,
            Resources.Strings.Dialog_OK, secondaryText: null, cancelText: null, details: null,
            isDestructive: false, cancellationToken);

    public Task ShowErrorAsync(string title, string message, string? details = null, CancellationToken cancellationToken = default)
        => ShowModalAsync(title, message, AppMessageDialog.MessageKind.Error,
            Resources.Strings.Dialog_OK, secondaryText: null, cancelText: null, details,
            isDestructive: false, cancellationToken);

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText,
        bool isDestructive = false, CancellationToken cancellationToken = default)
        => await ShowModalAsync(title, message,
                isDestructive ? AppMessageDialog.MessageKind.Warning : AppMessageDialog.MessageKind.Information,
                confirmText, secondaryText: null, cancelText, details: null, isDestructive, cancellationToken)
            .ConfigureAwait(false) == DialogChoice.Primary;

    public async Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText,
        string cancelText, bool isDestructive = false, CancellationToken cancellationToken = default)
        => await ShowModalAsync(title, message,
                isDestructive ? AppMessageDialog.MessageKind.Warning : AppMessageDialog.MessageKind.Information,
                primaryText, secondaryText, cancelText, details: null, isDestructive, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Acquires the modal gate, shows the dialog on the UI thread as a child of the
    /// main window, and releases the gate. Cancellation before the dialog opens aborts the wait;
    /// once shown, the modal runs to a user decision (cancelling mid-modal would strand focus).</summary>
    private async Task<DialogChoice> ShowModalAsync(
        string title, string message, AppMessageDialog.MessageKind kind,
        string? primaryText, string? secondaryText, string? cancelText, string? details,
        bool isDestructive, CancellationToken cancellationToken)
    {
        await _modalGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _ui.InvokeAsync(() =>
            {
                var dlg = new AppMessageDialog(title, message, kind,
                    primaryText, secondaryText, cancelText, details, isDestructive)
                {
                    Owner = System.Windows.Application.Current?.MainWindow,
                };
                dlg.ShowDialog();
                return dlg.Choice;
            }).ConfigureAwait(false);
        }
        finally
        {
            _modalGate.Release();
        }
    }
}
