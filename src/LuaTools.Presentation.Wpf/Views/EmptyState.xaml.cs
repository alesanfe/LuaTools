using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// UI-003: reusable empty-state — icon + title + optional subtitle + optional action button.
/// Views that used to inline the recipe (pick-a-game, no-selection, empty listings) bind this
/// instead; variants are just which properties get set.
/// </summary>
public partial class EmptyState : UserControl
{
    public EmptyState() => InitializeComponent();

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(SymbolRegular), typeof(EmptyState),
        new PropertyMetadata(SymbolRegular.Empty, OnVisualChanged));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyState),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(EmptyState),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(EmptyState),
        new PropertyMetadata(42.0, OnVisualChanged));
    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText), typeof(string), typeof(EmptyState),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(EmptyState),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty ActionIconProperty = DependencyProperty.Register(
        nameof(ActionIcon), typeof(SymbolRegular), typeof(EmptyState),
        new PropertyMetadata(SymbolRegular.Empty, OnVisualChanged));

    public SymbolRegular Icon { get => (SymbolRegular)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
    public string? ActionText { get => (string?)GetValue(ActionTextProperty); set => SetValue(ActionTextProperty, value); }
    public ICommand? ActionCommand { get => (ICommand?)GetValue(ActionCommandProperty); set => SetValue(ActionCommandProperty, value); }
    public SymbolRegular ActionIcon { get => (SymbolRegular)GetValue(ActionIconProperty); set => SetValue(ActionIconProperty, value); }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (EmptyState)d;
        s.IconElement.Symbol = s.Icon;
        s.IconElement.FontSize = s.IconSize;
        s.TitleElement.Text = s.Title;
        s.SubtitleElement.Text = s.Subtitle;
        s.SubtitleElement.Visibility = string.IsNullOrEmpty(s.Subtitle)
            ? Visibility.Collapsed : Visibility.Visible;
        s.ActionElement.Content = s.ActionText;
        s.ActionElement.Command = s.ActionCommand;
        s.ActionElement.Icon = s.ActionIcon == SymbolRegular.Empty
            ? null : new SymbolIcon(s.ActionIcon);
        s.ActionElement.Visibility = !string.IsNullOrEmpty(s.ActionText) && s.ActionCommand is not null
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
