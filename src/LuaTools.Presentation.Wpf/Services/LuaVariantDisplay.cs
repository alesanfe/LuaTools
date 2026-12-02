using System.Globalization;
using LuaTools.Domain.Lua;

namespace LuaTools.Presentation.Services;

/// <summary>Presentation text for a variant. Lives in the GUI: it reads localized strings.</summary>
public static class LuaVariantDisplay
{
    /// <summary>
    /// What the UI shows: the user's own name if they renamed it, else a generated one. Renaming only
    /// sets <see cref="LuaVariant.Label"/>, so a renamed build still knows which build it is.
    /// </summary>
    public static string Label(LuaVariant v)
    {
        if (!string.IsNullOrWhiteSpace(v.Label)) return v.Label;
        if (v.BuildId is not null)
            return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Variant_Build, v.BuildId);
        if (string.Equals(v.Kind, LuaVariantKind.Default)) return Resources.Strings.Builds_Variant_Default;
        return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Variant_Preset,
            v.CapturedAt.ToString("MMM d", CultureInfo.CurrentCulture));
    }
}
