using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Security;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Domain.Depots;

namespace LuaTools.Infrastructure.Processes;

/// <summary>
/// Runs <c>Steamless.CLI.exe</c> (atom0s/Steamless) to strip SteamStub DRM from a game's executable(s).
/// The tool is downloaded once from GitHub (via <see cref="GithubProxy"/>, so it works in blocked regions)
/// and cached under %AppData%\LuaToolsGui\steamless. The target exe(s) are resolved precisely from Steam's
/// own launch config (<see cref="SteamDepotInfo"/> → config.launch), supplemented by a filtered recursive
/// scan so bootstrap launchers don't hide the game executable. Each patched exe is backed up to <c>&lt;exe&gt;.bak</c>
/// first. Steamless silently no-ops on exes without DRM, so over-selection is harmless.
/// </summary>
public class SteamlessService(GithubProxy gh, SteamLibraryService library, SteamDepotInfo depots, CacheService cache,
    IFileSystem? fs = null, IClock? clock = null, ToolVersionPins? pins = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly ToolVersionPins _pins = pins ?? ToolVersionPins.Empty;

    private static readonly string ToolDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui", "steamless");
    private static string CliPath => Path.Combine(ToolDir, "Steamless.CLI.exe");

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // Redists/launchers/anti-cheat/etc. to ignore in the fallback folder scan (mirrors the reference script).
    private static readonly string[] SkipPatterns =
    [
        "redist", "vcredist", "directx", "dxsetup", "vc_redist", "dotnet", "setup", "install", "uninstall",
        "crashreport", "crashhandler", "bugsplat", "easyanticheat", "battleye", "be_service", "launch",
        "_launcher", "bootstrap", "cefprocess", "cef_process", "steamwebhelper", "uplay",
    ];

    private readonly SemaphoreSlim _toolGate = new(1, 1);

    /// <summary>How long an up-to-date check is trusted before we ask GitHub again.</summary>
    private static readonly TimeSpan ToolCheckInterval = TimeSpan.FromHours(6);

    private bool CheckedRecently(long lastMs) =>
        lastMs > 0 && _clock.UtcNow.ToUnixTimeMilliseconds() - lastMs < (long)ToolCheckInterval.TotalMilliseconds;

    /// <summary>
    /// Ensure Steamless.CLI.exe is on disk and reasonably current. Null only if no usable tool exists.
    /// </summary>
    /// <remarks>
    /// Was a bare <c>File.Exists</c>, which pinned the first download forever. Now the installed release
    /// tag is recorded and re-checked at most every <see cref="ToolCheckInterval"/>.
    ///
    /// <para><b>A failed check never disables a working tool</b> — every failure path falls back to an
    /// existing <c>CliPath</c>, so being offline can't break DRM removal for someone who already has it.</para>
    /// </remarks>
    public async Task<string?> EnsureToolAsync(IProgress<double?>? progress, CancellationToken ct = default)
    {
        if (_fs.FileExists(CliPath) && CheckedRecently(cache.SteamlessCheckedAtMs)) return CliPath;

        await _toolGate.WaitAsync(ct).ConfigureAwait(false);
        bool have = false;
        try
        {
            have = _fs.FileExists(CliPath);
            if (have && CheckedRecently(cache.SteamlessCheckedAtMs)) return CliPath; // won the race

            // A failed lookup still counts as "we looked", so an offline run backs off instead of
            // retrying the whole GithubProxy mirror chain on the next call.
            void RecordAttempt() =>
                cache.SteamlessCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();

            var (release, asset) = await FetchLatestZipAssetAsync(ct).ConfigureAwait(false);
            if (asset is null)
            {
                if (have) RecordAttempt();
                return have ? CliPath : null;
            }

            // Already on the published build: record that we looked and skip the download.
            if (have && !string.IsNullOrEmpty(release!.TagName)
                     && string.Equals(release.TagName, cache.SteamlessVersion, StringComparison.Ordinal))
            {
                cache.SteamlessCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
                return CliPath;
            }

            if (!await DownloadAndInstallAsync(asset, release!, progress, ct).ConfigureAwait(false))
            {
                if (have) RecordAttempt();
                return have ? CliPath : null;
            }

            cache.SteamlessCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
            return CliPath;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            if (have) cache.SteamlessCheckedAtMs = _clock.UtcNow.ToUnixTimeMilliseconds();
            return have ? CliPath : null;
        }
        finally { _toolGate.Release(); }
    }

    /// <summary>Latest release → the single distributable .zip asset. Null asset when the lookup fails
    /// or the release carries no zip; the caller falls back to an existing copy either way.</summary>
    private async Task<(GithubRelease? Release, GithubAsset? Asset)> FetchLatestZipAssetAsync(CancellationToken ct)
    {
        string url = ToolVersionPins.ReleaseApiUrl(AppConfig.SteamlessRepo, _pins.GetPin("steamless"));
        using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
        if (res is null || !res.IsSuccessStatusCode)
            return (null, null);

        var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
        var asset = release?.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        return (release, asset);
    }

    /// <summary>Download + verify + extract the asset into <see cref="ToolDir"/>, then record
    /// provenance + the installed version. False → the caller falls back to an existing copy.</summary>
    private async Task<bool> DownloadAndInstallAsync(
        GithubAsset asset, GithubRelease release, IProgress<double?>? progress, CancellationToken ct)
    {
        _fs.CreateDirectory(ToolDir);
        string zipPath = Path.Combine(ToolDir, "steamless.zip");
        await gh.DownloadAsync(asset.DownloadUrl, zipPath, progress, ct).ConfigureAwait(false);

        // Verify before overwriting a working install: this is an executable we then run.
        if (!AssetHash.Matches(zipPath, asset.Digest))
        {
            try { _fs.DeleteFile(zipPath); } catch { /* stale download cleanup is best-effort */ }
            return false;
        }

        string zipSha = AssetHash.OfFile(zipPath);

        // Extract the WHOLE zip: the CLI needs its plugin DLLs alongside it.
        await SafeExtractor.ExtractArchiveStagedAsync(zipPath, ToolDir, ct: ct).ConfigureAwait(false);
        try { _fs.DeleteFile(zipPath); } catch { /* leftover zip is harmless */ }

        if (!_fs.FileExists(CliPath))
            return false;

        ToolProvenanceStore.Write(ToolDir, new ToolProvenance(
            "Steamless", asset.DownloadUrl, release.TagName, zipSha,
            ToolProvenanceStore.SignatureOf(ToolDir, "Steamless.CLI.exe").ToString(),
            _clock.UtcNow));
        cache.SteamlessVersion = release.TagName;
        return true;
    }

    /// <summary>Strip SteamStub DRM from a game's executable(s). Best-effort; never throws out of the loop.</summary>
    public async Task<SteamlessResult> PatchGameAsync(long appId, IProgress<double?>? progress, CancellationToken ct = default)
    {
        string? installDir = library.GetInstallDir(appId);
        if (installDir is null)
            return new SteamlessResult(0, 0, 0, "no-install");

        var exes = await ResolveExesAsync(appId, installDir, ct).ConfigureAwait(false);
        if (exes.Count == 0)
            return new SteamlessResult(0, 0, 0, "no-exe");

        // DRM-free launchers (and already unpacked games) need no work and aren't failed patches.
        exes = exes.Where(MayHaveSteamStub).ToList();
        if (exes.Count == 0)
            return new SteamlessResult(0, 0, 0, null);

        string? cli = await EnsureToolAsync(progress, ct).ConfigureAwait(false);
        if (cli is null)
            return new SteamlessResult(0, 0, 0, "tool");

        int patched = 0, unchanged = 0;
        foreach (string exe in exes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RunCliAsync(cli, exe, ct).ConfigureAwait(false);

                string unpacked = exe + ".unpacked.exe";
                if (_fs.FileExists(unpacked))
                {
                    // Back the original up (only once, never clobber a known-good .bak), then swap in.
                    string bak = exe + ".bak";
                    if (!_fs.FileExists(bak)) _fs.CopyFile(exe, bak);
                    _fs.DeleteFile(exe);
                    _fs.MoveFile(unpacked, exe);
                    patched++;
                }
                else
                {
                    unchanged++; // no SteamStub DRM, or Steamless declined. Leave it as-is
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                unchanged++;
                try { _fs.DeleteFile(exe + ".unpacked.exe"); } catch { /* stray partial */ }
            }
        }
        return new SteamlessResult(patched, unchanged, exes.Count, null);
    }

    /// <summary>The exe(s) to patch: Steam's launch config plus a filtered folder scan.</summary>
    private async Task<IReadOnlyList<string>> ResolveExesAsync(long appId, string installDir, CancellationToken ct)
    {
        var info = await depots.GetAsync(appId, ct).ConfigureAwait(false);
        return ResolveExes(installDir, info?.LaunchExes ?? []);
    }

    /// <summary>Test seam: resolve local candidates without fetching Steam's launch config.</summary>
    internal IReadOnlyList<string> ResolveExes(string installDir, IReadOnlyList<string> launchExes)
    {
        // Keep configured launch targets first, even if their names match a scan exclusion.
        var resolved = launchExes
            .Select(rel => Path.GetFullPath(Path.Combine(installDir, rel)))
            .Where(_fs.FileExists)
            .ToList();

        // A configured target can be a DRM-free bootstrap; also inspect the nested game executables.
        try
        {
            resolved.AddRange(_fs.EnumerateFiles(installDir, "*.exe", recursive: true)
                .Where(p => !p.EndsWith(".unpacked.exe", StringComparison.OrdinalIgnoreCase))
                .Where(p => !SkipPatterns.Any(s => Path.GetFileName(p).Contains(s, StringComparison.OrdinalIgnoreCase)))
                .Select(Path.GetFullPath));
        }
        catch { /* keep known launch targets if the folder scan fails */ }

        return resolved.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>All supported SteamStub variants have a .bind section; inspect only the PE headers.</summary>
    internal bool MayHaveSteamStub(string path)
    {
        try
        {
            using var stream = _fs.OpenRead(path);
            using var pe = new PEReader(stream);
            return pe.PEHeaders.PEHeader is not null && pe.PEHeaders.SectionHeaders.Any(section =>
                string.Equals(section.Name, ".bind", StringComparison.OrdinalIgnoreCase));
        }
        catch (BadImageFormatException) { return false; } // not a valid executable
        // Keep unreadable candidates so processing reports failures instead of silently skipping them.
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static async Task RunCliAsync(string cliPath, string exePath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(cliPath, $"\"{exePath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(cliPath) ?? Environment.CurrentDirectory,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Steamless.");
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
    }
}
