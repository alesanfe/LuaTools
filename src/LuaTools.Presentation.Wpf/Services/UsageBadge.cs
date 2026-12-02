using LuaTools.Application.Abstractions;

namespace LuaTools.Presentation.Services;

/// <summary>
/// Shared daily-quota badge ("12/25", "3 / Unlimited") used by both the Add page
/// (AddViewModel) and the Steam-plugin add flow. Thin GUI wrapper over
/// <see cref="QuotaBadge"/> bound to the live resource strings.
/// </summary>
public static class UsageBadge
{
    /// <summary>"{used}/{limit}", or "{used} / Unlimited" when <paramref name="unlimited"/>.</summary>
    public static string Format(int used, int limit, bool unlimited = false) =>
        QuotaBadge.Format(used, limit, unlimited, Platform.ResourcesAppStrings.Instance);
}
