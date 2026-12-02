using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LuaTools.Presentation;


/// <summary>Multi-binding equality: true when all bound values are equal. Used by the pager to mark the
/// active page button (binds the button's page number + the current page).</summary>
public class EqualityMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2 || values.Any(v => v is null)) return false;
        var first = System.Convert.ToInt64(values[0], CultureInfo.InvariantCulture);
        return values.Skip(1).All(v => System.Convert.ToInt64(v, CultureInfo.InvariantCulture) == first);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
