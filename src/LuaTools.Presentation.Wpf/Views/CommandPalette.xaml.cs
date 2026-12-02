using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Command palette overlay. Keyboard contract (UX-KEY-020/DoD): focus lands in the
/// query box on open, Esc closes and restores focus to whatever had it, Enter runs
/// the highlighted command, Up/Down are handled natively by the ListBox.
/// </summary>
public partial class CommandPalette : UserControl
{
    private CommandPaletteViewModel? Vm => DataContext as CommandPaletteViewModel;
    private FrameworkElement? _previousFocus;

    public CommandPalette()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _previousFocus = Keyboard.FocusedElement as FrameworkElement;
            QueryBox.Focus();
            QueryBox.SelectAll();
        }
        else if (_previousFocus is { IsLoaded: true })
        {
            _previousFocus.Focus();
            _previousFocus = null;
        }
    }

    private void QueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        switch (e.Key)
        {
            case Key.Escape:
                vm.Close();
                e.Handled = true;
                break;
            case Key.Enter:
                _ = vm.ExecuteSelectedCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
            case Key.Down:
                vm.MoveSelection(+1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSelection(-1);
                e.Handled = true;
                break;
        }
    }
}
