using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// One-time safety backup of the Steam root before a managed mode ever writes to it, plus the
/// restore half of "revert to vanilla Steam" (port of upstream PR49 into the layered services).
/// </summary>
/// <remarks>
/// <para>The backup captures the PRE-modification state of the loader DLLs + opensteamtool.toml the
/// first time a mode install touches the Steam root, and is never overwritten afterwards, so it
/// always preserves the oldest observed state. If those files were already a mode install (not
/// vanilla), restoring returns the machine to that earlier state — which is exactly what a backup
/// means.</para>
/// <para>dwmapi.dll/xinput1_4.dll in the Steam root are NOT the Windows system DLLs — they are
/// proxy DLLs a mode places there (or files that were already present). Nothing outside the Steam
/// folder is ever touched.</para>
/// <para>Hashes (sha256) are recorded at backup time and re-verified at restore time: a corrupted
/// copy is deleted rather than propagated into the Steam root.</para>
/// </remarks>
public sealed class VanillaBackupService
{
    private const int ManifestVersion = 1;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Files worth backing up from the Steam root: only ones a mode install would
    /// overwrite or that describe its configuration. Never Steam's own files.</summary>
    public static readonly string[] RootFilesToBackup =
    [
        "dwmapi.dll",
        "xinput1_4.dll",
        "opensteamtool.toml",
    ];

    /// <summary>Mode payload files removed on revert when no backup entry covers them
    /// (they were placed by the mode, so deleting them IS the revert for pre-backup installs).</summary>
    public static readonly string[] ModePayloadFiles =
    [
        "dwmapi.dll",
        "xinput1_4.dll",
        "OpenSteamTool.dll",
        "cloud_redirect.dll",
        "opensteamtool.toml",
    ];

    private readonly SteamService _steam;
    private readonly IFileSystem _fs;
    private readonly IClock _clock;

    public VanillaBackupService(SteamService steam, IPlatformPaths? paths = null,
        IFileSystem? fs = null, IClock? clock = null)
    {
        _steam = steam;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
        Root = Path.Combine((paths ?? new PlatformPaths()).DataDir, "backups", "vanilla-steam");
    }

    /// <summary>Backup root — <c>DataDir\backups\vanilla-steam</c>, honoring LUATOOLS_DATA_DIR.</summary>
    public string Root { get; }

    private string ManifestPath => Path.Combine(Root, "manifest.json");

    /// <summary>True when a backup set exists on disk (manifest present with entries).</summary>
    public bool HasBackup => ReadManifest() is { Entries.Count: > 0 };

    /// <summary>Backup summary for the Mode page UI (exists + when + how many files).</summary>
    public VanillaBackupInfo GetInfo()
    {
        var manifest = ReadManifest();
        if (manifest is null || manifest.Entries.Count == 0)
            return new VanillaBackupInfo(false, null, 0);
        return new VanillaBackupInfo(true, manifest.CreatedAtUtc, manifest.Entries.Count);
    }

    /// <summary>
    /// Back up the Steam-root files we would touch — but ONLY once, and only what actually exists.
    /// Called before the first managed install writes to the root. Later installs keep the original
    /// backup so it always preserves the oldest observed state. A failed or empty backup never
    /// blocks the install — it is a safety net, not a gate. Returns true if a backup exists after
    /// this call (new or previous).
    /// </summary>
    public bool BackupIfNeeded()
    {
        if (HasBackup) return true; // one-time: never overwrite the original backup

        string? root = _steam.EffectivePath;
        if (root is null) return false;

        try
        {
            _fs.CreateDirectory(Root);
            var entries = new List<VanillaBackupEntry>();
            foreach (string file in RootFilesToBackup)
            {
                string src = Path.Combine(root, file);
                if (!_fs.FileExists(src)) continue;

                string dst = Path.Combine(Root, file);
                _fs.CopyFile(src, dst, overwrite: true);
                entries.Add(new VanillaBackupEntry(file, AssetHash.OfFile(dst)));
            }

            if (entries.Count == 0)
            {
                // Nothing to back up (fresh Steam, no loader DLLs yet). Don't leave an empty backup
                // dir masquerading as one — remove it so a later install can try again.
                try { _fs.DeleteDirectory(Root, recursive: true); } catch { /* best effort */ }
                return false;
            }

            WriteManifest(new VanillaBackupManifest(ManifestVersion, _clock.UtcNow, entries));
            return true;
        }
        catch
        {
            return false; // backup failure must never block the install
        }
    }

    /// <summary>
    /// Restore every backed-up file into the Steam root, verifying each backup copy against its
    /// recorded sha256 BEFORE it lands. A corrupted copy is deleted rather than propagated, and
    /// reported in <see cref="VanillaRestoreOutcome.HashMismatch"/> so the caller can surface it.
    /// </summary>
    public VanillaRestoreOutcome RestoreEntries(string steamRoot)
    {
        var restored = new List<string>();
        var failed = new List<string>();
        var hashMismatch = new List<string>();
        var manifest = ReadManifest();
        if (manifest is not null)
        {
            foreach (var entry in manifest.Entries)
            {
                string backupFile = Path.Combine(Root, entry.File);
                string dest = Path.Combine(steamRoot, entry.File);
                try
                {
                    if (!_fs.FileExists(backupFile))
                    {
                        failed.Add(entry.File);
                        continue;
                    }

                    string actualHash = AssetHash.OfFile(backupFile);
                    if (!actualHash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        // The backup copy itself is corrupted — never propagate it. Delete it so the
                        // mismatch can't silently re-apply on a later revert, and report loudly.
                        try { _fs.DeleteFile(backupFile); } catch { /* best effort */ }
                        hashMismatch.Add(entry.File);
                        continue;
                    }

                    _fs.CopyFile(backupFile, dest, overwrite: true);
                    restored.Add(entry.File);
                }
                catch
                {
                    failed.Add(entry.File);
                }
            }
        }
        return new VanillaRestoreOutcome(restored, failed, hashMismatch);
    }

    /// <summary>Names of the files covered by the backup — the revert uses this to know which
    /// payloads it must NOT delete (they were restored instead).</summary>
    public IReadOnlySet<string> BackedUpFileNames() =>
        ReadManifest() is { } m
            ? m.Entries.Select(e => e.File).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private VanillaBackupManifest? ReadManifest()
    {
        try
        {
            if (!_fs.FileExists(ManifestPath)) return null;
            return JsonSerializer.Deserialize<VanillaBackupManifest>(_fs.ReadAllText(ManifestPath), JsonOpts);
        }
        catch { return null; } // corrupt manifest = treat as no backup; never crash the flow
    }

    private void WriteManifest(VanillaBackupManifest manifest) =>
        _fs.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, JsonOpts));
}
