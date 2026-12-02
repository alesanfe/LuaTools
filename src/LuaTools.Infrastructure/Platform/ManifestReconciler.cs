using System.Globalization;
using System.IO;
using System.Text.Json;
using LuaTools.Domain.AppInfo;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Logging;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// LT-ACF-004: notice when Steam changes appmanifests behind our back. Each scan parses every
/// manifest across every library and diffs it against the snapshot persisted from the last
/// scan — Added/Removed/BuildUpdated/InstallDirMoved/DepotsChanged/StateChanged.
/// </summary>
/// <remarks>
/// The first scan establishes the baseline and reports nothing: telling the user "128 apps were
/// added" the day the app first runs is noise, not signal. A corrupt manifest is logged and
/// skipped — never allowed to poison the snapshot (it keeps its previous entry, so a healed
/// file doesn't show up as Removed+Added noise either).
/// </remarks>
public sealed class ManifestReconciler(
    SteamLibraryService libraries,
    IFileSystem? fs = null,
    IAtomicFileWriter? atomic = null,
    string? storePath = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IAtomicFileWriter _atomic = atomic ?? new AtomicFileWriter();
    private readonly string _storePath = storePath
        ?? AppData.Combine("manifest-watch.json");

    private sealed record SnapshotEntry(
        string? Name, long? BuildId, string? InstallDir,
        long? StateFlags, string? Depots);
    private sealed record Store(int Version, Dictionary<long, SnapshotEntry> Apps);

    /// <summary>Scan every manifest, diff against the last snapshot, persist the new one.</summary>
    public async Task<IReadOnlyList<ExternalManifestChange>> ScanAsync(CancellationToken ct = default)
    {
        var previous = await LoadAsync(ct).ConfigureAwait(false);
        var observed = new Dictionary<long, SnapshotEntry>();
        var changes = new List<ExternalManifestChange>();

        foreach ((long appId, string acfPath, string _) in libraries.EnumerateManifests())
        {
            ct.ThrowIfCancellationRequested();
            SnapshotEntry? entry = ReadManifest(acfPath, appId);
            if (entry is null)
            {
                // The file EXISTS but won't parse (Steam is likely mid-rewrite). Carry the
                // baseline entry forward — an unparsable manifest is not an uninstall.
                if (previous?.Apps.TryGetValue(appId, out var kept) == true)
                    observed[appId] = kept;
                continue;
            }
            observed[appId] = entry;
        }

        if (previous is not null)
        {
            foreach ((long appId, var now) in observed)
            {
                if (!previous.Apps.TryGetValue(appId, out var before))
                {
                    changes.Add(new(ManifestChangeKind.Added, appId, now.Name, null, now.Name));
                    continue;
                }
                Compare(changes, appId, now, before);
            }
            foreach ((long appId, var before) in previous.Apps)
            {
                if (!observed.ContainsKey(appId))
                    changes.Add(new(ManifestChangeKind.Removed, appId, before.Name,
                        before.InstallDir, null));
            }
        }

        await SaveAsync(new Store(1, observed), ct).ConfigureAwait(false);
        return changes;
    }

    private static void Compare(List<ExternalManifestChange> changes,
        long appId, SnapshotEntry now, SnapshotEntry before)
    {
        if (now.BuildId != before.BuildId)
            changes.Add(new(ManifestChangeKind.BuildUpdated, appId, now.Name,
                before.BuildId?.ToString(CultureInfo.InvariantCulture),
                now.BuildId?.ToString(CultureInfo.InvariantCulture)));
        if (!string.Equals(now.InstallDir, before.InstallDir, StringComparison.Ordinal))
            changes.Add(new(ManifestChangeKind.InstallDirMoved, appId, now.Name,
                before.InstallDir, now.InstallDir));
        if (!string.Equals(now.Depots, before.Depots, StringComparison.Ordinal))
            changes.Add(new(ManifestChangeKind.DepotsChanged, appId, now.Name,
                before.Depots, now.Depots));
        if (now.StateFlags != before.StateFlags)
            changes.Add(new(ManifestChangeKind.StateChanged, appId, now.Name,
                before.StateFlags?.ToString(CultureInfo.InvariantCulture),
                now.StateFlags?.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Parse one manifest into the snapshot shape; null = unreadable/corrupt (skip).</summary>
    private SnapshotEntry? ReadManifest(string acfPath, long appId)
    {
        try
        {
            var m = SteamAppManifest.Parse(_fs.ReadAllText(acfPath));
            if (m.AppId is null) return null;
            return new SnapshotEntry(m.Name, m.BuildId, m.InstallDir, m.StateFlags, DepotSummary(m));
        }
        catch (Exception ex)
        {
            PluginLog.Log($"ManifestReconciler skipped '{acfPath}' (appid {appId}): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>"depotId=gid;depotId=gid" sorted — the depots diff boils down to a string compare.</summary>
    private static string DepotSummary(SteamAppManifest m) =>
        m.InstalledDepots is not { } depots
            ? ""
            : string.Join(";", depots.Items
                    .Where(e => e.IsTable)
                    .Select(e => $"{e.Name}={e.Table!.GetText("manifest") ?? "?"}")
                    .OrderBy(s => s, StringComparer.Ordinal));

    private async Task<Store?> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!_fs.FileExists(_storePath)) return null;
            return JsonSerializer.Deserialize<Store>(
                await _fs.ReadAllTextAsync(_storePath, ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // A corrupt snapshot means no baseline — report everything next scan rather than
            // trusting a half-read file.
            PluginLog.Log($"ManifestReconciler snapshot unreadable, rebasing: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private async Task SaveAsync(Store store, CancellationToken ct)
    {
        // LT-LOCK-002: a viewer's scan must not move the owner's baseline.
        if (ReadOnlySession.Enabled) return;
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            await _atomic.WriteTextAsync(_storePath,
                JsonSerializer.Serialize(store), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PluginLog.Log($"ManifestReconciler could not persist snapshot: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
