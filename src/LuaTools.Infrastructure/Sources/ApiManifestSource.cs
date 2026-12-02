using System.IO;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Sources;


/// <summary>
/// RES-001: the lua.tools API — the only remote source that exists today. Handles the observed
/// quirks: stale-cache discard, optional ZIP wrapping, Steam-manifest magic verification, and
/// installation into depotcache so the returned path is the canonical cached one.
/// </summary>
public sealed class ApiManifestSource(
    LuaToolsApiClient api, DepotDownloaderService depotTool, LuaInstaller installer,
    IFileSystem? fs = null, IAppStrings? strings = null) : IManifestSource
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    public string Name => "lua.tools-api";
    public int Priority => 10;
    public ManifestSourceCaps Capabilities => ManifestSourceCaps.Remote | ManifestSourceCaps.RequiresAuth;

    public async Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct)
    {
        // Something unusable may still sit under the right name. It has to go before the fetch, or
        // InstallManifestFile will skip the copy and hand the bad file straight back.
        depotTool.DiscardCachedManifest(request.DepotId, request.ManifestId);

        if (!depotTool.CanFetchManifests)
            throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_SignIn));

        DownloadedFile staged;
        try
        {
            staged = await api.DownloadDepotManifestAsync(request.DepotId, request.ManifestId, null, ct).ConfigureAwait(false);
        }
        catch (AuthException)
        {
            // Signed out between opening the picker and the download starting.
            throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_SignIn));
        }

        string unzipDir = Path.Combine(Path.GetDirectoryName(staged.FilePath)!, "mf_" + Guid.NewGuid().ToString("N"));
        try
        {
            InstallFetchedManifest(staged, request, unzipDir);
        }
        finally
        {
            ManifestJobFactory.DeleteStaged(staged.FilePath);
            try { if (_fs.DirectoryExists(unzipDir)) _fs.DeleteDirectory(unzipDir, recursive: true); } catch { /* temp dir cleanup is best-effort */ }
        }

        return new ManifestSourceResult(
            depotTool.ResolveManifestPath(request.DepotId, request.ManifestId)
                ?? throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoManifest)),
            "lua.tools-api");
    }

    // The API is expected to serve raw manifest bytes, but has been observed returning them inside
    // a ZIP (a single entry named "z"). Sniff rather than assume: writing the wrapper into
    // depotcache yields a file SteamKit rejects with "Unrecognized magic value 4034B50", and it
    // is sticky once written because InstallManifestFile skips an existing destination.
    private void InstallFetchedManifest(DownloadedFile staged, ManifestFetchRequest request, string unzipDir)
    {
        string manifestFile = staged.FilePath;
        if (ManifestJobFactory.IsZip(staged.FilePath))
        {
            _fs.CreateDirectory(unzipDir);
            using var reader = ArchiveReader.Open(staged.FilePath);
            var entry = reader.Entries.FirstOrDefault(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Path))
                ?? throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoManifest));

            // InstallManifestFile names the destination after this file, so it must already carry
            // the <depot>_<manifest>.manifest name; the entry inside the zip is just called "z".
            manifestFile = Path.Combine(unzipDir, $"{request.DepotId}_{request.ManifestId}.manifest");
            ArchiveEntryIO.CopyToFile(entry, manifestFile);
        }

        // Check BEFORE writing. A bad file that reaches depotcache is sticky, so every later run
        // resolves it locally and fails identically with no way back short of deleting it by hand.
        if (!ManifestJobFactory.IsSteamManifest(manifestFile))
            throw new DownloadAbortedException(_strings.Get(StringKey.Depot_Err_NoManifest));

        // Reuse the same depotcache write that manifest installs already use: it keeps the
        // <depot>_<manifest>.manifest name, skips an identical existing file and stamps the mtime.
        var result = installer.InstallManifestFile(manifestFile);
        if (result.AnyFailed)
            throw new DownloadAbortedException(result.Error ?? _strings.Get(StringKey.Depot_Err_NoManifest));
    }
}
