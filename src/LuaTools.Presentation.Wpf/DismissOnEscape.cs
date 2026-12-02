using System.Windows;
using System.Windows.Input;

namespace LuaTools.Presentation;

/// <summary>
/// Attached behavior for detail-flyout dismissal: <c>Escape</c> executes the bound
/// <see cref="ICommand"/> — but only while <see cref="IsOpenProperty"/> is true, so the
/// key still reaches the rest of the page when no flyout is open. Hooks
/// <see cref="UIElement.PreviewKeyDown"/> on the element it's attached to, which must be
/// an ancestor of the flyout (the page root works: tunneling reaches it before the
/// focused control).
/// </summary>
public static class DismissOnEscape
{
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached("Command", typeof(ICommand), typeof(DismissOnEscape),
            new PropertyMetadata(null, OnCommandChanged));

    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);
    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.RegisterAttached("IsOpen", typeof(bool), typeof(DismissOnEscape));

    public static void SetIsOpen(DependencyObject d, bool value) => d.SetValue(IsOpenProperty, value);
    public static bool GetIsOpen(DependencyObject d) => (bool)d.GetValue(IsOpenProperty);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        el.PreviewKeyDown -= OnPreviewKeyDown;
        if (e.NewValue is not null) el.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not DependencyObject d || !GetIsOpen(d)) return;
        if (GetCommand(d) is { } cmd && cmd.CanExecute(null))
        {
            cmd.Execute(null);
            e.Handled = true;
        }
    }
}
