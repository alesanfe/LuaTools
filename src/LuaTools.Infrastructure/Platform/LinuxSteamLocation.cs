namespace LuaTools.Infrastructure.Platform;

/// <summary>A located Linux Steam root, or a negative result the UI can act on.</summary>
/// <param name="Found">False when no candidate validated — the caller should prompt for a manual path.</param>
/// <param name="Root">Absolute steam root when found (the dir that contains <c>steamapps</c>/<c>config</c>).</param>
/// <param name="Flavor">Native vs. Flatpak matters downstream: Flatpak config writes target the sandbox tree.</param>
/// <param name="CandidatesTried">Every candidate inspected, in order — surfaced in diagnostics so a
/// "Steam not found" report shows exactly where we looked.</param>
public sealed record LinuxSteamLocation(
    bool Found,
    string? Root,
    LinuxSteamFlavor? Flavor,
    IReadOnlyList<string> CandidatesTried);
