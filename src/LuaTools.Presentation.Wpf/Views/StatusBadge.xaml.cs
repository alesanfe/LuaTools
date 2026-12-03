using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// UI-001/UI-0203: the ONE status chip — a small pill of colored text (+ optional glyph) so
/// status chips stop being ad-hoc Border+TextBlock recipes. <see cref="Tone"/> applies the
/// semantic brush triple; <see cref="Color"/>/<see cref="Fill"/> accept a <see cref="Brush"/>,
/// a hex string, a semantic token ("muted", "success", …) or a brush RESOURCE KEY — keys bind
/// live via SetResourceReference (the only safe way to consume the shared theme brushes).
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
    /// <summary>Foreground of text and glyph — a <see cref="Brush"/> for a concrete color, or a
    /// string: hex like "#4ade80", a semantic token ("muted"), or a brush resource key like
    /// "MutedTextBrush" (prefer this over {StaticResource …Brush} — theme brushes must bind
    /// by key, not be passed as objects).</summary>
    public object? Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    public SymbolRegular Glyph { get => (SymbolRegular)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    /// <summary>Optional pill background override — Brush, hex, token or brush key like
    /// <see cref="Color"/>; defaults to translucent white (<see cref="BadgeTone.None"/>) or
    /// the tone's tint.</summary>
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
        // Keys bind via SetResourceReference — an element-anchored live expression. NEVER hand the
        // shared theme-brush OBJECT to another element in code: its inner DynamicResource is anchored
        // to whichever context first claimed it (a sealed Setter or a detached element → Transparent
        // forever — that's what rendered the Mode chips as empty purple pills).
        ApplyBrushOrKey(s.TextElement, System.Windows.Controls.TextBlock.ForegroundProperty,
            s.Color, fgKey ?? "MutedTextBrush");
        ApplyBrushOrKey(s.GlyphElement, Control.ForegroundProperty, s.Color, fgKey ?? "MutedTextBrush");
        s.GlyphElement.Symbol = s.Glyph;
        s.GlyphElement.Visibility = s.Glyph == SymbolRegular.Empty
            ? Visibility.Collapsed : Visibility.Visible;

        var (fillBrush, fillKey) = Resolve(s.Fill);
        if (fillKey is not null)
            s.Root.SetResourceReference(Border.BackgroundProperty, fillKey);
        else if (fillBrush is not null)
            s.Root.Background = fillBrush;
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

    /// <summary>Applies an explicit Color/Fill to <paramref name="property"/> — a concrete
    /// <see cref="Brush"/> assigns directly; a key (token, hex, or resource name) binds live via
    /// <see cref="FrameworkElement.SetResourceReference"/> — or the tone/fallback key when unset.</summary>
    private static void ApplyBrushOrKey(FrameworkElement target, DependencyProperty property,
        object? explicitValue, string fallbackKey)
    {
        var (brush, key) = Resolve(explicitValue);
        if (brush is not null)
        {
            target.SetValue(property, brush);
            return;
        }
        // Validation must reach app resources even when the badge isn't parented yet —
        // OnVisualChanged can run during template inflation, before the element joins the
        // tree, so an element-scoped TryFindResource would reject a valid app-level key and
        // silently substitute the tone fallback (the Mode chips rendered accent-violet
        // instead of the muted gray they asked for).
        if (key is null || !KeyIsBrush(key, target))
            key = fallbackKey;
        target.SetResourceReference(property, key);
    }

    private static bool KeyIsBrush(string key, FrameworkElement target) =>
        target.TryFindResource(key) is Brush ||
        System.Windows.Application.Current?.TryFindResource(key) is Brush;

    /// <summary>Splits a Color/Fill value into a concrete <see cref="Brush"/> (assignable) or a
    /// resource KEY (bindable): semantic token ("muted") → token key; hex → concrete brush;
    /// anything else → treated as a resource key.</summary>
    private static (Brush? Brush, string? Key) Resolve(object? value)
    {
        if (value is Brush b) return (b, null);
        if (value is not string text || string.IsNullOrWhiteSpace(text)) return (null, null);
        if (SemanticColors.TokenKey(text) is { } tokenKey) return (null, tokenKey);
        try { return ((Brush?)BrushConv.ConvertFromString(text), null); }
        catch (System.Exception ex) when (ex is System.FormatException or System.NotSupportedException)
        {
            return (null, text);   // not a brush literal — treat the string as a resource key
        }
    }
}
