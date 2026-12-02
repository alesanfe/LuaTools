using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Fluent-styled modal message dialog — the runtime half of
/// <see cref="Services.Platform.WpfDialogService"/>'s message API. Replaces the native
/// MessageBox so dialogs theme with the app, carry AutomationIds, and keep
/// destructive defaults on the safe button. Result is exposed through
/// <see cref="Choice"/> after ShowDialog returns.
/// </summary>
public partial class AppMessageDialog : FluentWindow
{
    public enum MessageKind { Information, Warning, Error }

    /// <summary>Which button closed the dialog (Cancel covers Escape and the X button).</summary>
    public Application.Abstractions.DialogChoice Choice { get; private set; } =
        Application.Abstractions.DialogChoice.Cancel;

    public AppMessageDialog(
        string title, string message, MessageKind kind,
        string? primaryText, string? secondaryText, string? cancelText,
        string? details, bool isDestructive)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        KindIcon.Symbol = kind switch
        {
            MessageKind.Warning => SymbolRegular.Warning24,
            MessageKind.Error => SymbolRegular.ErrorCircle24,
            _ => SymbolRegular.Info24,
        };
        KindIcon.Foreground = kind switch
        {
            MessageKind.Warning => (Brush)FindResource("WarningBrush"),
            MessageKind.Error => (Brush)FindResource("DangerBrush"),
            _ => (Brush)FindResource("InfoBrush"),
        };

        if (!string.IsNullOrEmpty(details))
        {
            DetailsExpander.Visibility = Visibility.Visible;
            DetailsText.Text = details;
        }

        PrimaryButton.Content = primaryText;
        PrimaryButton.Visibility = primaryText is null ? Visibility.Collapsed : Visibility.Visible;
        SecondaryButton.Content = secondaryText;
        SecondaryButton.Visibility = secondaryText is null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Content = cancelText;
        CancelButton.Visibility = cancelText is null ? Visibility.Collapsed : Visibility.Visible;

        // Safe default: on a destructive confirm the focused/default button is cancel so that
        // a reflex Enter can't commit the action. Escape/X always resolve to Cancel.
        var focusTarget = isDestructive ? CancelButton : PrimaryButton;
        if (focusTarget.Visibility == Visibility.Visible)
        {
            focusTarget.IsDefault = true;
            Loaded += (_, _) => focusTarget.Focus();
        }
        CancelButton.IsCancel = true;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        Choice = Application.Abstractions.DialogChoice.Primary;
        DialogResult = true;
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Choice = Application.Abstractions.DialogChoice.Secondary;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = Application.Abstractions.DialogChoice.Cancel;
        DialogResult = false;
    }

    private void CopyDetails_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(DetailsText.Text); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            System.Diagnostics.Debug.WriteLine($"clipboard copy failed: {ex.Message}"); // busy — non-fatal
        }
    }
}
