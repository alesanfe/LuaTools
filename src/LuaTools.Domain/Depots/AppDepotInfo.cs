using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace LuaTools.Domain.Depots;


/// <summary>
/// Authoritative depot list for an app, from api.steamcmd.net (same data SteamDB shows). Includes
/// shared redistributables (flagged IsShared) so the UI can bucket them separately. DlcIds is the
/// app's full declared DLC list (extended.listofdlc). Many have no depot (store-only entitlements).
/// LaunchExes are the main Windows game executables (relative paths) from config.launch. The exact
/// exe(s) Steam runs, used to target Steamless DRM removal (empty if the manifest has no launch config).
/// PublicBuildId is the build the public branch is on right now, so the Builds page can show how far
/// behind a pinned lua is (null when the app declares no branches).
/// </summary>
public record AppDepotInfo(long AppId, IReadOnlyList<ContentDepot> Depots, IReadOnlyList<long> DlcIds,
    IReadOnlyList<string> LaunchExes, string? PublicBuildId = null);
