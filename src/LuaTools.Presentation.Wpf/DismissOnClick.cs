using System.Windows;
using System.Windows.Input;

namespace LuaTools.Presentation;

/// <summary>
/// Attached behavior for overlay scrims: a transparent layer that executes a bound
/// <see cref="ICommand"/> on left-click. Replaces per-view Scrim_Click handlers that
/// all did <c>vm.CloseDetailCommand.Execute(null)</c>.
/// </summary>
public static class DismissOnClick
{
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached("Command", typeof(ICommand), typeof(DismissOnClick),
            new PropertyMetadata(null, OnCommandChanged));

    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);
    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        el.MouseLeftButtonUp -= OnMouseUp;
        if (e.NewValue is not null) el.MouseLeftButtonUp += OnMouseUp;
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is DependencyObject d && GetCommand(d) is { } cmd && cmd.CanExecute(null))
            cmd.Execute(null);
    }
}
