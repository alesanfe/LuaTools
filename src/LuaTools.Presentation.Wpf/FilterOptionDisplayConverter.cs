using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LuaTools.Presentation;


/// <summary>Maps a Manage filter/sort option's stored value (an English key like "Recently added" or
/// "Any") to its localized DISPLAY label, leaving the stored value itself unchanged so all the
/// switch/equality logic in ManageViewModel keeps working. Unknown values (Steam genres/types/years)
/// pass through verbatim. They're data, not UI chrome.</summary>
public class FilterOptionDisplayConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s ? s switch
        {
            "Any" => Resources.Strings.Manage_Opt_Any,
            "Free" => Resources.Strings.Manage_Opt_Free,
            "Paid" => Resources.Strings.Manage_Opt_Paid,
            "Hide adult" => Resources.Strings.Manage_Content_HideAdult,
            "Adult only" => Resources.Strings.Manage_Content_AdultOnly,
            "Recently added" => Resources.Strings.Manage_Sort_RecentlyAdded,
            "Name (A–Z)" => Resources.Strings.Manage_Sort_NameAZ,
            "Release date (newest)" => Resources.Strings.Manage_Sort_ReleaseNewest,
            "Metacritic" => Resources.Strings.Manage_Sort_Metacritic,
            "Most reviewed" => Resources.Strings.Manage_Sort_MostReviewed,
            "All" => Resources.Strings.Manage_PageSize_All, // page-size dropdown
            _ => s, // genre/type/year/page-number data. Show as-is
        } : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
