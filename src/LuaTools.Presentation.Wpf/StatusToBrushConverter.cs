using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LuaTools.Presentation;


/// <summary>Source status → badge color (mirrors the website's StatusBadge).</summary>
public class StatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Available = new((Color)ColorConverter.ConvertFromString("#22c55e"));
    private static readonly SolidColorBrush Unavailable = new((Color)ColorConverter.ConvertFromString("#9ca3af"));
    private static readonly SolidColorBrush Other = new((Color)ColorConverter.ConvertFromString("#f97316"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        // Semantic tokens resolve to theme brushes when the app resources are up; the
        // literal fallbacks keep headless/unit-test conversions working.
        "available" => SemanticColors.TokenBrush("success") ?? Available,
        "unavailable" => SemanticColors.TokenBrush("muted") ?? Unavailable,
        _ => SemanticColors.TokenBrush("warning") ?? Other,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
