using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using System.Globalization;
namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Keeps every lua the app has ever installed for a game, so the user can switch between builds even
/// though Steam only ever reads ONE file per game (config\stplug-in\&lt;appid&gt;.lua).
///
/// <para>
/// Layout: files are content-addressed (the name IS the sha256 of the bytes):
/// <code>
/// %AppData%\LuaToolsGui\luavault\&lt;appid&gt;\index.json
/// %AppData%\LuaToolsGui\luavault\&lt;appid&gt;\&lt;sha256&gt;.lua
/// </code>
/// That gives dedupe for free, and makes <see cref="GetActiveHash"/> a pure function of what's on disk,
/// so it stays correct even when Steam, another tool, or the user overwrites the live file behind
/// our back. index.json holds only metadata; the bytes are always the source of truth.
/// </para>
/// </summary>
public class LuaVault : IVaultAdmin
{
    private static readonly string DefaultRoot = Path.Combine(Platform.AppData.Dir, "luavault");

    private readonly string _root;
    private readonly IClock _clock;
    private readonly IFileSystem _fs;
    private readonly Func<string?> _stPlugInDir;
    private readonly VaultIndexSigner _signer;

    public LuaVault(SteamService steam, IClock? clock = null, IFileSystem? fs = null)
        : this(() => steam.StPlugInDir, DefaultRoot, clock, fs) { }

    /// <summary>
    /// Test seam: point the vault at throwaway directories instead of %AppData% and the real Steam
    /// install. Worth having. This class rewrites the files Steam loads, so "it destroys your luas" is
    /// the failure mode, and that's not something to only find out by hand.
    /// </summary>
    public LuaVault(Func<string?> stPlugInDir, string root, IClock? clock = null, IFileSystem? fs = null)
    {
        _stPlugInDir = stPlugInDir;
        _root = root;
        _clock = clock ?? SystemClock.Instance;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _signer = new VaultIndexSigner(_fs, Path.Combine(root, "signing.key"), JsonOpts);
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Serializes index read-modify-write cycles. Installs can land on background threads while
    /// the Builds page reads on the UI thread.</summary>
    private readonly object _gate = new();

    /// <summary>Raised (with the appid) after any change to a game's variants, so the Builds page can
    /// refresh. May fire on a background thread. Handlers must marshal to the UI thread.</summary>
    public event EventHandler<AppIdEventArgs>? VaultChanged;

    private string AppDir(long appId) => Path.Combine(_root, appId.ToString(CultureInfo.InvariantCulture));
    private string IndexPath(long appId) => Path.Combine(AppDir(appId), "index.json");
    private string VariantPath(long appId, string hash) => Path.Combine(AppDir(appId), hash + ".lua");

    /// <summary>Steam's live copy for this game (config\stplug-in\&lt;appid&gt;.lua), or null if Steam
    /// isn't located.</summary>
    public string? LivePath(long appId) =>
        _stPlugInDir() is { } dir ? Path.Combine(dir, $"{appId}.lua") : null;

    // ── Reads ───────────────────────────────────────────────────────

    /// <summary>Every stored variant for a game, newest first. Empty when the game has no vault yet.</summary>
    public IReadOnlyList<LuaVariant> GetVariants(long appId)
    {
        lock (_gate) return LoadIndex(appId).Variants.OrderByDescending(v => v.CapturedAt).ToList();
    }

    /// <summary>
    /// The hash of the lua Steam is actually using right now, or null if there's no live file. Compare
    /// against <see cref="LuaVariant.Hash"/> to find the active variant. A hash matching NOTHING means
    /// the live file has changed since the last <see cref="SyncDefaultFromLive"/> (a fresh install, a
    /// hand edit, another tool), and that sync is what adopts those bytes as the Default.
    /// </summary>
    public string? GetActiveHash(long appId)
    {
        string? path = LivePath(appId);
        return path is not null && _fs.FileExists(path) ? HashFile(path) : null;
    }

    /// <summary>
    /// "Has this game been captured at all". Reads the index rather than probing for the directory:
    /// a folder can outlive its contents (or be half-written), and answering yes for an empty one kept
    /// deleted games alive on the Depots page.
    /// </summary>
    /// <remarks>
    /// This used to be a bare <c>Directory.Exists</c> because the game list called it per game on every
    /// filter pass. It no longer does — badges are computed once per load in <c>RefreshBadgesAsync</c>,
    /// off the UI thread, and its caller reads <see cref="GetVariants"/> (which parses the index) two
    /// lines later regardless.
    /// </remarks>
    public bool HasVariants(long appId) => HasStoredVariants(appId);

    /// <summary>At least one variant recorded in this app's index.</summary>
    private bool HasStoredVariants(long appId)
    {
        lock (_gate) return LoadIndex(appId).Variants.Count > 0;
    }

    /// <summary>The variant Steam is currently using, or null if there is none / it was edited externally.</summary>
    public LuaVariant? GetActiveVariant(long appId)
    {
        string? hash = GetActiveHash(appId);
        return hash is null ? null : GetVariants(appId).FirstOrDefault(v => string.Equals(v.Hash, hash));
    }

    /// <summary>
    /// Loose &lt;appid&gt;_&lt;buildid&gt;.lua files sitting directly in stplug-in. Steam only ever reads
    /// &lt;appid&gt;.lua, so these are INERT where they are. Dropping one in the folder does nothing until
    /// it's applied. Surfacing them lets the Builds page offer builds the user already has on disk.
    /// </summary>
    public IEnumerable<(long AppId, string BuildId, string Path)> EnumerateLooseBuildLuas()
    {
        string? dir = _stPlugInDir();
        if (dir is null || !_fs.DirectoryExists(dir)) yield break;

        foreach (string path in _fs.EnumerateFiles(dir, "*_*.lua"))
        {
            long? appId = LuaFileNames.AppIdFromFileName(path);
            string? buildId = LuaFileNames.BuildIdFromFileName(path);
            if (appId is { } id && buildId is not null) yield return (id, buildId, path);
        }
    }

    /// <summary>Store any loose build-named luas for this app as build variants (idempotent. The
    /// content-addressed capture no-ops once they're already in).</summary>
    public void AdoptLooseBuildLuas(long appId)
    {
        foreach (var (id, buildId, path) in EnumerateLooseBuildLuas())
            if (id == appId)
                Capture(appId, path, LuaVariantKind.Build, buildId);
    }

    /// <summary>
    /// Make a stored build live when the game has NO &lt;appid&gt;.lua at all, and return it.
    /// <para>
    /// Dropping &lt;appid&gt;_&lt;buildid&gt;.lua into stplug-in does nothing on its own. Steam only reads
    /// &lt;appid&gt;.lua, so a game in that state is loading nothing, and applying the build is plainly what
    /// putting the file there meant. Deliberately does NOTHING when a live lua already exists: silently
    /// swapping which version of a game the user runs is not a decision to make on their behalf.
    /// </para>
    /// </summary>
    public LuaVariant? ApplyBuildIfNothingLive(long appId)
    {
        if (GetActiveHash(appId) is not null) return null; // something is already live. Leave it alone

        var build = GetVariants(appId).FirstOrDefault(v => v.BuildId is not null); // newest first
        if (build is null) return null;

        return Apply(appId, build) ? build : null;
    }

    /// <summary>
    /// Appids that have at least one stored variant. A directory alone is not enough — an empty or
    /// half-written one reports nothing, rather than a game with no versions to offer.
    /// </summary>
    public IReadOnlyList<long> AppsWithVariants()
    {
        try
        {
            if (!_fs.DirectoryExists(_root)) return [];
            return _fs.EnumerateDirectories(_root)
                .Select(d => long.TryParse(Path.GetFileName(d), CultureInfo.InvariantCulture, out long id) ? id : 0)
                .Where(id => id > 0 && HasStoredVariants(id))
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>The stored lua's text (for the editor). Empty string if it's gone.</summary>
    public string ReadText(long appId, string hash)
    {
        try
        {
            string path = VariantPath(appId, hash);
            return _fs.FileExists(path) ? _fs.ReadAllText(path) : "";
        }
        catch { return ""; }
    }

    /// <summary>The live lua's text (for the editor). Empty string if there isn't one.</summary>
    public string ReadLiveText(long appId)
    {
        try
        {
            string? path = LivePath(appId);
            return path is not null && _fs.FileExists(path) ? _fs.ReadAllText(path) : "";
        }
        catch { return ""; }
    }

    // ── Writes ──────────────────────────────────────────────────────

    /// <summary>
    /// Store a lua file as a variant. <paramref name="luaPath"/> must be the ORIGINAL file (the staged
    /// download or extracted zip entry), NOT what ends up in stplug-in: an install with "Auto Update
    /// Apps" on comments every setManifestid out, and a build variant without its pins is worthless.
    /// Re-capturing identical bytes is a no-op that returns the existing variant (content-addressed).
    /// </summary>
    public LuaVariant? Capture(long appId, string luaPath, string kind, string? buildId = null, string? source = null)
    {
        try
        {
            if (!_fs.FileExists(luaPath)) return null;
            string hash = HashFile(luaPath);

            LuaVariant result;
            bool changed;

            lock (_gate)
            {
                var index = LoadIndex(appId);
                var existing = index.Variants.FirstOrDefault(v => string.Equals(v.Hash, hash));

                if (existing is not null)
                {
                    // Same bytes already stored. Backfill a build id if this capture knows one and the
                    // stored copy doesn't (e.g. it was first seen as the plain live file, then downloaded
                    // again under its <appid>_<buildid>.lua name).
                    changed = existing.BuildId is null && buildId is not null;
                    if (!changed) return existing;

                    result = existing with
                    {
                        BuildId = buildId,
                        Kind = LuaVariantKind.Build,
                        Source = existing.Source ?? source,
                    };
                    index.Variants[index.Variants.IndexOf(existing)] = result;
                }
                else
                {
                    _fs.CreateDirectory(AppDir(appId));
#pragma warning disable SCS0018 // luaPath is produced by the validated extraction boundary
                    _fs.CopyFile(luaPath, VariantPath(appId, hash), overwrite: true);
#pragma warning restore SCS0018
                    result = Describe(appId, luaPath, hash, kind, buildId, source, _clock.UtcNow);
                    index.Variants.Add(result);
                    changed = true;
                }

                SaveIndex(appId, index);
            }

            // Fired outside the lock: a handler that reads back (the Builds page does) must not be able
            // to re-enter the index mid-write.
            if (changed) VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
            return result;
        }
        catch
        {
            return null; // the vault is a convenience. A failure here must never break an install
        }
    }

    /// <summary>
    /// Point the Default SLOT at whatever Steam is running. Unlike builds and presets, of which there can
    /// be many, a game has exactly one Default: it's the working copy. The live lua when that lua isn't
    /// one of the saved ones.
    ///
    /// <para>Four branches, in order:</para>
    /// <list type="bullet">
    /// <item>no live file. Nothing to do.</item>
    /// <item>live matches a stored build/preset. THAT one is active; the Default keeps its own bytes so
    /// switching back to it still works.</item>
    /// <item>an in-place edit is pending (<see cref="GetEditBase"/>). The diverged bytes belong to the
    /// build being edited, not to the Default. Without this, editing a build would fold the edit into the
    /// Default and "Save to &lt;build&gt;" would have nothing left to write back to.</item>
    /// <item>otherwise the live bytes ARE the Default: the previous default's entry AND file are dropped
    /// and these take its place.</item>
    /// </list>
    ///
    /// <para>
    /// That last branch is destructive by design (the user's call): the Default follows stplug-in, so
    /// anything overwriting the live lua (this app, SteamTools, a hand edit) replaces it with no undo.
    /// Builds and presets are never touched, so saving a preset is how a lua is kept.
    /// </para>
    /// </summary>
    public void SyncDefaultFromLive(long appId)
    {
        if (SyncDefaultFromLiveCore(appId)) VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
    }

    /// <summary>
    /// <see cref="SyncDefaultFromLive"/> without the event, so <see cref="Apply"/> can capture the
    /// outgoing lua and swap in the new one as one operation that raises a single change.
    /// </summary>
    /// <returns>True when the index actually changed.</returns>
    private bool SyncDefaultFromLiveCore(long appId)
    {
        try
        {
            string? live = LivePath(appId);
            if (live is null || !_fs.FileExists(live)) return false;
            string liveHash = HashFile(live);

            lock (_gate)
            {
                var index = LoadIndex(appId);
                bool changed = CollapseDefaults(appId, index, liveHash);

                bool liveIsStored = index.Variants.Any(v => string.Equals(v.Hash, liveHash));
                bool editPending = index.EditBaseHash is not null;

                if (!liveIsStored && !editPending)
                {
                    foreach (var old in index.Variants
                                 .Where(v => string.Equals(v.Kind, LuaVariantKind.Default) && !string.Equals(v.Hash, liveHash))
                                 .ToList())
                    {
                        index.Variants.Remove(old);
                        DeleteVariantFile(appId, old.Hash);
                    }

                    _fs.CreateDirectory(AppDir(appId));
                    _fs.CopyFile(live, VariantPath(appId, liveHash), overwrite: true);
                    // Steam's copy is always <appid>.lua, so its name can't carry a build id. This is
                    // only ever "default", even when the bytes happen to be pinned.
                    index.Variants.Add(Describe(appId, live, liveHash, LuaVariantKind.Default, null, null, _clock.UtcNow));
                    changed = true;
                }

                if (changed) SaveIndex(appId, index);
                return changed;
            }
        }
        catch
        {
            return false; // the vault is a convenience, never break an install or a page load over it
        }
    }

    /// <summary>
    /// Reduce a game to a single Default, keeping the one Steam is running (else the newest). Migration
    /// for indexes written before the Default was a slot: every install of a plain lua used to APPEND
    /// another "default" row, so re-adding a game from a different generator left two identical-looking
    /// entries. Runs as part of the sync, so it heals on the next visit with no separate migration step.
    /// </summary>
    private bool CollapseDefaults(long appId, VaultIndex index, string? liveHash)
    {
        var defaults = index.Variants.Where(v => string.Equals(v.Kind, LuaVariantKind.Default)).ToList();
        if (defaults.Count <= 1) return false;

        var keep = defaults.FirstOrDefault(v => string.Equals(v.Hash, liveHash))
                   ?? defaults.OrderByDescending(v => v.CapturedAt).First();

        foreach (var v in defaults.Where(v => v != keep && !string.Equals(v.Hash, liveHash)))
        {
            index.Variants.Remove(v);
            DeleteVariantFile(appId, v.Hash);
        }
        return true;
    }

    private void DeleteVariantFile(long appId, string hash)
    {
        try { _fs.DeleteFile(VariantPath(appId, hash)); } catch { /* the index is what matters */ }
    }

    /// <summary>
    /// Make a stored variant the one Steam uses. Copies the bytes VERBATIM. Deliberately NOT through
    /// <see cref="LuaInstaller"/>, whose "Auto Update Apps" transform comments out setManifestid lines.
    /// Running that here would un-pin the very build the user just chose.
    /// </summary>
    public bool Apply(long appId, LuaVariant variant)
    {
        string? live = LivePath(appId);
        string source = VariantPath(appId, variant.Hash);
        if (live is null || !_fs.FileExists(source)) return false;

        // UX-001: verify before writing to live. The filename IS the sha256 of the bytes — a file
        // corrupted after capture (bit rot, hand edit) would otherwise be installed verbatim.
        // Groom quarantines these eventually; applying must not race ahead of it.
        if (!VerifyFileHash(source, variant.Hash)) return false;

        try
        {
            // Capture the outgoing lua FIRST. Switching builds overwrites the live file, and if what was
            // sitting there was an unsaved working copy this is its only chance to be kept. "the Builds
            // page probably refreshed and synced already" is not a guarantee to hang a destructive
            // overwrite on. Core variant so the whole swap raises one VaultChanged, not two.
            SyncDefaultFromLiveCore(appId);

            _fs.CreateDirectory(Path.GetDirectoryName(live)!);
            _fs.CopyFile(source, live, overwrite: true);
            StampNow(live, _clock.Now);
            SetEditBase(appId, null); // live matches a stored variant again, no pending edit
            VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Write text to Steam's live lua (the editor's Save). Does not touch the vault.</summary>
    public bool WriteLive(long appId, string text)
    {
        string? live = LivePath(appId);
        if (live is null) return false;
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(live)!);
            // REL-005: the DLL polls this file while the game runs — never expose a partial write.
            AtomicFileWriter.ReplaceAllText(live, text);
            StampNow(live, _clock.Now);
            VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Store edited text as a new named preset (the editor's "Save as preset"). Goes through a temp file
    /// so it shares <see cref="Capture"/>'s hashing/dedupe/describe path instead of duplicating it.
    /// </summary>
    public LuaVariant? SaveText(long appId, string text, string? label)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"luavault_{Guid.NewGuid():N}.lua");
        try
        {
            _fs.WriteAllText(tmp, text);
            var variant = Capture(appId, tmp, LuaVariantKind.Preset);
            if (variant is null) return null;

            SetEditBase(appId, null); // the edit now has a home of its own
            if (!string.IsNullOrWhiteSpace(label))
            {
                Rename(appId, variant.Hash, label);
                return variant with { Label = label };
            }
            return variant;
        }
        catch { return null; }
        finally { try { _fs.DeleteFile(tmp); } catch { /* best effort */ } }
    }

    // ── In-place editing ────────────────────────────────────────────

    /// <summary>The variant an in-place <see cref="UpdateVariant"/> would overwrite, or null if the live
    /// lua isn't a pending edit of anything.</summary>
    public string? GetEditBase(long appId)
    {
        lock (_gate) return LoadIndex(appId).EditBaseHash;
    }

    /// <summary>
    /// Remember which variant the live lua is being edited from. Call this BEFORE the first write that
    /// makes it diverge. Once it has, the base is no longer derivable from the bytes.
    /// </summary>
    public void SetEditBase(long appId, string? hash)
    {
        lock (_gate)
        {
            var index = LoadIndex(appId);
            if (string.Equals(index.EditBaseHash, hash)) return;
            index.EditBaseHash = hash;
            SaveIndex(appId, index);
        }
    }

    /// <summary>
    /// Overwrite an existing variant with new text, KEEPING its identity. Label, kind and build id all
    /// travel across. The stored file is content-addressed, so its name changes with its bytes: this
    /// writes the new file, repoints the index entry, and drops the old one. That's why "save to the
    /// build I'm on" isn't a plain file write.
    /// </summary>
    public LuaVariant? UpdateVariant(long appId, string oldHash, string text)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"luavault_{Guid.NewGuid():N}.lua");
        try
        {
            _fs.WriteAllText(tmp, text);
            string newHash = HashFile(tmp);

            LuaVariant result;
            lock (_gate)
            {
                var index = LoadIndex(appId);
                int i = index.Variants.FindIndex(v => string.Equals(v.Hash, oldHash));
                if (i < 0) return null; // the base is gone (deleted?). Caller falls back to a new preset

                var old = index.Variants[i];

                // The edited bytes already exist under another entry. Keep that one rather than creating
                // a duplicate, and retire the entry we were editing.
                int existing = index.Variants.FindIndex(v => string.Equals(v.Hash, newHash));
                if (existing >= 0 && existing != i)
                {
                    index.Variants.RemoveAt(i);
                    result = index.Variants.First(v => string.Equals(v.Hash, newHash));
                }
                else
                {
                    _fs.CreateDirectory(AppDir(appId));
                    _fs.CopyFile(tmp, VariantPath(appId, newHash), overwrite: true);

                    // Re-describe from the new bytes (depot/DLC counts and pins change with an edit), then
                    // put the original identity back on top.
                    var described = Describe(appId, tmp, newHash, old.Kind, old.BuildId, old.Source, _clock.UtcNow);
                    result = described with { Label = old.Label, CapturedAt = old.CapturedAt };
                    index.Variants[i] = result;
                }

                index.EditBaseHash = null; // live now matches a stored variant again
                SaveIndex(appId, index);

                if (!string.Equals(newHash, oldHash)) DeleteVariantFile(appId, oldHash);
            }

            VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
            return result;
        }
        catch { return null; }
        finally { try { _fs.DeleteFile(tmp); } catch { /* best effort */ } }
    }

    /// <summary>Set (or clear, with null) a variant's user-chosen name. Never touches the file or build id.</summary>
    public void Rename(long appId, string hash, string? label)
    {
        lock (_gate)
        {
            var index = LoadIndex(appId);
            int i = index.Variants.FindIndex(v => string.Equals(v.Hash, hash));
            if (i < 0) return;
            index.Variants[i] = index.Variants[i] with
            {
                Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim()
            };
            SaveIndex(appId, index);
        }
        VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
    }

    /// <summary>Forget a variant (index entry + file). Refuses to delete the one Steam is currently
    /// using. That would leave the live lua orphaned with no way back.</summary>
    public bool Delete(long appId, string hash)
    {
        if (string.Equals(GetActiveHash(appId), hash)) return false;

        lock (_gate)
        {
            var index = LoadIndex(appId);
            if (index.Variants.RemoveAll(v => string.Equals(v.Hash, hash)) == 0) return false;
            SaveIndex(appId, index);
        }
        DeleteVariantFile(appId, hash);
        VaultChanged?.Invoke(this, new AppIdEventArgs(appId));
        return true;
    }

    // ── Helpers ─────────────────────────────────────────────────────

    /// <summary>Read the lua to fill in the metadata the Builds page shows without re-parsing every file.</summary>
    private static LuaVariant Describe(
        long appId, string luaPath, string hash, string kind, string? buildId, string? source,
        DateTimeOffset capturedAt)
    {
        var lua = LuaFileParser.Parse(luaPath, appId);
        var pins = lua?.ActivePins.ToDictionary(p => p.Key.ToString(CultureInfo.InvariantCulture), p => p.Value, StringComparer.Ordinal)
                   ?? new Dictionary<string, string>(StringComparer.Ordinal);

        return new LuaVariant(
            Hash: hash,
            Kind: buildId is not null ? LuaVariantKind.Build : kind,
            BuildId: buildId,
            Label: null,
            CapturedAt: capturedAt.UtcDateTime,
            Source: source,
            ManifestIds: pins,
            DepotCount: lua?.DepotCount ?? 0,
            DlcCount: lua?.DlcCount ?? 0);
    }

    public string HashFile(string path)
    {
#pragma warning disable SCS0018 // read-only hashing helper: callers own path validation
        using var stream = _fs.OpenRead(path);
#pragma warning restore SCS0018
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Stamp a file's timestamps to now, so Manage's "Added" date reflects the switch. Mirrors
    /// <see cref="LuaInstaller"/>'s own StampNow (File.Copy carries the source's timestamps).</summary>
    private void StampNow(string path, DateTimeOffset now)
    {
        try
        {
            _fs.SetCreationTime(path, now.LocalDateTime);
            _fs.SetLastWriteTime(path, now.LocalDateTime);
        }
        catch { /* cosmetic */ }
    }

    /// <summary>ARCH-005: appIds whose index.json declares a schemaVersion newer than we know.
    /// LoadIndex returns empty and SaveIndex refuses — a newer app's fields are never clobbered.</summary>
    private readonly HashSet<long> _rejectedIndexApps = [];

    private VaultIndex LoadIndex(long appId)
    {
        try
        {
            string path = IndexPath(appId);
            if (_fs.FileExists(path))
            {
                string raw = _fs.ReadAllText(path);
                // ARCH-005: peek at the declared schema before trusting the shape.
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty(nameof(VaultIndex.SchemaVersion), out var sv) &&
                        sv.ValueKind == JsonValueKind.Number &&
                        sv.GetInt32() > VaultIndex.CurrentSchemaVersion)
                    {
                        _rejectedIndexApps.Add(appId);
                        return new VaultIndex { AppId = appId };
                    }
                }
                catch (JsonException) { /* malformed: the normal read/bak path below handles it */ }

                if (JsonSerializer.Deserialize<VaultIndex>(raw, JsonOpts) is { } loaded &&
                    SignatureOk(loaded))
                    return loaded;
            }

            // Present but unreadable → fall back to the .bak rather than starting empty, which a later
            // save would then make permanent.
            string bak = path + ".bak";
            if (_fs.FileExists(bak) &&
                JsonSerializer.Deserialize<VaultIndex>(_fs.ReadAllText(bak), JsonOpts) is { } fromBak &&
                SignatureOk(fromBak))
                return fromBak;
        }
        catch { /* fall through to a fresh index */ }
        return new VaultIndex { AppId = appId };
    }

    /// <summary>RES-004/UX-001: a bad signature means the index was tampered with or torn — don't
    /// trust its variant list (a reinstall would follow it). Unsigned files are accepted: they
    /// predate signing and get signed on their next save. Verify failures also fall through to
    /// the .bak path in <see cref="LoadIndex"/>, which is itself signature-checked.</summary>
    private bool SignatureOk(VaultIndex index)
    {
        try { return _signer.Verify(index); }
        catch { return false; } // a key we can't load must not silently trust the index
    }

    // ── CACHE-002: bounded size + grooming ──────────────────────────
    //
    // What "over the limit" may touch, in order: orphan files (on disk but in no index),
    // corrupt entries (bytes whose sha256 doesn't match the filename — quarantined as
    // *.corrupt and dropped from the index), then LRU eviction of variants that are NOT
    // live, NOT manifest-pinned and NOT user presets (presets are user data — the vault
    // never auto-deletes them; if that's still over the cap the stats say so).

    /// <summary>Everything the storage row needs to show: totals plus what Groom could free.</summary>
    /// <remarks>The record lives in <c>Domain.Lua</c> — <see cref="IVaultAdmin"/> is the port.</remarks>

    /// <summary>Size/orphan/corruption accounting. Hashes every stored file — lua payloads are
    /// small, so verifying integrity here is cheap and it is the periodic check CACHE-002 asks
    /// for. Pure read; <see cref="Groom"/> does the deleting.</summary>
    public VaultStats CollectStats(CancellationToken cancellationToken = default)
    {
        long total = 0, orphan = 0, corrupt = 0, evictable = 0;
        int files = 0, orphanFiles = 0, corruptFiles = 0, evictableN = 0;
        try
        {
            if (!_fs.DirectoryExists(_root)) return new(0, 0, 0, 0, 0, 0, 0, 0);
            foreach (string dir in _fs.EnumerateDirectories(_root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!long.TryParse(Path.GetFileName(dir), CultureInfo.InvariantCulture, out long appId)) continue;
                var variants = LoadIndex(appId).Variants;
                var known = variants.Select(v => v.Hash).ToHashSet(StringComparer.Ordinal);
                string? active = GetActiveHash(appId);
                foreach (string f in _fs.EnumerateFiles(dir, "*.lua"))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    long len = _fs.GetFileLength(f);
                    total += len;
                    files++;
                    string hash = Path.GetFileNameWithoutExtension(f);
                    if (!known.Contains(hash)) { orphan += len; orphanFiles++; continue; }
                    if (!VerifyFileHash(f, hash)) { corrupt += len; corruptFiles++; continue; }
                    var variant = variants.FirstOrDefault(v => string.Equals(v.Hash, hash));
                    if (variant is { IsPinned: false } && !string.Equals(variant.Kind, LuaVariantKind.Preset)
                        && !string.Equals(hash, active)) { evictable += len; evictableN++; }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* stats are best-effort */ }
        return new(total, files, orphan, orphanFiles, corrupt, corruptFiles, evictable, evictableN);
    }

    /// <summary>
    /// Bound the vault to <paramref name="maxBytes"/>: delete orphans, quarantine corrupt files,
    /// then evict the least-recently-captured eligible variants until under the cap. Never removes
    /// the active variant, manifest-pinned builds or presets. Cancelable between files.
    /// </summary>
    public VaultGroomResult Groom(long maxBytes, CancellationToken cancellationToken = default)
    {
        var stats = new GroomStats();
        if (!_fs.DirectoryExists(_root)) return new(0, 0, 0, 0);
        var groomStart = _clock.UtcNow.UtcDateTime; // quarantine stamps distinguish this run's .corrupt files

        GroomOrphansAndCorrupt(stats, cancellationToken);

        // .corrupt files quarantined by EARLIER grooms are fair game to delete outright now.
        stats.Freed += _fs.EnumerateFiles(_root, "*.corrupt", recursive: true)
            .Where(f => _fs.GetLastWriteTimeUtc(f) < groomStart)
            .Sum(SafeDelete);

        // Phase 3: LRU eviction, oldest first, until under the cap. The cap is measured on the
        // same basis as CollectStats.TotalBytes — *.lua payloads only, not index.json.
        EvictLeastRecent(maxBytes, stats, cancellationToken);

        return new(stats.Orphans, stats.Corrupt, stats.Evicted, stats.Freed);
    }

    /// <summary>Running totals for one <see cref="Groom"/> pass, shared across its phases.</summary>
    private sealed class GroomStats
    {
        public int Orphans { get; set; }
        public int Corrupt { get; set; }
        public int Evicted { get; set; }
        public long Freed { get; set; }
    }

    /// <summary>Phase 1+2: orphans deleted, corrupt entries quarantined + de-indexed, per app dir.</summary>
    private void GroomOrphansAndCorrupt(GroomStats stats, CancellationToken ct)
    {
        foreach (string dir in _fs.EnumerateDirectories(_root))
        {
            ct.ThrowIfCancellationRequested();
            if (!long.TryParse(Path.GetFileName(dir), CultureInfo.InvariantCulture, out long appId)) continue;

            lock (_gate)
            {
                var index = LoadIndex(appId);
                var known = index.Variants.Select(v => v.Hash).ToHashSet(StringComparer.Ordinal);
                bool indexDirty = false;

                foreach (string f in _fs.EnumerateFiles(dir, "*.lua"))
                {
                    ct.ThrowIfCancellationRequested();
                    string hash = Path.GetFileNameWithoutExtension(f);
                    long len = _fs.GetFileLength(f);
                    if (!known.Contains(hash))
                    {
                        stats.Freed += SafeDelete(f);
                        stats.Orphans++;
                    }
                    else if (!VerifyFileHash(f, hash))
                    {
                        try
                        {
                            _fs.MoveFile(f, f + ".corrupt", overwrite: true);
                            // Stamp "quarantined at" so the sweep below only removes .corrupt
                            // files from EARLIER runs — this run's stay for inspection.
                            _fs.SetLastWriteTimeUtc(f + ".corrupt", _clock.UtcNow.UtcDateTime);
                        }
                        catch { SafeDelete(f); }
                        stats.Corrupt++;
                        stats.Freed += len; // the file no longer counts as usable vault space
                        if (index.Variants.RemoveAll(v => string.Equals(v.Hash, hash)) > 0) indexDirty = true;
                    }
                }
                if (indexDirty) SaveIndex(appId, index);
            }
        }
    }

    /// <summary>Phase 3: evict the least-recently-captured eligible variants until under the cap.</summary>
    private void EvictLeastRecent(long maxBytes, GroomStats stats, CancellationToken ct)
    {
        long total = DirBytes(_root, "*.lua");
        if (total <= maxBytes) return;

        foreach (string dir in _fs.EnumerateDirectories(_root))
        {
            ct.ThrowIfCancellationRequested();
            if (total <= maxBytes) break;
            if (!long.TryParse(Path.GetFileName(dir), CultureInfo.InvariantCulture, out long appId)) continue;

            lock (_gate)
            {
                var index = LoadIndex(appId);
                string? active = GetActiveHash(appId);
                bool dirty = false;
                foreach (var v in index.Variants
                             .Where(v => !v.IsPinned && !string.Equals(v.Kind, LuaVariantKind.Preset) && !string.Equals(v.Hash, active))
                             .OrderBy(v => v.CapturedAt).ToList())
                {
                    if (total <= maxBytes) break;
                    string path = VariantPath(appId, v.Hash);
                    long len = _fs.FileExists(path) ? _fs.GetFileLength(path) : 0;
                    index.Variants.Remove(v);
                    stats.Freed += SafeDelete(path);
                    total -= len;
                    stats.Evicted++;
                    dirty = true;
                }
                if (dirty) SaveIndex(appId, index);
            }
        }
    }

    private bool VerifyFileHash(string path, string expectedHash)
    {
        try { return string.Equals(HashFile(path), expectedHash, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private long SafeDelete(string path)
    {
        try
        {
            long len = _fs.GetFileLength(path);
            _fs.DeleteFile(path);
            return len;
        }
        catch { return 0; }
    }

    private long DirBytes(string root, string pattern = "*")
    {
        try
        {
            return _fs.EnumerateFiles(root, pattern, recursive: true)
                .Sum(f => _fs.GetFileLength(f));
        }
        catch { return 0; }
    }

    /// <summary>
    /// Atomic write (tmp → move) with a .bak of the last good file, same as
    /// <see cref="SettingsService"/>. A torn index.json would orphan every stored build for that game,
    /// so this is worth more than a plain WriteAllText.
    /// </summary>
    private void SaveIndex(long appId, VaultIndex index)
    {
        // ARCH-005: a newer-schema index stays untouched — losing unknown fields is worse
        // than this older build running with stale metadata.
        if (_rejectedIndexApps.Contains(appId)) return;
        // LT-LOCK-002: a viewer may read the vault but never rewrite the owner's index —
        // a skipped index is honest (the in-memory variant just isn't persisted).
        if (Platform.ReadOnlySession.Enabled) return;

        index.AppId = appId;
        index.Revision++;
        try { _signer.Sign(index); } catch { /* unsigned save beats no save — see VaultIndexSigner */ }
        string path = IndexPath(appId);
        string tmp = path + ".tmp";

        _fs.CreateDirectory(AppDir(appId));
        _fs.WriteAllText(tmp, JsonSerializer.Serialize(index, JsonOpts));
        try { if (_fs.FileExists(path)) _fs.CopyFile(path, path + ".bak", overwrite: true); } catch { /* best effort */ }
        _fs.MoveFile(tmp, path, overwrite: true);
    }
}
