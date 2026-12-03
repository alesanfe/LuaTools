namespace LuaTools.Domain;

/// <summary>
/// Linux integration feature flags — same convention as <see cref="UnlockFlags"/>: null means
/// "never set" = OFF, and a flag governs its own surface only. Writing licenses into a third-party
/// loader's config is a system integration the user must opt into explicitly.
/// </summary>
public static class LinuxFlags
{
    /// <summary>Write/remove appids in SLSsteam's AdditionalApps when lua files change.</summary>
    public static bool SlssteamIntegration(AppSettings s) => s.LinuxSlssteamIntegration == true;
}
