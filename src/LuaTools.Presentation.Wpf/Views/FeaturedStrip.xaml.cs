using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LuaTools.Presentation.Views;

/// <summary>
/// ADD-001: titled strip of horizontally scrolling cards (Add page "Más vendidos" /
/// "Novedades"). Owns the wheel→horizontal translation and the snapped chevron paging
/// so views just provide a title, items and a card template.
/// </summary>
public partial class FeaturedStrip : UserControl
{
    /// <summary>ADD-001: card stride (190 card + 10 margin) — scroll always lands on a
    /// card boundary so a card never sits half-clipped at the edge.</summary>
    private const double CardStride = 200.0;

    public FeaturedStrip() => InitializeComponent();

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(FeaturedStrip));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(FeaturedStrip));

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public static readonly DependencyProperty ItemTemplateProperty =
        DependencyProperty.Register(nameof(ItemTemplate), typeof(DataTemplate), typeof(FeaturedStrip));

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    private void StripPrev_Click(object sender, RoutedEventArgs e) => PageStrip(-1);
    private void StripNext_Click(object sender, RoutedEventArgs e) => PageStrip(+1);

    private void PageStrip(int dir) =>
        SnapScrollTo(Strip, Strip.HorizontalOffset + dir * Math.Max(CardStride, Strip.ViewportWidth * 0.9));

    /// <summary>The strip scrolls horizontally but it may be nested inside a vertical
    /// ScrollViewer, so a normal mouse wheel would bubble up and scroll the page instead.
    /// Translate the vertical wheel delta into horizontal scroll while the pointer is over
    /// the strip, and mark it handled so the outer ScrollViewer doesn't also move. One
    /// notch = one card (ADD-001 per-card snap).</summary>
    private void Strip_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        SnapScrollTo(Strip, Strip.HorizontalOffset + (e.Delta < 0 ? CardStride : -CardStride));
        e.Handled = true;
    }

    private static void SnapScrollTo(ScrollViewer sv, double targetOffset)
    {
        var snapped = Math.Round(targetOffset / CardStride, MidpointRounding.AwayFromZero) * CardStride;
        sv.ScrollToHorizontalOffset(Math.Clamp(snapped, 0, sv.ExtentWidth - sv.ViewportWidth));
    }
}
