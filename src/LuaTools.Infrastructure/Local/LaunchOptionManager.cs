using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Local;

/// <summary>
/// Per-game launch-option profiles, stored in <c>DataDir\launch-profiles.json</c>. The app doesn't
/// write Steam's localconfig.vdf — instead it builds the exact option string the user pastes into
/// the game's launch-options field, with validation, named profiles, env vars and history.
/// </summary>
public sealed class LaunchOptionManager(IPlatformPaths? paths = null, IFileSystem? fs = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly string _path = Path.Combine(
        (paths ?? new PlatformPaths()).DataDir, "launch-profiles.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>Profiles for one game, oldest → newest.</summary>
    public IReadOnlyList<LaunchProfile> List(long appId)
    {
        var store = Load();
        return store.TryGetValue(appId, out var list) ? list : [];
    }

    /// <summary>Validate and store a profile (replacing any with the same name). Returns the error
    /// or null on success. Validation: non-empty name, options ≤ 1024 chars, no control chars.</summary>
    public string? Save(long appId, LaunchProfile profile)
    {
        var error = Validate(profile);
        if (error is not null) return error;
        var store = Load();
        if (!store.TryGetValue(appId, out var list))
            store[appId] = list = new List<LaunchProfile>();
        list.RemoveAll(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        profile.CreatedUtc = DateTime.UtcNow;
        list.Add(profile);
        Persist(store);
        return null;
    }

    /// <summary>Delete a named profile. False = it didn't exist.</summary>
    public bool Delete(long appId, string name)
    {
        var store = Load();
        if (!store.TryGetValue(appId, out var list)) return false;
        var removed = list.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) Persist(store);
        return removed > 0;
    }

    /// <summary>The exact string for Steam's launch-options field: env vars render as
    /// <c>+name value</c> pairs first (Steam's own syntax), then the options verbatim.</summary>
    public static string BuildOptionString(LaunchProfile p)
    {
        var parts = new List<string>(p.EnvVars.Count + 1);
        foreach (var (k, v) in p.EnvVars)
            if (k.Length > 0) parts.Add($"+{k} {v}");
        if (p.Options.Length > 0) parts.Add(p.Options.Trim());
        return string.Join(' ', parts);
    }

    /// <summary>Static validation — returns an error string or null.</summary>
    public static string? Validate(LaunchProfile p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) return "profile name is required";
        if (p.Name.Length > 64) return "profile name too long";
        if (p.Options.Length > 1024) return "options too long";
        if (p.Options.Any(c => c < ' ' && c != '\t')) return "options contain control characters";
        foreach (var (k, _) in p.EnvVars)
            if (k.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.')))
                return $"invalid env var name '{k}'";
        return null;
    }

    private Dictionary<long, List<LaunchProfile>> Load()
    {
        if (!_fs.FileExists(_path)) return new Dictionary<long, List<LaunchProfile>>();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<long, List<LaunchProfile>>>(
                _fs.ReadAllText(_path)) ?? new Dictionary<long, List<LaunchProfile>>();
        }
        catch { return new Dictionary<long, List<LaunchProfile>>(); }
    }

    private void Persist(Dictionary<long, List<LaunchProfile>> store)
    {
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(_path)!);
            _fs.WriteAllText(_path, JsonSerializer.Serialize(store, JsonOpts));
        }
        catch { /* persistence is best-effort */ }
    }
}
