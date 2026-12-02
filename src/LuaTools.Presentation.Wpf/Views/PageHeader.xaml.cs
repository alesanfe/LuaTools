using System.Windows;
using System.Windows.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Shared page chrome — title, optional subtitle, optional leading content (e.g. a
/// rail toggle), optional title suffix (e.g. Fixes' filtered count) and a right-aligned
/// actions slot. Replaces the five hand-rolled header grids that had drifted apart
/// (different margins, font literals, column layouts) across the views.
/// </summary>
public partial class PageHeader : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageHeader));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(PageHeader),
        new PropertyMetadata(null, OnSlotChanged));

    public static readonly DependencyProperty LeadingContentProperty = DependencyProperty.Register(
        nameof(LeadingContent), typeof(object), typeof(PageHeader),
        new PropertyMetadata(null, OnSlotChanged));

    public static readonly DependencyProperty TitleSuffixProperty = DependencyProperty.Register(
        nameof(TitleSuffix), typeof(object), typeof(PageHeader),
        new PropertyMetadata(null, OnSlotChanged));

    public static readonly DependencyProperty ActionsContentProperty = DependencyProperty.Register(
        nameof(ActionsContent), typeof(object), typeof(PageHeader));

    public PageHeader()
    {
        InitializeComponent();
        UpdateSlots();
    }

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public object? LeadingContent
    {
        get => GetValue(LeadingContentProperty);
        set => SetValue(LeadingContentProperty, value);
    }

    public object? TitleSuffix
    {
        get => GetValue(TitleSuffixProperty);
        set => SetValue(TitleSuffixProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }

    private static void OnSlotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PageHeader)d).UpdateSlots();

    private void UpdateSlots()
    {
        SubtitleText.Visibility = string.IsNullOrEmpty(Subtitle)
            ? Visibility.Collapsed : Visibility.Visible;
        LeadingHost.Visibility = LeadingContent is null
            ? Visibility.Collapsed : Visibility.Visible;
        SuffixHost.Visibility = TitleSuffix is null
            ? Visibility.Collapsed : Visibility.Visible;
    }
}
