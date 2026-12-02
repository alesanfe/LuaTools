using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>The lua.tools standard daily download usage (counted from user_downloads, limit 25/day).</summary>
public record StandardUsage(int Used, int Limit);
