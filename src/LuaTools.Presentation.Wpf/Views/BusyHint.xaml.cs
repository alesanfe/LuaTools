using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// UI-002: reusable "spinner + operation name" — an indeterminate <see cref="ProgressRing"/>
/// next to a muted hint <see cref="TextBlock"/>, visible only while <see cref="Busy"/>.
/// Replaces the ring+text recipe repeated across Manage/Builds/Fixes/LaunchOptions.
/// </summary>
public partial class BusyHint : UserControl
{
    public BusyHint() => InitializeComponent();

    public static readonly DependencyProperty BusyProperty = DependencyProperty.Register(
        nameof(Busy), typeof(bool), typeof(BusyHint),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(BusyHint),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty RingSizeProperty = DependencyProperty.Register(
        nameof(RingSize), typeof(double), typeof(BusyHint),
        new PropertyMetadata(16.0, OnVisualChanged));
    public static readonly DependencyProperty HintSizeProperty = DependencyProperty.Register(
        nameof(HintSize), typeof(double), typeof(BusyHint),
        new PropertyMetadata(12.0, OnVisualChanged));
    /// <summary>Horizontal = ring left of the hint (default); Vertical = ring above the hint,
    /// both centered — the big-panel loading recipe.</summary>
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(BusyHint),
        new PropertyMetadata(Orientation.Horizontal, OnVisualChanged));

    public bool Busy { get => (bool)GetValue(BusyProperty); set => SetValue(BusyProperty, value); }
    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public double RingSize { get => (double)GetValue(RingSizeProperty); set => SetValue(RingSizeProperty, value); }
    public double HintSize { get => (double)GetValue(HintSizeProperty); set => SetValue(HintSizeProperty, value); }
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (BusyHint)d;
        var vertical = s.Orientation == Orientation.Vertical;
        s.Root.Orientation = s.Orientation;
        s.Ring.Width = s.Ring.Height = s.RingSize;
        s.Ring.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        s.HintElement.Margin = vertical ? new Thickness(0, 10, 0, 0) : new Thickness(8, 0, 0, 0);
        s.HintElement.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        s.HintElement.FontSize = s.HintSize;
        s.HintElement.Text = s.Hint;
        s.Visibility = s.Busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
