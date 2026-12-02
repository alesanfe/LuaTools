namespace LuaTools.Domain;

/// <summary>Steam store metadata for one appid: display name and its header image URL.</summary>
public record SteamAppInfo(string Name, string? HeaderImage);
