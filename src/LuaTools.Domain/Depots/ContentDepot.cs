using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace LuaTools.Domain.Depots;


/// <summary>
/// One depot of an app. If DlcAppId is set, this depot ships files for that DLC. IsShared marks a
/// redistributable pulled from another app (VC++, DirectX). Os/Language only present when declared.
/// PublicManifestId is the manifest Steam currently ships on the public branch. Compare it against a
/// lua's setManifestid pin to tell "pinned to the latest build" from "pinned to an older one".
/// </summary>
public record ContentDepot(long Id, long Size, long? DlcAppId, bool IsShared, string? Os, string? Language,
    string? PublicManifestId = null)
{
    public bool IsDlc => DlcAppId is not null;

    /// <summary>
    /// The app that actually owns this depot's content (<c>depotfromapp</c>), for shared redistributables
    /// like the VC++/DirectX runtimes under app 228980. Null for a game's own depots.
    /// </summary>
    /// <remarks>
    /// A shared depot appears in the consuming game's app-info as a three-field stub — config,
    /// depotfromapp, sharedinstall — with NO manifests block at all, so it has neither a gid nor a size
    /// here. Both live under the owning app, which is why this id has to be kept rather than collapsed
    /// into the <see cref="IsShared"/> bool: it's the only way to go and look them up.
    /// </remarks>
    public long? FromAppId { get; init; }
}
