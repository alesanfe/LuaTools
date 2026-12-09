namespace LuaTools.Infrastructure.GameData;

/// <summary>Schema <c>progress</c>: the bar runs from <paramref name="Min"/> to <paramref name="Max"/> and
/// reads the stat named <paramref name="StatName"/>. <paramref name="Value"/> is that stat's current value.</summary>
public sealed record AchievementProgress(string StatName, double Min, double Max, double Value);
