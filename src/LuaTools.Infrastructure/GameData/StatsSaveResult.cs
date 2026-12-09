namespace LuaTools.Infrastructure.GameData;

public sealed record StatsSaveResult(StatsSaveOutcome Outcome, string? Error = null);
