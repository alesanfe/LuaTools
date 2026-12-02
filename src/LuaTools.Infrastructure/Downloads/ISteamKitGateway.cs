using SteamKit2;
using SteamKit2.CDN;

namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// The Steam protocol surface <see cref="SteamKitDepotDownloader"/> needs, behind a seam so the
/// assembly/resume logic is testable without a live CM connection. <see cref="SteamKitSession"/>
/// is the production implementation; tests substitute a fake.
/// </summary>
public interface ISteamKitGateway
{
    /// <summary>Connect to a CM server and complete an anonymous logon. Throws on failure —
    /// the caller treats that as "native engine unavailable" and falls back to the external tool.</summary>
    Task EnsureSessionAsync(CancellationToken ct);

    /// <summary>Content-server directory list (CDN endpoints). Empty = unusable.</summary>
    Task<IReadOnlyList<Server>> GetCdnServersAsync(CancellationToken ct);

    /// <summary>Manifest request code for one depot+manifest+branch (0 = none required/granted).</summary>
    Task<ulong> GetManifestRequestCodeAsync(uint depotId, uint appId, ulong manifestId, CancellationToken ct);

    /// <summary>CDN auth token for one (app, depot, host) triple, or null when the CDN doesn't
    /// require one / the request failed — callers proceed without it either way.</summary>
    Task<string?> GetCdnAuthTokenAsync(uint appId, uint depotId, string host, CancellationToken ct);

    /// <summary>Download and parse a depot manifest from a CDN server.</summary>
    Task<DepotManifest> DownloadManifestAsync(
        uint depotId, ulong manifestId, ulong requestCode, Server server,
        byte[] depotKey, string? authToken, CancellationToken ct);

    /// <summary>Download one chunk, decrypt and decompress it. Returns the uncompressed bytes
    /// (length == chunk.UncompressedLength on success).</summary>
    Task<byte[]> DownloadChunkAsync(
        uint depotId, DepotManifest.ChunkData chunk, Server server,
        byte[] depotKey, string? authToken, CancellationToken ct);

    /// <summary>Depot decryption key from CM (works only for apps the anonymous account owns —
    /// i.e. free titles). Hex string in the same format the lua/config.vdf providers produce,
    /// or null. Used as a fallback when the local key sources have no entry for a depot.</summary>
    Task<string?> TryGetDepotKeyHexAsync(uint appId, uint depotId, CancellationToken ct);

    /// <summary>PICS product info for one app — the appinfo KeyValue tree (common/extended/
    /// config/depots sections) Steam serves to any logged-on client, anonymous included.
    /// Null when the session can't serve it; callers degrade to local-only data.</summary>
    Task<KeyValue?> GetAppInfoAsync(uint appId, CancellationToken ct);
}
