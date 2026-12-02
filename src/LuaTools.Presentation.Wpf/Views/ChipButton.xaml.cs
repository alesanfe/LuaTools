using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace LuaTools.Presentation.Views;

/// <summary>
/// Clickable filter chip. <see cref="IsActive"/> drives the look chosen by
/// <see cref="ActiveKind"/>: AccentText = muted→accent text, Filled = tinted
/// outline→solid accent, AccentOrStrike = accent→struck-out muted ("provider hidden").
/// </summary>
public partial class ChipButton
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(ChipButton),
            new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(nameof(Command), typeof(System.Windows.Input.ICommand), typeof(ChipButton));

    public static readonly DependencyProperty CommandParameterProperty =
        DependencyProperty.Register(nameof(CommandParameter), typeof(object), typeof(ChipButton));

    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(ChipButton),
            new PropertyMetadata(false, OnLookChanged));

    public static readonly DependencyProperty ActiveKindProperty =
        DependencyProperty.Register(nameof(ActiveKind), typeof(ChipActiveKind), typeof(ChipButton),
            new PropertyMetadata(ChipActiveKind.AccentText, OnLookChanged));

    /// <summary>Screen-reader name (AutomationProperties.Name on the inner button).</summary>
    public static readonly DependencyProperty AutomationNameProperty =
        DependencyProperty.Register(nameof(AutomationName), typeof(string), typeof(ChipButton),
            new PropertyMetadata(null, OnTextChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public System.Windows.Input.ICommand Command
    {
        get => (System.Windows.Input.ICommand)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public ChipActiveKind ActiveKind
    {
        get => (ChipActiveKind)GetValue(ActiveKindProperty);
        set => SetValue(ActiveKindProperty, value);
    }

    public string AutomationName
    {
        get => (string)GetValue(AutomationNameProperty);
        set => SetValue(AutomationNameProperty, value);
    }

    public ChipButton()
    {
        InitializeComponent();
        Loaded += (_, _) => { ApplyText(); ApplyLook(); };
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ChipButton)d).ApplyText();

    private static void OnLookChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ChipButton)d).ApplyLook();

    private Border? Bd => Btn.Template?.FindName("Bd", Btn) as Border;
    private TextBlock? Tx => Btn.Template?.FindName("Tx", Btn) as TextBlock;

    private void ApplyText()
    {
        if (Tx is { } tx) tx.Text = Text;
        if (AutomationName is { } name)
            AutomationProperties.SetName(Btn, name);
    }

    private void ApplyLook()
    {
        var bd = Bd; var tx = Tx;
        if (bd is null || tx is null) return; // template not expanded yet — Loaded retries
        var (bg, fg) = ActiveKind switch
        {
            ChipActiveKind.Filled => ApplyFilled(bd, tx),
            ChipActiveKind.AccentOrStrike => ApplyStrike(bd, tx),
            _ => ApplyAccentText(bd, tx),
        };
        bd.SetResourceReference(Border.BackgroundProperty, bg);
        tx.SetResourceReference(TextBlock.ForegroundProperty, fg);
    }

    private void Shape(Border bd, TextBlock tx, double padH, double padV, string radiusKey,
        bool semibold, string hoverKey)
    {
        bd.Padding = new Thickness(padH, padV, padH, padV);
        bd.CornerRadius = (CornerRadius)FindResource(radiusKey);
        tx.FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal;
        tx.TextDecorations = null;
        SetResourceReference(TagProperty, hoverKey);
    }

    private (string bg, string fg) ApplyFilled(Border bd, TextBlock tx)
    {
        Shape(bd, tx, 10, 4, "RadiusChip", semibold: true, "AccentTint28Brush");
        bd.BorderThickness = new Thickness(1);
        bd.SetResourceReference(Border.BorderBrushProperty,
            IsActive ? "AccentBrush" : "AccentTint40Brush");
        return IsActive ? ("AccentBrush", "HeadingTextBrush") : ("AccentTint14Brush", "AccentBrush");
    }

    private (string bg, string fg) ApplyStrike(Border bd, TextBlock tx)
    {
        Shape(bd, tx, 8, 3, "RadiusPill", semibold: false, "HoverBgBrush");
        bd.BorderThickness = new Thickness(0);
        if (IsActive) return ("ChipBgBrush", "AccentLightBrush");
        tx.TextDecorations = TextDecorations.Strikethrough;
        return ("WhiteTint0FBrush", "MutedTextBrush");
    }

    private (string bg, string fg) ApplyAccentText(Border bd, TextBlock tx)
    {
        Shape(bd, tx, 8, 3, "RadiusPill", semibold: false, "HoverBgBrush");
        bd.BorderThickness = new Thickness(0);
        return ("ChipBgBrush", IsActive ? "AccentLightBrush" : "MutedTextBrush");
    }
}
