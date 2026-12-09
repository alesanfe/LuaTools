using System.Diagnostics;
using System.IO;
using LuaTools.Domain;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Configuration;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Downloads + launches CloudRedirect.exe, the user-facing CloudRedirect GUI manager from
/// <see cref="AppConfig.CloudRedirectRepo"/>. The exe is fetched once from the latest GitHub release (via
/// <see cref="GithubProxy"/>, so it works in blocked regions) and cached under
/// %AppData%\LuaToolsGui\cloudredirect\&lt;owner&gt;_&lt;repo&gt;. It self-updates from the repo it was built
/// for, so the cache is keyed by repo: an exe cached from another repo would never move to this one, so it's
/// left behind and a fresh copy is downloaded. The Mode page's "Manage" button (shown when CloudRedirect is
/// the active mode) calls <see cref="LaunchAsync"/>, which opens its window visibly and returns immediately.
/// (Separate from the silent CloudRedirectCLI.exe the mode-install flow runs.)
/// </summary>
public class CloudRedirectService(GithubProxy gh, IFileSystem? fs = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    private static readonly string ToolDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui",
            "cloudredirect", AppConfig.CloudRedirectRepo.Replace('/', '_'));
    private static string ExePath => Path.Combine(ToolDir, "CloudRedirect.exe");

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Ensure CloudRedirect.exe is on disk (downloads the latest release asset once). Returns its
    /// path, or null if it couldn't be obtained.</summary>
    public async Task<string?> EnsureToolAsync(IProgress<double?>? progress, CancellationToken ct = default)
    {
        if (_fs.FileExists(ExePath)) return ExePath;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fs.FileExists(ExePath)) return ExePath; // won the race

            // RES-002: ordered repo candidates — the primary repo went 404 upstream, so an
            // active fork is tried next. Bounded by the candidate list (no infinite rotation).
            var found = await gh.LatestReleaseAsync(AppConfig.CloudRedirectRepoCandidates, ct).ConfigureAwait(false);
            var asset = found?.Release.Assets.FirstOrDefault(
                a => a.Name.Equals("CloudRedirect.exe", StringComparison.OrdinalIgnoreCase));
            if (asset is null) return null;

            _fs.CreateDirectory(ToolDir);
            await gh.DownloadAsync(asset.DownloadUrl, ExePath, progress, ct).ConfigureAwait(false); // single exe, no zip to extract

            return _fs.FileExists(ExePath) ? ExePath : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
        finally { _gate.Release(); }
    }

    /// <summary>Download (if needed), and launch the CloudRedirect GUI. Fire-and-forget. Its window opens and
    /// we don't wait for it. Returns false if the tool couldn't be downloaded or started.</summary>
    public async Task<bool> LaunchAsync(IProgress<double?>? progress, CancellationToken ct = default)
    {
        string? exe = await EnsureToolAsync(progress, ct).ConfigureAwait(false);
        if (exe is null) return false;

        try
        {
            // GUI app: show its window (UseShellExecute) and don't block our app on it.
            using var proc = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = ToolDir,
            });
            return true;
        }
        catch { return false; }
    }
}
