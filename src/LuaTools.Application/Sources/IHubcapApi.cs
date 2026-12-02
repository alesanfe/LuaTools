using LuaTools.Domain;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>Slice of <see cref="HubcapService"/> the selector needs (test seam).</summary>
public interface IHubcapApi
{
    Task<HubcapStats?> GetStatsAsync(string key, CancellationToken ct = default);
    Task<HubcapManifestStatus?> CheckStatusAsync(string key, string appid, CancellationToken ct = default);
}
