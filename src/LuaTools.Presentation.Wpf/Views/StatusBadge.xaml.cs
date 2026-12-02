using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// UI-001/UI-0203: the ONE status chip — a small pill of colored text (+ optional glyph) so
/// status chips stop being ad-hoc Border+TextBlock recipes. <see cref="Tone"/> applies the
/// semantic brush triple; <see cref="Color"/>/<see cref="Fill"/>/<see cref="BorderBrush"/>
/// accept a <see cref="Brush"/> or hex string (what the VMs already expose) and override it.
/// Anything unparseable falls back to the muted default so a bad VM color can never blank
/// the badge.
/// </summary>
public partial class StatusBadge : UserControl
{
    public StatusBadge() => InitializeComponent();

    private static readonly BrushConverter BrushConv = new();

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusBadge),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(object), typeof(StatusBadge),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(SymbolRegular), typeof(StatusBadge),
        new PropertyMetadata(SymbolRegular.Empty, OnVisualChanged));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(object), typeof(StatusBadge),
        new PropertyMetadata(null, OnVisualChanged));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(BadgeTone), typeof(StatusBadge),
        new PropertyMetadata(BadgeTone.None, OnVisualChanged));
    static StatusBadge() =>
        // The pill border reuses the inherited Control.BorderBrush DP (a Brush). The
        // UserControl's own template has no Border, so setting it is only read back
        // by OnVisualChanged — it just needs to trigger a re-render.
        BorderBrushProperty.OverrideMetadata(typeof(StatusBadge),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
                (d, _) => OnVisualChanged(d, default)));
    /// <summary>Border padding — chip recipes vary (5,1 / 6,1 / 6,2 / 7,2 / 8,3).</summary>
    public static readonly DependencyProperty InnerPaddingProperty = DependencyProperty.Register(
        nameof(InnerPadding), typeof(Thickness?), typeof(StatusBadge),
        new PropertyMetadata(null, OnVisualChanged));
    /// <summary>Caption (11) by default; true for the larger small (12) text.</summary>
    public static readonly DependencyProperty LargeProperty = DependencyProperty.Register(
        nameof(Large), typeof(bool), typeof(StatusBadge),
        new PropertyMetadata(false, OnVisualChanged));
    /// <summary>Monospace text (failure codes).</summary>
    public static readonly DependencyProperty MonoProperty = DependencyProperty.Register(
        nameof(Mono), typeof(bool), typeof(StatusBadge),
        new PropertyMetadata(false, OnVisualChanged));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Foreground of text and glyph — a <see cref="Brush"/> (e.g. a semantic
    /// StaticResource) or a hex string like "#4ade80" (what the VMs expose).</summary>
    public object? Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public SymbolRegular Glyph { get => (SymbolRegular)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    /// <summary>Optional pill background override — Brush or hex; defaults to translucent white
    /// (<see cref="BadgeTone.None"/>) or the tone's tint.</summary>
    public object? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public BadgeTone Tone { get => (BadgeTone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    /// <summary>Pill border — a <see cref="Brush"/>; pairs with the tone when unset.</summary>
    public new Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public Thickness? InnerPadding { get => (Thickness?)GetValue(InnerPaddingProperty); set => SetValue(InnerPaddingProperty, value); }
    public bool Large { get => (bool)GetValue(LargeProperty); set => SetValue(LargeProperty, value); }
    public bool Mono { get => (bool)GetValue(MonoProperty); set => SetValue(MonoProperty, value); }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var s = (StatusBadge)d;
        if (s.TextElement is null || s.Root is null) return;
        s.TextElement.Text = s.Text;
        s.Root.Padding = s.InnerPadding ?? new Thickness(6, 1, 6, 1);
        s.TextElement.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty,
            s.Large ? "FontSmall" : "FontCaption");
        if (s.Mono)
            s.TextElement.FontFamily = new FontFamily("Consolas");
        else
            s.TextElement.ClearValue(System.Windows.Controls.TextBlock.FontFamilyProperty);

        var (bgKey, borderKey, fgKey) = ToneKeys(s.Tone);
        var fg = Parse(s.Color) ?? (fgKey is null ? null : s.TryFindResource(fgKey) as Brush)
                 ?? (Brush)s.FindResource("MutedTextBrush");
        s.TextElement.Foreground = fg;
        s.GlyphElement.Foreground = fg;
        s.GlyphElement.Symbol = s.Glyph;
        s.GlyphElement.Visibility = s.Glyph == SymbolRegular.Empty
            ? Visibility.Collapsed : Visibility.Visible;

        var fill = Parse(s.Fill);
        if (fill is not null)
            s.Root.Background = fill;
        else if (bgKey is not null)
            s.Root.SetResourceReference(Border.BackgroundProperty, bgKey);

        var border = s.BorderBrush;
        if (border is not null)
        {
            s.Root.BorderBrush = border;
            s.Root.BorderThickness = new Thickness(1);
        }
        else if (borderKey is not null)
        {
            s.Root.SetResourceReference(Border.BorderBrushProperty, borderKey);
            s.Root.BorderThickness = new Thickness(1);
        }
    }

    private static (string? bg, string? border, string? fg) ToneKeys(BadgeTone tone) => tone switch
    {
        BadgeTone.Accent => ("AccentTint14Brush", "AccentTint40Brush", "AccentBrush"),
        BadgeTone.Success => ("SuccessTint14Brush", "SuccessTint30Brush", "SuccessBrush"),
        BadgeTone.Warning => ("WarningCardBgBrush", null, "GoldTextBrush"),
        BadgeTone.Amber => ("AmberTint20Brush", null, "WarningBrush"),
        BadgeTone.Caution => ("SystemFillColorCautionBackgroundBrush", null, "SystemFillColorCautionBrush"),
        BadgeTone.Secondary => ("ControlFillColorSecondaryBrush", null, "MutedTextBrush"),
        BadgeTone.Neutral => ("ChipBgBrush", null, "AccentLightBrush"),
        _ => (null, null, null),
    };

    private static Brush? Parse(object? value)
    {
        if (value is Brush b) return b;
        if (value is not string text || string.IsNullOrWhiteSpace(text)) return null;
        // Semantic token first ("muted", "warning", …) → live theme brush; hex still parses.
        if (SemanticColors.TokenBrush(text) is { } themed) return themed;
        try { return (Brush?)BrushConv.ConvertFromString(text); }
        catch (System.FormatException) { return null; }
        catch (System.NotSupportedException) { return null; }
    }
}
