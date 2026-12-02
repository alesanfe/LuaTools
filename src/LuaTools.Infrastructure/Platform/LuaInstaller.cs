using System.IO;
using System.Text.RegularExpressions;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Installs downloaded lua/manifest files into Steam: &lt;appid&gt;.lua → config\stplug-in,
/// *.manifest → depotcache. Best-effort per file (a locked file doesn't abort the rest).
///
/// Note the asymmetry, it is not a typo: stplug-in is under config (it is SteamTools'), depotcache is
/// NOT (it is Steam's own, a sibling of steamapps). See <c>SteamService.DepotCacheDir</c>.
///
/// When the "Auto Update Apps" setting is on (default), setManifestid() lines in the lua are
/// commented out so the app isn't pinned to a version and Steam keeps it updated. When off, the
/// lua is installed as-is (manifest pins intact). Manifest files are copied either way.
/// </summary>
public partial class LuaInstaller(SteamService steam, SettingsService settings, CacheService cache, LuaVault vault,
    IClock? clock = null, IFileSystem? fs = null, IAppStrings? strings = null)
{
    private readonly IClock _clock = clock ?? SystemClock.Instance;
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;

    private bool AutoUpdate => settings.AutoUpdateApps;

    /// <summary>Raised (with the appid) whenever a lua is successfully installed, via any path (plugin,
    /// drag-drop, Add page, Fixes). The UI subscribes to refresh the library live. May fire on a
    /// background thread, so handlers must marshal to the UI thread.</summary>
    public event EventHandler<AppIdEventArgs>? Installed;

    /// <summary>
    /// The Steam build id a lua file name declares (&lt;appid&gt;_&lt;buildid&gt;.lua), or null for a plain
    /// &lt;appid&gt;.lua. This is the ONLY place build identity comes from. The file name, whether that's a
    /// staged download (which keeps the server's Content-Disposition name) or an entry inside a zip.
    /// </summary>
    public static string? BuildIdFromFileName(string path) => LuaFileNames.BuildIdFromFileName(path);

    /// <summary>
    /// A lua named &lt;appid&gt;_&lt;buildid&gt;.lua must keep its manifest pins, even with "Auto Update Apps"
    /// on. Those pins ARE the build. Installing it de-pinned would hand the user whatever version Steam
    /// ships today while calling it the build they picked. Same reasoning as a Denuvo fix's forceLocked.
    /// </summary>
    private static bool KeepPinsFor(string? buildId, bool forceLocked) => forceLocked || buildId is not null;

    /// <summary>
    /// Store what was just written to stplug-in. Called with the INSTALLED file (not the staged source) so
    /// the stored bytes are exactly what Steam reads, which is what makes this variant resolve as the
    /// active one.
    ///
    /// <para>
    /// A build lua (<c>&lt;appid&gt;_&lt;buildid&gt;.lua</c>) is captured as its own variant. Those
    /// accumulate, that's the point of the switcher. A plain lua instead re-points the single Default slot
    /// via <see cref="LuaVault.SyncDefaultFromLive"/>: capturing it would append a second "default" row
    /// every time a game was re-added from a different generator, which is exactly the bug this replaced.
    /// </para>
    /// </summary>
    private void CaptureInstalled(long appId, string installedPath, string? buildId, string? source)
    {
        try
        {
            if (buildId is not null)
                vault.Capture(appId, installedPath, LuaVariantKind.Build, buildId, source);
            else
                vault.SyncDefaultFromLive(appId);
        }
        catch { /* the vault is a convenience. A hiccup here must never fail an install */ }
    }

    /// <summary>Record a just-installed appid in the "recently added" list (cache.json's LoadedAppIds), so
    /// the store-page plugin can surface it in the "games added since last Steam restart" popup. Best-effort.
    /// A caching hiccup must never fail an install. Also fires <see cref="Installed"/> so the app's own
    /// Home/Manage library views refresh (this is the single chokepoint every lua install passes through).</summary>
    private void RecordLoaded(long appId)
    {
        try { cache.SaveLoadedAppIds(cache.GetLoadedAppIds().Append(appId)); }
        catch { /* the notification is cosmetic */ }
        try { Installed?.Invoke(this, new AppIdEventArgs(appId)); }
        catch { /* a subscriber blowing up must never fail an install */ }
    }

    // setManifestid(depot, "manifestid", ...). Pins a depot to a fixed version. Commenting it out
    // (and skipping the .manifest) lets Steam fetch the latest, so the app auto-updates.
    [GeneratedRegex(@"^(?<indent>\s*)(?<call>setManifestid\s*\()", RegexOptions.IgnoreCase, 500)]
    private static partial Regex SetManifestLineRegex();

    /// <summary>Comment out every (uncommented) setManifestid line so the app isn't version-pinned.</summary>
    private static string CommentOutManifestPins(string lua)
    {
        var lines = lua.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("--", StringComparison.Ordinal)) continue; // already commented
            // Preserve the original leading whitespace, insert "-- " before setManifestid.
            lines[i] = SetManifestLineRegex().Replace(lines[i], "${indent}-- ${call}");
        }
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Write a lua to <paramref name="dest"/>. Comments out manifest pins when AutoUpdate is on, UNLESS
    /// <paramref name="forceLocked"/> is set (Denuvo fixes must stay version-pinned → keep setManifestid).
    /// </summary>
    private void WriteLua(string sourceLuaPath, string dest, bool forceLocked = false)
    {
        // REL-005: <dest> lives in stplug-in where the DLL reads it while Steam runs. A plain
        // WriteAllText/Copy truncates first — the DLL could load a truncated lua. Temp+move instead.
        if (AutoUpdate && !forceLocked)
        {
            string lua = _fs.ReadAllText(sourceLuaPath);
            AtomicFileWriter.ReplaceAllText(dest, CommentOutManifestPins(lua));
        }
        else
        {
            AtomicFileWriter.ReplaceFile(sourceLuaPath, dest);
        }
        StampNow(dest, _clock.Now);
    }

    /// <summary>Path of the already-installed &lt;appid&gt;.lua in stplug-in, or null.</summary>
    public string? ReadInstalledLua(long appId)
    {
        string? dir = steam.StPlugInDir;
        if (dir is null) return null;
        string path = Path.Combine(dir, $"{appId}.lua");
        return _fs.FileExists(path) ? path : null;
    }

    /// <summary>Copy a bare &lt;appid&gt;.lua into stplug-in (overwrites). Used for DLC unlocks.
    /// <paramref name="forceLocked"/> keeps manifest pins (for Denuvo fixes). The build id is read from
    /// <paramref name="luaPath"/>'s own name, so a &lt;appid&gt;_&lt;buildid&gt;.lua is vaulted as that build.</summary>
    public InstallResult InstallLua(string luaPath, long appId, bool forceLocked = false, string? source = null)
    {
        string? dir = steam.StPlugInDir;
        if (dir is null) return InstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));

        try
        {
            _fs.CreateDirectory(dir);
            string dest = Path.Combine(dir, $"{appId}.lua");
            string? buildId = BuildIdFromFileName(luaPath);

            WriteLua(luaPath, dest, KeepPinsFor(buildId, forceLocked));
            CaptureInstalled(appId, dest, buildId, source); // exactly what Steam now reads → the active build
            RecordLoaded(appId);
            return new InstallResult(LuaInstalled: true, ManifestCount: 0, Failed: [], Error: null);
        }
        catch (Exception ex)
        {
            return InstallResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Stamp a freshly-installed file's timestamps to "now". File.Copy/extract carries the source's
    /// timestamps (and NTFS tunneling can preserve an old CreationTime when overwriting), so without
    /// this a just-added lua can show a months-old "Added" date. Best-effort.
    /// </summary>
    private void StampNow(string path, DateTimeOffset now)
    {
        try
        {
            _fs.SetCreationTime(path, now.LocalDateTime);
            _fs.SetLastWriteTime(path, now.LocalDateTime);
        }
        catch { /* timestamp is cosmetic, never fail an install over it */ }
    }

    /// <summary>
    /// Every installed game lua in stplug-in, as (appid, full path). Skips non-numeric names
    /// (Steamtools.lua etc.). Shared by the Manage and Builds pages so the scan rule lives in one place.
    /// </summary>
    public static IEnumerable<(long AppId, string Path)> EnumerateInstalled(string stPlugInDir, IFileSystem? fs = null)
    {
        var f = fs ?? PhysicalFileSystem.Instance;
        if (!f.DirectoryExists(stPlugInDir)) yield break;
        foreach (string path in f.EnumerateFiles(stPlugInDir, "*.lua"))
            if (long.TryParse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture, out long appId))
                yield return (appId, path);
    }

    /// <summary>True if the path is a file type we know how to install (.lua, .manifest, .zip, .7z).</summary>
    public static bool IsInstallable(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".lua", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".manifest", StringComparison.OrdinalIgnoreCase)
            || IsArchiveFile(path);
    }

    /// <summary>True for container archives we can install (.zip, .7z).</summary>
    public static bool IsArchiveFile(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".7z", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The appid a dropped .lua/.zip represents, taken from the leading digits of its file name.
    /// Tolerates the browser's duplicate suffix and similar, e.g. "3768760 (1).lua" → 3768760.
    /// </summary>
    public static long? AppIdFromFileName(string path) => LuaFileNames.AppIdFromFileName(path);

    /// <summary>
    /// Resolve the appid for a dropped archive (.zip/.7z): the archive's own filename if numeric,
    /// else the numeric name of the .lua entry inside it (e.g. an archive containing 480.lua).
    /// Null if neither yields an appid. Format-agnostic — ArchiveReader verifies content.
    /// </summary>
    public static long? AppIdForArchive(string archivePath)
    {
        if (AppIdFromFileName(archivePath) is { } fromName) return fromName;
        try
        {
            using var reader = ArchiveReader.Open(archivePath);
            // AppIdFromFileName (leading digits) rather than a whole-name parse, so a
            // build-named entry like "386940_18234567.lua" still resolves to 386940.
            return reader.Entries
                .Where(entry => !entry.IsDirectory
                    && entry.LeafName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                .Select(entry => AppIdFromFileName(entry.LeafName))
                .FirstOrDefault(id => id is not null);
        }
        catch { /* unreadable archive. Caller handles null */ }
        return null;
    }

    /// <summary>
    /// Install a loose .lua file by its filename appid (&lt;appid&gt;.lua → stplug-in). The .lua at
    /// <paramref name="luaPath"/> may have any name; it's copied as &lt;appid&gt;.lua.
    /// </summary>
    public InstallResult InstallLuaFile(string luaPath, long appId, bool forceLocked = false, string? source = null) =>
        InstallLua(luaPath, appId, forceLocked, source);

    /// <summary>Copy a loose .manifest into depotcache, keeping its (depot_manifest).manifest name.</summary>
    public InstallResult InstallManifestFile(string manifestPath)
    {
        string? dir = steam.DepotCacheDir;
        if (dir is null) return InstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));
        try
        {
            _fs.CreateDirectory(dir);
            string dest = Path.Combine(dir, Path.GetFileName(manifestPath));
            // Content-addressed name → identical bytes if it already exists. Skip (counts as installed)
            // rather than overwrite, which would needlessly fail when Steam has the file open.
            if (!_fs.FileExists(dest))
            {
                _fs.CopyFile(manifestPath, dest, overwrite: false);
                StampNow(dest, _clock.Now);
            }
            return new InstallResult(LuaInstalled: false, ManifestCount: 1, Failed: [], Error: null);
        }
        catch (Exception ex)
        {
            return InstallResult.Fail(ex.Message);
        }
    }

    /// <summary>What one archive entry did for <see cref="InstallArchive"/>.</summary>
    private enum ZipEntryResult { Skipped, LuaInstalled, ManifestInstalled, Failed }

    /// <summary>
    /// Install a dropped archive (.zip/.7z) into Steam: the .lua → stplug-in (renamed to
    /// &lt;appid&gt;.lua), every *.manifest → depotcache. Archives may carry no manifests. That's
    /// fine. Best-effort. <paramref name="forceLocked"/> keeps manifest pins (for Denuvo fixes).
    /// One format-agnostic path — ArchiveReader verifies content, not extension.
    /// </summary>
    public InstallResult InstallArchive(string archivePath, long appId, bool forceLocked = false, string? source = null)
    {
        string? plugDir = steam.StPlugInDir;
        string? depotDir = steam.DepotCacheDir;
        if (plugDir is null || depotDir is null)
            return InstallResult.Fail(_strings.Get(StringKey.Err_SteamNotFound));

        try
        {
            using var reader = ArchiveReader.Open(archivePath);
            if (reader.IsEncrypted)
                return InstallResult.Fail(_strings.Format(StringKey.Err_OpenDownloadFailed,
                    "encrypted archives are not supported"));
            return InstallEntries(reader.Entries, plugDir, depotDir, appId, forceLocked, source);
        }
        catch (ExtractionException ex)
        {
            return InstallResult.Fail(_strings.Format(StringKey.Err_OpenDownloadFailed, ex.Failure.TechnicalMessage));
        }
        catch (Exception ex)
        {
            return InstallResult.Fail(_strings.Format(StringKey.Err_OpenDownloadFailed, ex.Message));
        }
    }

    /// <summary>Run the shared install loop over archive entry descriptors from any container
    /// format. Entries are matched by leaf name — same contract the zip path always had
    /// (ZipArchiveEntry.Name is the leaf), now uniform for .7z too.</summary>
    private InstallResult InstallEntries(IEnumerable<ArchiveEntryDescriptor> entries,
        string plugDir, string depotDir, long appId, bool forceLocked, string? source)
    {
        bool luaInstalled = false;
        int manifestCount = 0;
        var failed = new List<string>();

        try { _fs.CreateDirectory(plugDir); } catch { /* reported per-file below */ }
        try { _fs.CreateDirectory(depotDir); } catch { /* reported per-file below */ }

        foreach (var entry in entries)
        {
            if (entry.IsDirectory || entry.LinkTarget is not null) continue;
            switch (InstallArchiveEntry(entry, plugDir, depotDir, appId, forceLocked, source))
            {
                case ZipEntryResult.LuaInstalled: luaInstalled = true; break;
                case ZipEntryResult.ManifestInstalled: manifestCount++; break;
                case ZipEntryResult.Failed: failed.Add(entry.LeafName); break;
            }
        }

        return new InstallResult(luaInstalled, manifestCount, failed, Error: null);
    }

    /// <summary>Install one archive entry into Steam and report which counter the caller should bump.</summary>
    private ZipEntryResult InstallArchiveEntry(ArchiveEntryDescriptor entry, string plugDir, string depotDir,
        long appId, bool forceLocked, string? source)
    {
        string name = entry.LeafName;
        if (string.IsNullOrEmpty(name)) return ZipEntryResult.Skipped; // skip directory entries

        bool isLua = name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
        bool isManifest = name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase);
        if (!isLua && !isManifest) return ZipEntryResult.Skipped; // ignore anything else

        // The lua is forced to <appid>.lua; manifests keep their (depot_manifest) name — but
        // even a leaf name can carry "\.." tricks, so the manifest path goes through the same
        // containment check as SafeExtractor.
        string? dest = isLua
            ? Path.Combine(plugDir, $"{appId}.lua")
            : SafeExtractor.ResolveEntryPath(depotDir, name);
        if (dest is null) return ZipEntryResult.Failed;

        // Manifest filenames are content-addressed (the id is a hash of the content), so an
        // existing one is byte-identical. Skip it. Avoids needless work and, importantly, the
        // "file in use" failure when Steam is running and already has that manifest open.
        if (isManifest && _fs.FileExists(dest))
            return ZipEntryResult.ManifestInstalled;

        try
        {
            if (isLua)
            {
                InstallZippedLua(entry, dest, appId, forceLocked, source);
                return ZipEntryResult.LuaInstalled;
            }

            ExtractZippedManifest(entry, dest);
            return ZipEntryResult.ManifestInstalled;
        }
        catch
        {
            return ZipEntryResult.Failed; // e.g. file locked because Steam is running
        }
    }

    /// <summary>Write an archive's .lua entry as &lt;appid&gt;.lua in stplug-in (via a temp file so the
    /// possibly manifest-stripped transform applies), then vault + record it.</summary>
    private void InstallZippedLua(ArchiveEntryDescriptor entry, string dest,
        long appId, bool forceLocked, string? source)
    {
        // Extract to a temp file, then write the (possibly manifest-stripped) lua.
        string tmp = Path.Combine(Path.GetTempPath(), $"luatools_{Guid.NewGuid():N}.lua");
        try
        {
            WriteEntryTo(entry, tmp);
            // The ENTRY name is what carries the build id ("386940_18234567.lua"); `dest`
            // has already been flattened to <appid>.lua above, so it can't be read from there.
            string? buildId = BuildIdFromFileName(entry.LeafName);

            WriteLua(tmp, dest, KeepPinsFor(buildId, forceLocked));
            CaptureInstalled(appId, dest, buildId, source);
            RecordLoaded(appId);
        }
        finally { try { _fs.DeleteFile(tmp); } catch { /* best effort */ } }
    }

    /// <summary>Copy an archive's .manifest entry into depotcache under its content-addressed name.</summary>
    private void ExtractZippedManifest(ArchiveEntryDescriptor entry, string dest)
    {
        WriteEntryTo(entry, dest);
        StampNow(dest, _clock.Now);
    }

    /// <summary>Bounded entry→file copy through the IFileSystem seam; partial output is
    /// removed on failure so a truncated manifest never reaches depotcache.</summary>
    private void WriteEntryTo(ArchiveEntryDescriptor entry, string dest)
    {
        try
        {
            using var dst = _fs.CreateFile(dest);
            ArchiveEntryIO.CopyBounded(entry, dst);
        }
        catch
        {
            try { _fs.DeleteFile(dest); } catch { /* best effort */ }
            throw;
        }
    }
}
