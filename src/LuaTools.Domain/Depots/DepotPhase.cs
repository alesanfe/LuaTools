using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Depots;


/// <summary>
/// Runs DepotDownloaderMod to pull raw depot content from Steam's CDN. The tool is downloaded once
/// (via <see cref="GithubProxy"/>, so blocked regions work) and cached under
/// %AppData%\LuaToolsGui\depotdownloader, mirroring <see cref="SteamlessService"/>.
/// </summary>
/// <remarks>
/// <para><b>No account is ever used.</b> We never pass <c>-username</c> or <c>-qr</c>, so the tool takes
/// its anonymous branch (<c>steamUser.LogOnAnonymous()</c>). Those flags are the only paths that reach a
/// <c>Console.ReadLine()</c>, and with stdout redirected a prompt would block forever — hence the silence
/// watchdog below. An anonymous account owns nothing, which is exactly why both inputs must be supplied:
/// the depot key (<c>-depotkeys</c>) and the manifest (<c>-manifestfile</c>).</para>
///
/// <para><b>One process per depot.</b> The tool accepts multiple <c>-depot</c>/<c>-manifest</c> pairs, but
/// <c>-manifestfile</c> is a single value applied to every depot in its loop, so batching would feed them
/// all the same manifest.</para>
///
/// <para><b>Resume needs <c>-validate</c>.</b> Files are pre-allocated at full size, and because
/// <c>-manifestfile</c> makes the tool's "previous" and "new" manifests identical, its hash check always
/// matches — so a re-run WITHOUT <c>-validate</c> downloads nothing and reports success over a
/// half-written file. Always pass validate when resuming a partial depot.</para>
///
/// <para><b>Serialized app-wide</b> behind <c>_runGate</c>. Concurrent anonymous sessions share a
/// SteamKit-derived LoginID and disconnect each other (<c>-loginid</c> is ignored on the anonymous path),
/// and parallel multi-GB transfers only split the same bandwidth.</para>
/// </remarks>
/// <summary>
/// What the downloader is doing right now, parsed from its stdout.
/// </summary>
/// <remarks>
/// A big depot spends a long stretch before a single byte arrives: the tool pre-allocates every new file
/// at full size first, and a resumed one re-hashes what is already on disk. Without this the row just
/// reads "Downloading, 0 B of 4.49 GB" and looks hung.
/// </remarks>
public enum DepotPhase
{
    /// <summary>Fetching the depot manifest.</summary>
    Manifest,
    /// <summary>Creating zero-filled files at their final size. No bytes are being fetched yet.</summary>
    PreAllocating,
    /// <summary>Re-hashing files that already exist (a resume with -validate).</summary>
    Validating,
    /// <summary>Actually pulling chunks.</summary>
    Downloading,
}
