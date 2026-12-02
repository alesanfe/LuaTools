using System.Globalization;
using System.Windows.Data;

namespace LuaTools.Presentation;

/// <summary>Converts a parent dimension into a clamped fraction — "0.4,380,560" means
/// 40 % of the bound width, never under 380 or over 560. Used for the detail flyout so it
/// tracks the window instead of a hardcoded pixel width.</summary>
public class FractionSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double parent || parent <= 0) return 380.0;
        double fraction = 0.4, min = 380, max = 560;
        if (parameter is string s)
        {
            var parts = s.Split(',');
            if (parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) fraction = f;
            if (parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)) min = lo;
            if (parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var hi)) max = hi;
        }
        return Math.Clamp(parent * fraction, min, max);
    }

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
