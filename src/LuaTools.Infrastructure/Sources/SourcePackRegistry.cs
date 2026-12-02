using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// Reads manifest sources from <c>&lt;DataDir&gt;\sources\*.json</c>.
/// </summary>
/// <remarks>
/// <para>The sources this app can fetch from are otherwise fixed at build time, so following one to a
/// fresher mirror — or adding a community repo at all — means cutting a release. A pack file moves that
/// to editing a line of JSON.</para>
///
/// <para>A pack is <b>data only</b>. There is deliberately no way for one to supply code, a binary or a
/// fetch routine of its own: it names one of the shapes the app already knows how to consume, and the
/// app does the fetching. Installing a pack from a stranger cannot execute anything.</para>
///
/// <para>Nothing here may stop the app from starting. Every stage is wrapped, a bad file is recorded
/// against its own name and the loop moves on.</para>
/// </remarks>
public sealed class SourcePackRegistry : IPackCatalog
{
    /// <summary>Highest pack schema this build understands.</summary>
    private const int SupportedSchema = 1;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly IFileSystem _fs;

    /// <summary>The folder packs are read from — <c>DataDir\sources</c>, so it honours LUATOOLS_DATA_DIR
    /// like every other app-owned root.</summary>
    public string Root { get; }

    public SourcePackRegistry(IPlatformPaths? paths = null, IFileSystem? fs = null)
        : this(Path.Combine((paths ?? new PlatformPaths()).DataDir, "sources"), fs) { }

    /// <summary>Test seam: packs under a caller-chosen folder.</summary>
    internal SourcePackRegistry(string root, IFileSystem? fs = null)
    {
        _fs = fs ?? PhysicalFileSystem.Instance;
        Root = root;
    }

    private readonly List<LoadedPack> _packs = [];
    private List<PackSource> _sources = [];

    /// <summary>File names of user packs the user switched off in Settings. The built-in pack
    /// has no file and can never land here — it is always on.</summary>
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public IReadOnlyList<LoadedPack> Packs => _packs;

    /// <summary>Sources contributed by the packs that loaded AND aren't switched off — every
    /// consumer (picker, depot chain, fetch) sees this enabled set. The full declared set stays
    /// visible per pack in <see cref="Packs"/> so Settings can render the toggles.</summary>
    public IReadOnlyList<PackSource> Sources => _sources;

    /// <summary>Marker <see cref="LoadedPack.FileName"/> of the embedded pack — the one pack
    /// Settings may not switch off.</summary>
    internal const string BuiltinPackFileName = "(built-in)";

    /// <summary>Where the per-pack off-switches live: a subfolder the <c>*.json</c> pack glob
    /// never descends into, so the state file can't be mistaken for a pack.</summary>
    private string DisabledPath => Path.Combine(Root, "_state", "disabled.json");

    /// <summary>True when the user switched this pack file off in Settings.</summary>
    public bool IsDisabled(string packFileName) => _disabled.Contains(packFileName);

    /// <summary>Switch a pack file on/off and persist the choice — write-through, so a toggle
    /// survives restarts and pack reloads. Names not currently on disk are kept: a pack re-added
    /// later under the same file name stays off, which is what the user asked for. The built-in
    /// pack is refused — there is no file to delete, so there is nothing to switch off.</summary>
    public void SetDisabled(string packFileName, bool disabled)
    {
        if (string.IsNullOrWhiteSpace(packFileName)
            || string.Equals(packFileName, BuiltinPackFileName, StringComparison.OrdinalIgnoreCase))
            return;
        if (!disabled) _disabled.Remove(packFileName);
        else _disabled.Add(packFileName);
        PersistDisabled();
        // Rebuild the enabled view in place — consumers hold no stale list, and a toggle takes
        // effect on the very next fetch without waiting for a folder re-read.
        _sources = EnabledSources();
    }

    private List<PackSource> EnabledSources() =>
        _packs.Where(p => !IsDisabled(p.FileName)).SelectMany(p => p.Sources).ToList();

    private void LoadDisabled()
    {
        _disabled.Clear();
        try
        {
            if (!_fs.FileExists(DisabledPath)) return;
            using var doc = JsonDocument.Parse(_fs.ReadAllText(DisabledPath));
            if (doc.RootElement.TryGetProperty("disabled", out var list)
                && list.ValueKind == JsonValueKind.Array)
                for (int i = 0; i < list.GetArrayLength(); i++)
                    if (list[i].ValueKind == JsonValueKind.String
                        && list[i].GetString() is { Length: > 0 } name)
                        _disabled.Add(name);
        }
        catch { /* a corrupt state file just means "everything on" — never blocks the app */ }
    }

    private void PersistDisabled()
    {
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(DisabledPath)!);
            var names = _disabled.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            _fs.WriteAllText(DisabledPath,
                JsonSerializer.Serialize(new { disabled = names }));
        }
        catch { /* persistence is best-effort — the toggle still applies this session */ }
    }

    /// <summary>
    /// Built-in pack: the ManifestHub-family mirrors. Three GitHub repos share one layout — a
    /// branch per appid holding <c>{appid}.lua</c> (with depot keys + manifestids embedded) and
    /// <c>{depot}_{manifest}.manifest</c> binaries — so raw.githubusercontent serves both with no
    /// account and no quota; jsDelivr mirrors each url. The Internet Archive's
    /// <c>manifest-hub-repo</c> item carries the same lua/key.vdf/json tree inside
    /// <c>branches.zip</c> (served via the <c>…/branches.zip/branches/{appid}/…</c> inner-path
    /// syntax — verified live) but NOT the .manifest binaries, so it contributes a luaFile row
    /// only, last in order: a different failure domain from GitHub, tried only when the repos
    /// don't answer. Expressed as data (not code) so it loads through the same vetting path as
    /// user packs: https-only, token rules, name collisions.
    /// </summary>
    private const string BuiltinPackJson = """
    {
      "schema": 1,
      "name": "SteamTools Hub mirrors",
      "author": "built-in",
      "description": "ManifestHub-family GitHub repos (branch-per-appid): lua with embedded depot keys + depot .manifest binaries. raw.githubusercontent with a jsDelivr mirror each.",
      "sources": [
        { "name": "steamtoolsapp-lua", "displayName": "SteamToolsApp (lua)", "kind": "luaFile",
          "url": "https://raw.githubusercontent.com/steamtoolsapp/ManifestHub/{appid}/{appid}.lua",
          "mirrors": ["https://cdn.jsdelivr.net/gh/steamtoolsapp/ManifestHub@{appid}/{appid}.lua"] },
        { "name": "steamtoolsapp-depot", "displayName": "SteamToolsApp (depot)", "kind": "depotManifest",
          "url": "https://raw.githubusercontent.com/steamtoolsapp/ManifestHub/{appid}/{depotid}_{manifestid}.manifest",
          "mirrors": ["https://cdn.jsdelivr.net/gh/steamtoolsapp/ManifestHub@{appid}/{depotid}_{manifestid}.manifest"] },
        { "name": "manifesthub3-lua", "displayName": "ManifestHub3 (lua)", "kind": "luaFile",
          "url": "https://raw.githubusercontent.com/steamtools-games/ManifestHub3/{appid}/{appid}.lua",
          "mirrors": ["https://cdn.jsdelivr.net/gh/steamtools-games/ManifestHub3@{appid}/{appid}.lua"] },
        { "name": "manifesthub3-depot", "displayName": "ManifestHub3 (depot)", "kind": "depotManifest",
          "url": "https://raw.githubusercontent.com/steamtools-games/ManifestHub3/{appid}/{depotid}_{manifestid}.manifest",
          "mirrors": ["https://cdn.jsdelivr.net/gh/steamtools-games/ManifestHub3@{appid}/{depotid}_{manifestid}.manifest"] },
        { "name": "manifesthub2-lua", "displayName": "ManifestHub2 (lua)", "kind": "luaFile",
          "url": "https://raw.githubusercontent.com/SSMG64/ManifestHub2/{appid}/{appid}.lua",
          "mirrors": ["https://cdn.jsdelivr.net/gh/SSMG64/ManifestHub2@{appid}/{appid}.lua"] },
        { "name": "manifesthub2-depot", "displayName": "ManifestHub2 (depot)", "kind": "depotManifest",
          "url": "https://raw.githubusercontent.com/SSMG64/ManifestHub2/{appid}/{depotid}_{manifestid}.manifest",
          "mirrors": ["https://cdn.jsdelivr.net/gh/SSMG64/ManifestHub2@{appid}/{depotid}_{manifestid}.manifest"] },
        { "name": "manifesthub-archive-lua", "displayName": "ManifestHub archive (lua)", "kind": "luaFile",
          "url": "https://archive.org/download/manifest-hub-repo/branches.zip/branches/{appid}/{appid}.lua" }
      ]
    }
    """;

    /// <inheritdoc/>
    public void Reload(IReadOnlyCollection<string> reservedNames)
    {
        _packs.Clear();
        _sources = [];
        LoadDisabled();

        var taken = new HashSet<string>(reservedNames, StringComparer.OrdinalIgnoreCase);
        LoadBuiltin(taken);

        List<string> files;
        try
        {
            files = !_fs.DirectoryExists(Root) ? []
                : _fs.EnumerateFiles(Root, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { files = []; }

        foreach (string file in files)
        {
            string shown = Path.GetFileName(file);
            SourcePack? pack;
            try { pack = JsonSerializer.Deserialize<SourcePack>(_fs.ReadAllText(file), JsonOpts); }
            catch (Exception ex)
            {
                _packs.Add(new LoadedPack { FileName = shown, DisplayName = shown, Error = ex.Message });
                continue;
            }

            if (pack is null)
            {
                _packs.Add(new LoadedPack { FileName = shown, DisplayName = shown, Error = "the file is empty" });
                continue;
            }

            var loaded = new LoadedPack
            {
                FileName = shown,
                DisplayName = string.IsNullOrWhiteSpace(pack.Name) ? shown : pack.Name,
                Author = pack.Author,
                Description = pack.Description,
            };
            _packs.Add(loaded);

            if (pack.Schema > SupportedSchema)
            {
                loaded.Error = $"needs a newer LuaTools (schema {pack.Schema}, this build reads {SupportedSchema})";
                continue;
            }

            foreach (var e in pack.Sources) Vet(loaded, e, taken);
        }

        _sources = EnabledSources();
    }

    /// <summary>Load the embedded pack first so its names enter <paramref name="taken"/> before
    /// any user file is read — a user pack can't shadow a built-in, the same refusal that
    /// protects app-owned names.</summary>
    private void LoadBuiltin(HashSet<string> taken)
    {
        try
        {
            var builtin = JsonSerializer.Deserialize<SourcePack>(BuiltinPackJson, JsonOpts);
            if (builtin is null) return;
            var loaded = new LoadedPack
            {
                FileName = BuiltinPackFileName,
                DisplayName = string.IsNullOrWhiteSpace(builtin.Name) ? "built-in" : builtin.Name,
                Author = builtin.Author,
                Description = builtin.Description,
            };
            _packs.Add(loaded);
            foreach (var e in builtin.Sources) Vet(loaded, e, taken);
        }
        catch { /* a broken embedded pack is a build bug, not a runtime condition */ }
    }

    /// <summary>Adds one declared source, or records why it was skipped. Never throws.</summary>
    private static void Vet(LoadedPack pack, SourceEntry e, HashSet<string> taken)
    {
        void Skip(string why) => pack.Error = pack.Error is null ? why : $"{pack.Error}; {why}";

        if (string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Url))
        { Skip("a source is missing its name or url"); return; }

        if (!Enum.TryParse<SourceKind>(e.Kind, ignoreCase: true, out var kind))
        { Skip($"\"{e.Name}\" has an unknown kind \"{e.Kind}\""); return; }

        // Everything a pack fetches goes over TLS. A source anyone can add is not the place to accept
        // plaintext: the file it returns is installed into Steam.
        if (!IsHttps(e.Url) || e.Mirrors.Any(u => !IsHttps(u)))
        { Skip($"\"{e.Name}\" must use https"); return; }

        if (kind is SourceKind.DepotManifest)
        {
            if (!e.Url.Contains("{depotid}", StringComparison.OrdinalIgnoreCase)
                || !e.Url.Contains("{manifestid}", StringComparison.OrdinalIgnoreCase))
            { Skip($"\"{e.Name}\" needs {{depotid}} and {{manifestid}} in its url"); return; }
        }
        else if (!e.Url.Contains("{appid}", StringComparison.OrdinalIgnoreCase))
        { Skip($"\"{e.Name}\" has no {{appid}} in its url"); return; }

        if (!taken.Add(e.Name))
        { Skip($"\"{e.Name}\" is a name the app already uses"); return; }

        if (!TryVetAuth(e.Auth, out PackAuth? auth, out string? authError))
        { Skip($"\"{e.Name}\": {authError}"); return; }

        pack.Sources.Add(new PackSource(
            e.Name,
            string.IsNullOrWhiteSpace(e.DisplayName) ? e.Name : e.DisplayName,
            kind,
            e.Url,
            e.Mirrors.Where(IsHttps).ToArray(),
            e.Badge,
            auth));
    }

    /// <summary>A keyed source must name exactly one delivery (header XOR query parameter) and a
    /// secret slot, and the names must be plain HTTP token characters — a header or parameter name
    /// carrying whitespace or control chars would corrupt the request line.</summary>
    private static bool TryVetAuth(AuthEntry? e, out PackAuth? auth, out string? error)
    {
        auth = null; error = null;
        if (e is null) return true;

        bool hasHeader = !string.IsNullOrWhiteSpace(e.Header);
        bool hasQuery = !string.IsNullOrWhiteSpace(e.Query);
        if (hasHeader == hasQuery)
        { error = "auth needs exactly one of \"header\" or \"query\""; return false; }

        string? delivery = hasHeader ? e.Header : e.Query;
        if (delivery!.Any(c => c is (>= '\0' and < '!') or > '~'))
        { error = "auth header/query name has invalid characters"; return false; }

        if (string.IsNullOrWhiteSpace(e.Key))
        { error = "auth names no secret slot (\"key\")"; return false; }

        auth = new PackAuth(hasHeader ? delivery : null, hasQuery ? delivery : null, e.Key.Trim());
        return true;
    }

    private static bool IsHttps(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}
