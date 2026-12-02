using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace LuaTools.Presentation;

/// <summary>
/// VM status color → brush for plain <c>Foreground</c> bindings. Semantic tokens resolve to
/// theme brushes (<see cref="SemanticColors"/>), legacy hex strings still parse literally,
/// and anything unrecognized falls back to muted so a bad value can never blank the text.
/// </summary>
public class ThemeColorConverter : IValueConverter
{
    private static readonly BrushConverter Hex = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Brush brush) return brush;
        if (value is string text && text.Length > 0)
        {
            if (SemanticColors.TokenBrush(text) is { } themed) return themed;
            try
            {
                if (Hex.ConvertFromString(text) is Brush literal) return literal;
            }
            catch (FormatException) { /* not a color literal */ }
            catch (NotSupportedException) { /* not a color literal */ }
        }
        return SemanticColors.TokenBrush("muted") ?? new SolidColorBrush(Colors.Gray);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
