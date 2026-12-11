namespace LuaTools.Infrastructure.Platform;

/// <summary>What an install-state repair pass did.</summary>
/// <param name="Repaired">An appmanifest was written; Steam now considers the game installed.</param>
/// <param name="Reason">Why not, when <paramref name="Repaired"/> is false. Logged, not shown.</param>
/// <param name="InstallDir">The folder Steam is now pointed at, when repaired.</param>
public readonly record struct InstallStateRepairResult(bool Repaired, string Reason, string? InstallDir)
{
    public static InstallStateRepairResult Fail(string reason) => new(false, reason, null);
}

