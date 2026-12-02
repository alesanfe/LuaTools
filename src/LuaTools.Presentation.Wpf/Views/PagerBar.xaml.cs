using System.Windows;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Shared pager for every <see cref="ViewModels.PagedListViewModel{T}"/> consumer.
/// Compact by default (‹ "Página x de y" › + per-page below); set
/// <see cref="Numbered"/> for the numbered variant (‹ 1 2 … 28 › + per-page right).
/// </summary>
public partial class PagerBar
{
    public static readonly DependencyProperty NumberedProperty =
        DependencyProperty.Register(nameof(Numbered), typeof(bool), typeof(PagerBar),
            new PropertyMetadata(false, OnNumberedChanged));

    /// <summary>Shows only the nav (‹ numbers › / ‹ label ›); per-page stays visible.</summary>
    public static readonly DependencyProperty ShowNavProperty =
        DependencyProperty.Register(nameof(ShowNav), typeof(bool), typeof(PagerBar),
            new PropertyMetadata(true, OnShowNavChanged));

    public bool Numbered
    {
        get => (bool)GetValue(NumberedProperty);
        set => SetValue(NumberedProperty, value);
    }

    public bool ShowNav
    {
        get => (bool)GetValue(ShowNavProperty);
        set => SetValue(ShowNavProperty, value);
    }

    public PagerBar()
    {
        InitializeComponent();
        ApplyMode();
    }

    private static void OnNumberedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PagerBar)d).ApplyMode();

    private static void OnShowNavChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PagerBar)d).ApplyMode();

    private void ApplyMode()
    {
        if (NumberedLayout is null || CompactLayout is null) return;
        NumberedLayout.Visibility = Numbered ? Visibility.Visible : Visibility.Collapsed;
        CompactLayout.Visibility = Numbered ? Visibility.Collapsed : Visibility.Visible;
        var nav = ShowNav ? Visibility.Visible : Visibility.Collapsed;
        NumberedNav.Visibility = nav;
        CompactNav.Visibility = nav;
    }
}
