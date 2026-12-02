using LuaTools.Domain;
using LuaTools.Domain.Compat;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// Localized rendering of <see cref="CompatFinding"/>s through <see cref="IAppStrings"/> — the core
/// behind the GUI's <c>CompatFindingLocalizer</c>. Findings carry a code + args; only here do they
/// meet the string table.
/// </summary>
public static class CompatFindingText
{
    /// <summary>Render a finding through the localized Preflight_* resources.</summary>
    public static string Localize(CompatFinding f, IAppStrings? strings = null)
    {
        var s = strings ?? NullAppStrings.Instance;
        return f.Code switch
        {
            "os" => s.Format(StringKey.Preflight_Os, f.Args),
            "arch" => s.Format(StringKey.Preflight_Arch, f.Args),
            "runtime" => s.Format(StringKey.Preflight_Runtime, f.Args),
            "steam" => s.Get(StringKey.Preflight_Steam),
            "disk" => s.Format(StringKey.Preflight_Disk, f.Args),
            "dll" => s.Format(StringKey.Preflight_Dll, f.Args),
            _ => $"{f.Code}: {string.Join(", ", f.Args)}",
        };
    }
}
