using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>Slice of <c>RyuuService</c> the selector needs (test seam). Keyed — the probe carries
/// the user's own <c>X-Auth-Key</c>, so it reflects THEIR access, not the guest-level verdict
/// <c>check_apis</c> reports for the lua.tools proxy credential.</summary>
public interface IRyuuStatusApi
{
    /// <summary>Whether a manifest exists for the app under the caller's key. HEAD only — the
    /// download endpoint serves the full zip on GET, which would burn a real download from the
    /// user's daily quota; headers alone answer the question. Null on network/ambiguous failure.</summary>
    Task<bool?> CheckStatusAsync(string apiKey, string appid, CancellationToken ct = default);
}
