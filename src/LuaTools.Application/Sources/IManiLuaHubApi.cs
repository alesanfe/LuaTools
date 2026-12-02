using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>Slice of <c>ManiLuaHubService</c> the selector needs (test seam). Keyless — no
/// per-user credential; status is a plain availability probe.</summary>
public interface IManiLuaHubApi
{
    /// <summary>Whether a VERIFIED manifest exists for the app. Null on network/parse failure.</summary>
    Task<bool?> CheckStatusAsync(string appid, CancellationToken ct = default);
}
