using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// Presentation-neutral access to the UI string table. Services below the presentation layer take
/// this seam instead of touching <c>Resources.Strings</c> (a WPF-assembly type), so localized text
/// still resolves at the boundary while the service stays infrastructure-pure. Keys are
/// <see cref="StringKey"/> members — same names as the resx entries — so call sites stay compile-checked.
/// </summary>
public interface IAppStrings
{
    /// <summary>The localized template for <paramref name="key"/> in the current UI culture.</summary>
    string Get(StringKey key);

    /// <summary>Resolve the template then format it with the current culture (display text).</summary>
    string Format(StringKey key, params object?[] args);
}
