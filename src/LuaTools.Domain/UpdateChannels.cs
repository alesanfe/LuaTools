namespace LuaTools.Domain;

/// <summary>
/// LT-UPDATE-001: the two release channels. "stable" is always the default — an unrecognized
/// stored value must never silently opt a user into prereleases, so normalization is total
/// (anything not "beta" maps to "stable").
/// </summary>
public static class UpdateChannels
{
    public const string Stable = "stable";
    public const string Beta = "beta";

    public static string Normalize(string? channel) =>
        string.Equals(channel, Beta, StringComparison.OrdinalIgnoreCase) ? Beta : Stable;

    /// <summary>Prereleases enter the feed only on the beta channel.</summary>
    public static bool IncludesPrerelease(string? channel) =>
        string.Equals(Normalize(channel), Beta, StringComparison.Ordinal);
}
