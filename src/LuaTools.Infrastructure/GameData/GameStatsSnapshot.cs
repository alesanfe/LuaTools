namespace LuaTools.Infrastructure.GameData;

/// <summary>Everything the page shows for one game.</summary>
/// <param name="CloudRedirectManaged">CloudRedirect keeps its own synced copy for this game, so edits also
/// go into that copy and the <c>pending_edits.json</c> note it reads on startup.</param>
public sealed record GameStatsSnapshot(
    long AppId, uint? AccountId, bool HasSchema, bool CloudRedirectManaged,
    IReadOnlyList<AchievementInfo> Achievements, IReadOnlyList<StatInfo> Stats,
    IReadOnlyList<AchievementGroup> Groups);
