namespace LuaTools.Domain.Lua;

/// <summary>LT-UNLOCK-017: typed extraction result of the kernel-applied configuration calls.</summary>
public record LuaAppliableData(
    IReadOnlyDictionary<long, ulong> DepotTokens,
    IReadOnlyDictionary<long, ulong> StatOverrides,
    IReadOnlyList<string> ETicketEndpoints);
