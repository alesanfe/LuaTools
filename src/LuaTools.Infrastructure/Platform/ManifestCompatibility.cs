using System.Reflection;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// INT-002: version-compatibility gate between LuaTools and the mode builds it installs.
/// A signed manifest may declare <c>minLuaToolsVersion</c>; when the running app is older,
/// installing or updating would pair two components whose contract neither side verified.
/// The gate fails closed: unparseable versions count as incompatible, and because the field
/// is inside the signed payload it cannot be stripped or forged by a compromised mirror.
/// </summary>
public static class ManifestCompatibility
{
    private static readonly string ThisAppVersionValue = LoadThisAppVersion();

    /// <summary>Running app version ("1.1.3"), build metadata trimmed. Same source the
    /// window title and analytics already use: the entry assembly's informational version.</summary>
    public static string ThisAppVersion => ThisAppVersionValue;

    /// <summary>True when the manifest imposes no floor or the floor is satisfied.</summary>
    public static bool IsCompatibleWithThisApp(LuaTools.Domain.UpdateManifest manifest) =>
        manifest.MinLuaToolsVersion is null
        || VersionCompare.MeetsMinimum(ThisAppVersion, manifest.MinLuaToolsVersion);

    private static string LoadThisAppVersion()
    {
        string? v = (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly())
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (v is null) return "0.0.0";
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }
}
