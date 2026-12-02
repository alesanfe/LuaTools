namespace LuaTools.Domain;


public sealed record CacheStats(long Entries, long Bytes, DateTimeOffset? LastCleanedUtc);
