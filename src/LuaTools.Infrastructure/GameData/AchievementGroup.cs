namespace LuaTools.Infrastructure.GameData;

/// <summary>An achievement set from schema <c>groups</c>: a DLC's achievements, shown as their own section.</summary>
/// <param name="Name">Localized set name from the schema (usually the DLC's name); empty if it has none.</param>
public sealed record AchievementGroup(int Id, string Name, long? DlcAppId);
