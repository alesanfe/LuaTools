using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Page-level overwrite-confirm overlay (dim scrim + centered diff card). Host it at a page root with
/// DataContext bound to the page's <see cref="ViewModels.DropInstallViewModel"/>; it shows itself via
/// the VM's IsConfirming. An in-window overlay (not a Popup) so it has no system drop-shadow artifact.
/// UX-A11Y: focus moves to the SAFE action (Skip) when the overlay appears and returns to the
/// previously focused element when it closes; Escape resolves to Skip.
/// </summary>
public partial class ConfirmOverlay : UserControl
{
    private FrameworkElement? _previousFocus;

    public ConfirmOverlay()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnIsVisibleChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _previousFocus = Keyboard.FocusedElement as FrameworkElement;
            SkipButton.Focus();
        }
        else if (_previousFocus is { IsLoaded: true })
        {
            _previousFocus.Focus();
            _previousFocus = null;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SkipButton.Command?.CanExecute(null) == true)
        {
            SkipButton.Command.Execute(null);
            e.Handled = true;
        }
    }
}
