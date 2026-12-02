using System.Windows;
using System.Windows.Controls;

namespace LuaTools.Presentation;

/// <summary>
/// UI-006: <c>TrimmedTooltip.Enabled="True"</c> on a <see cref="TextBlock"/> shows a tooltip with the
/// full text ONLY when the trimming actually kicks in — no tooltip for text that fits.
/// </summary>
public static class TrimmedTooltip
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(TrimmedTooltip),
            new PropertyMetadata(false, OnEnabledChanged));

    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        if ((bool)e.NewValue) tb.SizeChanged += OnSizeChanged;
        else tb.SizeChanged -= OnSizeChanged;
        if (tb.IsLoaded) Refresh(tb);
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Refresh((TextBlock)sender);

    private static void Refresh(TextBlock tb)
    {
        if (tb.TextTrimming == TextTrimming.None || string.IsNullOrEmpty(tb.Text))
        {
            tb.ClearValue(FrameworkElement.ToolTipProperty);
            return;
        }
        bool trimmed;
        if (tb.TextWrapping != TextWrapping.NoWrap)
        {
            // Wrapping + MaxLines/clip: measure at the real width and compare heights.
            tb.Measure(new Size(tb.ActualWidth, double.PositiveInfinity));
            trimmed = tb.DesiredSize.Height > tb.ActualHeight + 0.5;
        }
        else
        {
            // Single-line: measure unbounded — wider than the slot means the text is trimmed.
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            trimmed = tb.DesiredSize.Width > tb.ActualWidth + 0.5;
        }
        if (trimmed)
            tb.ToolTip = tb.Text;
        else
            tb.ClearValue(FrameworkElement.ToolTipProperty);
    }
}
