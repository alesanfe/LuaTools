namespace LuaTools.Infrastructure.GameData;

/// <summary>One plain (non-achievement) stat.</summary>
public sealed record StatInfo(
    int StatId, string ApiName, string Name, bool IsFloat, double Value, bool Protected, bool IncrementOnly);
