namespace LuaTools.Infrastructure.GameData;

/// <summary>One achievement, joined from the schema (what it is) and the user file (whether it's had).</summary>
/// <param name="ApiName">Steam's internal name. What the live Steam API addresses it by.</param>
/// <param name="StatId">The schema stat whose bitfield holds it. What the file addresses it by.</param>
/// <param name="Bit">Its bit (0-31) within that stat.</param>
/// <param name="Protected">Schema <c>permission &amp; 3</c>: Steam rejects client writes to it.</param>
/// <param name="GroupId">The DLC set it belongs to (<see cref="AchievementGroup.Id"/>); null = base game.</param>
/// <param name="Progress">Steam's progress bar for it, if the schema defines one.</param>
public sealed record AchievementInfo(
    string ApiName, int StatId, int Bit,
    string Name, string Description, bool Hidden, bool Protected,
    string? IconUrl, string? IconGrayUrl,
    bool Unlocked, DateTimeOffset? UnlockedAt,
    int? GroupId = null, AchievementProgress? Progress = null);
