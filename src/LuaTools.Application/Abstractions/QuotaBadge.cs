using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// Daily-quota badge text ("12/25", "3 / Unlimited") resolved through <see cref="IAppStrings"/> —
/// the core behind the GUI's <c>UsageBadge</c>, usable from Infrastructure services too.
/// </summary>
public static class QuotaBadge
{
    /// <summary>"{used}/{limit}", or "{used} / Unlimited" when <paramref name="unlimited"/>.</summary>
    public static string Format(int used, int limit, bool unlimited, IAppStrings? strings = null) =>
        unlimited
            ? $"{used} / {(strings ?? NullAppStrings.Instance).Get(StringKey.Add_Unlimited)}"
            : $"{used}/{limit}";
}
