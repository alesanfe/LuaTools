using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Application.Sources;


/// <summary>The full contract of a keyless lua+key.vdf registry (ManiLuaHub, steamtools.games):
/// availability probe plus quiet fetches that return null instead of throwing, so fallback chains
/// can walk registries until one serves.</summary>
public interface IKeylessRegistryApi : IManiLuaHubApi
{
    /// <summary>The bare <c>{appid}_public.lua</c> — null on any failure or a non-lua payload.</summary>
    Task<DownloadedFile?> FetchLuaQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default);

    /// <summary>The <c>{appid}.zip</c> bundle (lua + key.vdf) — null on any failure.</summary>
    Task<DownloadedFile?> FetchZipQuietAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default);

    /// <summary>The zip bundle for an explicit user pick — throws <see cref="ApiException"/> on
    /// failure so the download flow reports it.</summary>
    Task<DownloadedFile> DownloadManifestAsync(
        string appid, IProgress<DownloadProgress>? progress, CancellationToken ct = default);
}
