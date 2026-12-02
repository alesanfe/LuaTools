using System.Windows;
using System.Windows.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// UI-002: reusable busy progress — a ProgressBar whose visibility follows <see cref="Busy"/>
/// and whose value follows <see cref="Progress"/> (0-100). Replaces the per-view
/// ProgressBar+Maximum=100+Visibility recipe. Height is the host's concern: set it on the
/// control itself; the bar stretches to fill it.
/// </summary>
public partial class BusyProgress : UserControl
{
    public BusyProgress() => InitializeComponent();

    public static readonly DependencyProperty BusyProperty = DependencyProperty.Register(
        nameof(Busy), typeof(bool), typeof(BusyProgress),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(BusyProgress),
        new PropertyMetadata(0.0, OnVisualChanged));
    public static readonly DependencyProperty IndeterminateProperty = DependencyProperty.Register(
        nameof(Indeterminate), typeof(bool), typeof(BusyProgress),
        new PropertyMetadata(true, OnVisualChanged));

    public bool Busy { get => (bool)GetValue(BusyProperty); set => SetValue(BusyProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public bool Indeterminate { get => (bool)GetValue(IndeterminateProperty); set => SetValue(IndeterminateProperty, value); }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (BusyProgress)d;
        s.Bar.IsIndeterminate = s.Indeterminate;
        s.Bar.Value = s.Progress;
        s.Visibility = s.Busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
