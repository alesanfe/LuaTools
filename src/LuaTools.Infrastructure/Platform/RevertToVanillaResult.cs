namespace LuaTools.Infrastructure.Platform;

/// <summary>Structured result of a revert-to-vanilla pass, for the single toast owner (PR48 pattern).</summary>
public sealed record RevertToVanillaResult(
    bool Success,
    IReadOnlyList<string> RestoredFiles,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> FailedFiles,
    IReadOnlyList<string> HashMismatchFiles,
    int CleanedLuas,
    int CleanedManifests,
    bool SteamRestarted)
{
    public static RevertToVanillaResult Fail() =>
        new(false, [], [], [], [], 0, 0, false);
}
