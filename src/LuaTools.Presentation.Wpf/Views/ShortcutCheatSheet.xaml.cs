using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Shortcut cheat-sheet overlay. Esc or the close button dismisses; focus is
/// restored to the invoker on hide (same contract as <see cref="CommandPalette"/>).
/// </summary>
public partial class ShortcutCheatSheet : UserControl
{
    private ShortcutCheatSheetViewModel? Vm => DataContext as ShortcutCheatSheetViewModel;
    private FrameworkElement? _previousFocus;

    public ShortcutCheatSheet()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _previousFocus = Keyboard.FocusedElement as FrameworkElement;
            Focus();
        }
        else if (_previousFocus is { IsLoaded: true })
        {
            _previousFocus.Focus();
            _previousFocus = null;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && Vm is { IsOpen: true })
        {
            Vm.Close();
            e.Handled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Vm?.Close();
}
