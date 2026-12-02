using LuaTools.Domain;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>Slice of <see cref="LuaToolsApiClient"/> the selector needs (test seam).</summary>
public interface ISourceStatusApi
{
    Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(string appid, CancellationToken ct = default);
}
