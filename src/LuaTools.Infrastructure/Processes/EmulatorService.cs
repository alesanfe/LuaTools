using System.Globalization;
using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Goldberg;
using LuaTools.Domain.Depots;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.Goldberg;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Platform;
using SteamKit2;

namespace LuaTools.Infrastructure.Processes;

/// <summary>
/// Deploys the Goldberg-family Steam emulator into a game's folder. The DLLs come from the
/// <c>Goldberg/</c> tree inside the SteamAutoCrack bundle — already downloaded, digest-verified
/// and extracted by <see cref="SteamAutoCrackService"/>, so this reuses that vetted install
/// instead of fetching emulator binaries from a second source.
/// </summary>
/// <remarks>
/// <para>Per target <c>steam_api(64).dll</c>: the original is kept once as <c>&lt;dll&gt;.bak</c>,
/// the emu DLL is copied over it, and <c>steam_appid.txt</c> is dropped beside it so the emulator
/// knows which app to present. Re-applying is idempotent — the .bak is never overwritten, so the
/// true original survives every run. <see cref="Revert"/> restores the .bak files.</para>
///
/// <para>Only the <c>regular</c> payloads are used: <c>experimental/</c> is the ColdClientLoader
/// variant that needs steamclient injection, a different mechanism entirely.</para>
/// </remarks>
public sealed class EmulatorService(SteamAutoCrackService sac, SteamLibraryService library,
    IFileSystem? fs = null, ISteamKitGateway? gateway = null, SteamAppListCache? appNames = null,
    GoldbergSchemaService? schemas = null,
    LuaTools.Application.Abstractions.IGoldbergInventoryProvider? inventory = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly ISteamKitGateway? _gateway = gateway;
    private readonly SteamAppListCache? _appNames = appNames;
    private readonly GoldbergSchemaService? _schemas = schemas;
    private readonly LuaTools.Application.Abstractions.IGoldbergInventoryProvider? _inventory = inventory;

    /// <summary>DLL name → payload path inside the SAC bundle's Goldberg tree. The emu ships one
    /// build per architecture and the game's own dll name already encodes which it needs.</summary>
    internal static string? PayloadRelPath(string dllFileName) => dllFileName switch
    {
        "steam_api64.dll" => Path.Combine("Goldberg", "regular", "x64", "steam_api64.dll"),
        "steam_api.dll" => Path.Combine("Goldberg", "regular", "x86", "steam_api.dll"),
        _ => null,
    };

    /// <summary>Apply the emulator to every Steamworks DLL under the game's install dir.</summary>
    public async Task<EmulatorResult> ApplyAsync(
        long appId, IProgress<double?>? progress, CancellationToken ct = default)
    {
        string? installDir = library.GetInstallDir(appId);
        if (installDir is null) return new EmulatorResult(0, 0, 0, "no-install");

        string? payloadDir = await EnsurePayloadAsync(progress, ct).ConfigureAwait(false);
        if (payloadDir is null) return new EmulatorResult(0, 0, 0, "tool");

        // Enrich steam_settings with real appinfo when the CM session can serve it — best-effort,
        // the apply never fails over missing metadata.
        KeyValue? appInfo = await TryGetAppInfoAsync((uint)appId, ct).ConfigureAwait(false);
        if (_appNames is not null)
            try { await _appNames.EnsureLoadedAsync().WaitAsync(ct).ConfigureAwait(false); }
            catch { /* name lookup is optional decoration */ }
        Func<uint, string?>? nameOf = _appNames is null ? null : id => _appNames.GetName(id);

        // Épica K consumer: a complete schema adds achievements.json + achievement_images to
        // each fresh steam_settings. Misses degrade silently — same rule as appinfo. Skip the
        // whole chain when no settings dir would be written anyway (no dll targets, or every
        // dir already has a user/SAC steam_settings — the same skip rule WriteSteamSettings
        // applies), so a re-apply never pays for icon downloads it won't use.
        bool needsSettings = FindTargets(installDir)
            .Select(t => Path.GetDirectoryName(t)!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Any(d => !_fs.DirectoryExists(Path.Combine(d, "steam_settings")));

        string? schemaJson = null;
        string? iconDir = null;
        string? inventoryJson = null;
        IReadOnlyDictionary<string, string>? controllerPresets = null;
        if (needsSettings)
        {
            schemaJson = await TryGetSchemaJsonAsync(appId, ct).ConfigureAwait(false);
            if (schemaJson is not null)
            {
                var schema = GoldbergSchemaParser.TryParse(schemaJson, GoldbergSettingsWriter.LanguageName());
                if (schema is { Achievements.Count: > 0 })
                    iconDir = await StageSchemaIconsAsync(schema, ct).ConfigureAwait(false);
            }
            inventoryJson = await TryGetInventoryJsonAsync(appId, ct).ConfigureAwait(false);
            controllerPresets = await TryGetControllerPresetsAsync(appInfo, ct).ConfigureAwait(false);
        }

        try
        {
            return ApplyCore(installDir, payloadDir, appId, ct, appInfo, nameOf,
                schemaJson, iconDir, inventoryJson, controllerPresets);
        }
        finally
        {
            if (iconDir is not null) TryDeleteDir(iconDir);
        }
    }

    /// <summary>First complete schema in the provider chain, or null — a miss is enrichment
    /// absence, never an apply failure.</summary>
    private async Task<string?> TryGetSchemaJsonAsync(long appId, CancellationToken ct)
    {
        if (_schemas is null) return null;
        try
        {
            var result = await _schemas.GetSchemaAsync(appId, ct).ConfigureAwait(false);
            return result.Complete ? result.SchemaJson : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Canonical items payload from the inventory provider, or null — same
    /// best-effort rule as the schema: a miss is enrichment absence, never an apply failure.</summary>
    private async Task<string?> TryGetInventoryJsonAsync(long appId, CancellationToken ct)
    {
        if (_inventory is null) return null;
        try { return await _inventory.GetItemsJsonAsync(appId, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Steam Input preset files (controller/*.txt) for the app, or null — needs the
    /// PICS appinfo (already fetched for language/depots) and hits only keyless endpoints,
    /// so it works with no Steam Web API key configured.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> TryGetControllerPresetsAsync(
        KeyValue? appInfo, CancellationToken ct)
    {
        ulong? pfid = GoldbergControllerConfig.SelectPublishedFileId(appInfo);
        if (pfid is null) return null;
        try
        {
            using var http = AppHttp.Create(TimeSpan.FromSeconds(20),
                new Uri(AppConfig.SteamWebApiBaseUrl));
            return await GoldbergControllerConfig.FetchPresetsAsync(pfid.Value, http, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Download the schema's icons into a temp dir the sync apply can copy from.
    /// Null when there's nothing to fetch or every download failed — icons are cosmetic.</summary>
    private async Task<string?> StageSchemaIconsAsync(GoldbergSchemaParser.Data schema, CancellationToken ct)
    {
        var map = GoldbergSchemaParser.PlanIconFiles(schema);
        if (map.Count == 0) return null;
        string dir = Path.Combine(Path.GetTempPath(), $"luatools-emuicons-{Guid.NewGuid():N}");
        try
        {
            using var http = AppHttp.CreateSecure(TimeSpan.FromSeconds(15));
            await GoldbergSchemaIcons.StageAsync(map, dir, http, _fs, ct).ConfigureAwait(false);
            if (_fs.EnumerateFiles(dir).Any()) return dir;
            TryDeleteDir(dir); // every download failed — don't leave an empty temp dir
            return null;
        }
        catch (OperationCanceledException)
        {
            TryDeleteDir(dir);
            throw;
        }
        catch { TryDeleteDir(dir); return null; }
    }

    private void TryDeleteDir(string dir)
    {
        try { if (_fs.DirectoryExists(dir)) _fs.DeleteDirectory(dir, recursive: true); }
        catch { /* temp litter is harmless */ }
    }

    /// <summary>PICS appinfo for the app, or null — gateway absent/down, PICS denied, or the
    /// app unknown all degrade to the local-only steam_settings subset.</summary>
    private async Task<KeyValue?> TryGetAppInfoAsync(uint appId, CancellationToken ct)
    {
        if (_gateway is null) return null;
        try { return await _gateway.GetAppInfoAsync(appId, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Test seam: the file work, with the payload folder caller-chosen (no SAC download).
    /// <paramref name="appInfo"/> is the PICS KV (tests build it directly); null writes the
    /// local-only steam_settings subset. <paramref name="schemaJson"/> is a validated schema
    /// payload (see <see cref="GoldbergSchemaParser"/>); <paramref name="schemaIconDir"/> is an
    /// optional staged-icon directory — pass null for the no-icons path.</summary>
    internal EmulatorResult ApplyCore(string installDir, string payloadDir, long appId,
        CancellationToken ct = default, KeyValue? appInfo = null, Func<uint, string?>? dlcName = null,
        string? schemaJson = null, string? schemaIconDir = null, string? inventoryJson = null,
        IReadOnlyDictionary<string, string>? controllerPresets = null)
    {
        var targets = FindTargets(installDir);
        if (targets.Count == 0) return new EmulatorResult(0, 0, 0, null);

        int patched = 0, skipped = 0;
        var settingsDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string target in targets)
        {
            ct.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(target);
            string? rel = PayloadRelPath(fileName);
            string payload = rel is null ? "" : Path.Combine(payloadDir, rel);
            if (rel is null || !_fs.FileExists(payload)) { skipped++; continue; }

            try
            {
                string bak = target + ".bak";
                if (!_fs.FileExists(bak)) _fs.CopyFile(target, bak);
                _fs.CopyFile(payload, target, overwrite: true);
                // The emulator resolves the appid from steam_appid.txt beside the dll (it also
                // checks steam_settings/ first — absent here, the loose file is the documented path).
                _fs.WriteAllText(
                    Path.Combine(Path.GetDirectoryName(target)!, "steam_appid.txt"),
                    appId.ToString(CultureInfo.InvariantCulture));
                settingsDirs.Add(Path.GetDirectoryName(target)!);
                patched++;
            }
            catch (OperationCanceledException) { throw; }
            catch { skipped++; }
        }

        WriteSteamSettings(settingsDirs, (uint)appId, appInfo, dlcName, ct,
            schemaJson, schemaIconDir, inventoryJson, controllerPresets);
        return new EmulatorResult(patched, skipped, targets.Count, null);
    }

    /// <summary>One steam_settings/ per DLL directory (Goldberg resolves config beside the dll).
    /// A pre-existing folder is never touched — it may be the user's own config, and SAC applies
    /// the same skip-if-exists rule. Generation failures never fail the apply.</summary>
    private void WriteSteamSettings(
        IEnumerable<string> dirs, uint appId, KeyValue? appInfo,
        Func<uint, string?>? dlcName, CancellationToken ct,
        string? schemaJson = null, string? schemaIconDir = null, string? inventoryJson = null,
        IReadOnlyDictionary<string, string>? controllerPresets = null)
    {
        var info = GoldbergSettingsWriter.TryExtract(appInfo);
        string language = GoldbergSettingsWriter.LanguageName();
        foreach (string dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            string settingsDir = Path.Combine(dir, "steam_settings");
            if (_fs.DirectoryExists(settingsDir)) continue;
            try
            {
                GoldbergSettingsWriter.Write(settingsDir, appId, info, language, dlcName, _fs);
                if (schemaJson is not null)
                    GoldbergSchemaFiles.Write(settingsDir, schemaJson, schemaIconDir, language, _fs);
                if (inventoryJson is not null)
                    GoldbergInventoryFiles.Write(settingsDir, inventoryJson, _fs);
                if (controllerPresets is not null)
                    GoldbergControllerConfig.Write(settingsDir, controllerPresets, _fs);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* settings are enrichment — the emu runs fine without them */ }
        }
    }

    /// <summary>Restore every <c>steam_api*.dll.bak</c> under the install dir. The steam_appid.txt
    /// markers are left in place — a stray text file is inert once the emu dll is gone, and we
    /// can't prove we were the ones who wrote it.</summary>
    public EmulatorResult Revert(long appId)
    {
        string? installDir = library.GetInstallDir(appId);
        if (installDir is null) return new EmulatorResult(0, 0, 0, "no-install");
        return RevertCore(installDir);
    }

    /// <summary>Test seam: restore .bak files under a caller-chosen folder.</summary>
    internal EmulatorResult RevertCore(string installDir)
    {
        string[] baks;
        try { baks = [.. _fs.EnumerateFiles(installDir, "steam_api*.dll.bak", recursive: true)]; }
        catch { return new EmulatorResult(0, 0, 0, "no-install"); }

        int restored = 0, skipped = 0;
        foreach (string bak in baks)
        {
            string live = bak[..^4]; // strip ".bak"
            try
            {
                if (_fs.FileExists(live)) _fs.DeleteFile(live);
                _fs.MoveFile(bak, live);
                restored++;
            }
            catch { skipped++; }
        }
        return new EmulatorResult(restored, skipped, baks.Length, null);
    }

    /// <summary>Every steam_api(64).dll under the install dir — nested engine folders included,
    /// since a game can ship the dll away from its exe. .bak files can't match the pattern.</summary>
    internal IReadOnlyList<string> FindTargets(string installDir)
    {
        try
        {
            return [.. _fs.EnumerateFiles(installDir, "steam_api*.dll", recursive: true)
                .Where(p => PayloadRelPath(Path.GetFileName(p)) is not null)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch { return []; }
    }

    /// <summary>Make sure the SAC bundle (and with it the Goldberg payload) is on disk. Null only
    /// when no usable payload exists — same fall-back-to-existing semantics as the tool itself.</summary>
    private async Task<string?> EnsurePayloadAsync(IProgress<double?>? progress, CancellationToken ct)
    {
        // SAC's ensure speaks DownloadProgress; relay byte fractions as 0..1 for the caller's bar.
        var sink = progress is null ? null : new ProgressRelay<DownloadProgress>(dp =>
            progress.Report(dp.TotalBytes is > 0 ? (double)dp.BytesRead / dp.TotalBytes.Value : null));
        string? exe = await sac.EnsureToolAsync(sink, ct: ct).ConfigureAwait(false);
        if (exe is null) return null;

        // The payload is the Goldberg tree, not the exe — verify at least one dll landed.
        string dir = SteamAutoCrackService.ToolDir;
        return _fs.FileExists(Path.Combine(dir, "Goldberg", "regular", "x64", "steam_api64.dll"))
            || _fs.FileExists(Path.Combine(dir, "Goldberg", "regular", "x86", "steam_api.dll"))
            ? dir : null;
    }
}
