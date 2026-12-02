using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Domain.Compat;

namespace LuaTools.Presentation.Services;

/// <summary>
/// Localized rendering of <see cref="CompatFinding"/>s (UI + diagnostics). Lives in the
/// presentation layer so <c>CompatibilityService</c> stays presentation-neutral — thin GUI
/// wrapper over <see cref="CompatFindingText"/> bound to the live resource strings.
/// </summary>
public static class CompatFindingLocalizer
{
    /// <summary>Render a finding through the localized Preflight_* resources.</summary>
    public static string Localize(CompatFinding f) =>
        CompatFindingText.Localize(f, Platform.ResourcesAppStrings.Instance);
}
