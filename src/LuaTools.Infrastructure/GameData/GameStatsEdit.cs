namespace LuaTools.Infrastructure.GameData;

/// <summary>What the user changed. Keyed by <see cref="AchievementInfo.ApiName"/> /
/// <see cref="StatInfo.ApiName"/>, so the same edit drives either the live or the file backend.</summary>
public sealed record GameStatsEdit(
    IReadOnlyDictionary<string, bool> Achievements,
    IReadOnlyDictionary<string, double> Stats);
