using System.IO;
using System.Text.Json;
using LuaTools.Domain.AppInfo;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Persists launch-option edits so they survive Steam rewriting appinfo.vdf.
///
/// <para>
/// Steam regenerates appinfo from PICS on login, app updates and store browsing. It rewrote the file
/// twice during development. A one-shot edit therefore silently disappears. This keeps the desired
/// state plus a pre-edit snapshot in our own file — the same pattern launch-option tools use — and
/// re-applies when the live appinfo no longer matches.
/// </para>
/// </summary>
public class LaunchOptionEditStore
{
    private static readonly string Dir =
        Path.Combine(Platform.AppData.Dir);
    private static readonly string FilePath = Path.Combine(Dir, "launchoptionedits.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly object _gate = new();
    private Dictionary<int, LaunchOptionEdit> _edits = [];

    private readonly string _path;
    private readonly IClock _clock;
    private readonly IFileSystem _fs;

    public LaunchOptionEditStore() : this(FilePath) { }

    /// <summary>Test seam: point the store at a throwaway file (and a frozen clock).</summary>
    internal LaunchOptionEditStore(string path, IClock? clock = null, IFileSystem? fs = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _path = path;
        Load();
    }

    public bool IsEmpty { get { lock (_gate) return _edits.Count == 0; } }

    public IReadOnlyList<LaunchOptionEdit> GetAll() { lock (_gate) return _edits.Values.ToList(); }

    public LaunchOptionEdit? Get(int appId)
    {
        lock (_gate) return _edits.GetValueOrDefault(appId);
    }

    /// <summary>Record an edit. The snapshot is only captured the FIRST time a game is modified.
    /// Re-saving must not overwrite the original with our own previous edit.</summary>
    public void Save(int appId, uint changeNumber, IReadOnlyList<LaunchOption> current,
                     IReadOnlyList<LaunchOption> desired)
    {
        lock (_gate)
        {
            if (!_edits.TryGetValue(appId, out var edit))
            {
                edit = new LaunchOptionEdit
                {
                    AppId = appId,
                    ChangeNumber = changeNumber,
                    Original = current.Select(o => o.Clone()).ToList(),
                };
                _edits[appId] = edit;
            }

            edit.Desired = desired.Select(o => o.Clone()).ToList();
            edit.SavedAt = _clock.UtcNow.UtcDateTime;
            Persist();
        }
    }

    /// <summary>Forget a game's edit (used after restoring it).</summary>
    public void Remove(int appId)
    {
        lock (_gate)
        {
            if (_edits.Remove(appId)) Persist();
        }
    }

    /// <summary>
    /// Re-base a stored snapshot when Steam has updated the app since it was taken. SteamEdit's trick.
    /// Without this, "restore original" would write back launch entries from a version of the game that
    /// no longer exists.
    /// </summary>
    public bool Rebase(int appId, uint currentChangeNumber, IReadOnlyList<LaunchOption> currentOriginal)
    {
        lock (_gate)
        {
            if (!_edits.TryGetValue(appId, out var edit) || edit.ChangeNumber == currentChangeNumber)
                return false;

            edit.ChangeNumber = currentChangeNumber;
            edit.Original = currentOriginal.Select(o => o.Clone()).ToList();
            Persist();
            return true;
        }
    }

    // ── persistence ─────────────────────────────────────────────────

    private void Load()
    {
        try
        {
            if (!_fs.FileExists(_path)) return;
            var loaded = JsonSerializer.Deserialize<List<LaunchOptionEdit>>(_fs.ReadAllText(_path), JsonOpts);
            if (loaded is not null) _edits = loaded.ToDictionary(m => m.AppId);
        }
        catch
        {
            // Present but unreadable → keep the file for manual recovery rather than starting empty and
            // overwriting it on the next save.
            try { _fs.MoveFile(_path, _path + ".corrupt", overwrite: true); } catch { /* best effort */ }
            _edits = [];
        }
    }

    /// <summary>Atomic write (tmp → move) with a .bak, same as SettingsService. A torn file here loses
    /// every recorded edit AND the snapshots needed to undo them.</summary>
    private void Persist()
    {
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (_edits.Count == 0)
            {
                if (_fs.FileExists(_path)) _fs.DeleteFile(_path);
                return;
            }

            string tmp = _path + ".tmp";
            _fs.WriteAllText(tmp, JsonSerializer.Serialize(_edits.Values.ToList(), JsonOpts));
            try { if (_fs.FileExists(_path)) _fs.CopyFile(_path, _path + ".bak", overwrite: true); }
            catch { /* best effort */ }
            _fs.MoveFile(tmp, _path, overwrite: true);
        }
        catch
        {
            // Losing the record is bad but must never take the app down mid-edit.
        }
    }

    /// <summary>True when two entry lists differ in any field we manage. Used to detect that Steam has
    /// overwritten our edits.</summary>
    public static bool Differs(IReadOnlyList<LaunchOption> a, IReadOnlyList<LaunchOption> b)
    {
        if (a.Count != b.Count) return true;
        for (int i = 0; i < a.Count; i++)
        {
            var (x, y) = (a[i], b[i]);
            if (!string.Equals(x.Index, y.Index) || !string.Equals(x.Executable, y.Executable) || !string.Equals(x.Arguments, y.Arguments)
                || !string.Equals(x.WorkingDir, y.WorkingDir) || !string.Equals(x.Description, y.Description) || !string.Equals(x.Type, y.Type)
                || !string.Equals(x.OsList, y.OsList) || !string.Equals(x.OsArch, y.OsArch)
                || !string.Equals(x.BetaKey, y.BetaKey) || !string.Equals(x.OwnsDlc, y.OwnsDlc))
                return true;
        }
        return false;
    }
}
