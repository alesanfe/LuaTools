namespace LuaTools.Infrastructure.GameData;

internal sealed record StatsHelperResponse(bool Ok, string? Error = null, int? SteamResult = null);
