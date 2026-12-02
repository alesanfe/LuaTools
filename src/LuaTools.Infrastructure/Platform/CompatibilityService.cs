using System.IO;
using System.Text.Json;
using LuaTools.Domain.Compat;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// PORT-003: evaluates <c>compatibility.json</c> against the live host. Incompatible combinations
/// are detected before operating; each finding carries a recommended fix. The matrix file ships
/// next to the exe and is versioned with the release — a matrix with a newer schema is ignored in
/// favour of the compiled-in defaults rather than failing weirdly.
/// </summary>
public sealed class CompatibilityService
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>Built-in floor used when the shipped matrix is missing/unreadable/too new.</summary>
    public static readonly CompatibilityMatrix Defaults = new(
        SchemaVersion: 1,
        MinWindowsBuild: 17763,          // Windows 10 1809 — lowest Windows .NET 8 desktop supports
        RequiredArch: "x64",
        DotNetMajor: 8,
        MinFreeDiskBytes: 512L * 1024 * 1024,
        BstMinVersion: null);

    private readonly SteamService _steam;
    private readonly IFileSystem _fs;

    public CompatibilityService(SteamService steam, IFileSystem? fs = null)
    {
        _steam = steam;
        _fs = fs ?? PhysicalFileSystem.Instance;
    }

    /// <summary>Read <c>compatibility.json</c> from next to the executable; safe fallbacks.</summary>
    public static CompatibilityMatrix LoadMatrix(string? path = null, IFileSystem? fs = null)
    {
        try
        {
            fs ??= PhysicalFileSystem.Instance;
            string file = path ?? Path.Combine(AppContext.BaseDirectory, "compatibility.json");
            if (!fs.FileExists(file)) return Defaults;
            using var doc = JsonDocument.Parse(fs.ReadAllText(file));
            var root = doc.RootElement;

            int schema = root.TryGetProperty("schemaVersion", out var sv) && sv.ValueKind == JsonValueKind.Number
                ? sv.GetInt32() : 0;
            // Newer schema → the matrix was written by a newer app; don't guess at its semantics.
            if (schema > SupportedSchemaVersion) return Defaults;

            return new CompatibilityMatrix(
                schema,
                root.TryGetProperty("minWindowsBuild", out var wb) ? wb.GetInt32() : Defaults.MinWindowsBuild,
                root.TryGetProperty("requiredArch", out var ra) ? ra.GetString() ?? Defaults.RequiredArch : Defaults.RequiredArch,
                root.TryGetProperty("dotNetMajor", out var dn) ? dn.GetInt32() : Defaults.DotNetMajor,
                root.TryGetProperty("minFreeDiskBytes", out var fd) ? fd.GetInt64() : Defaults.MinFreeDiskBytes,
                root.TryGetProperty("bstMinVersion", out var bv) && bv.ValueKind == JsonValueKind.String
                    ? bv.GetString() : null);
        }
        catch { return Defaults; }
    }

    /// <summary>Snapshot the real host.</summary>
    public CompatEnvironment Probe()
    {
        long? free = null;
        try { free = new DriveInfo(AppContext.BaseDirectory).AvailableFreeSpace; } catch { /* probe is best-effort — free space stays null */ }

        string? bst = null;
        try
        {
            bst = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name is "BetterSteamTools" or "OpenSteamTools")
                ?.GetName().Version?.ToString();
        }
        catch { /* BetterSteamTools may not be loaded — version stays null */ }

        string appVer = "unknown";
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            appVer = System.Diagnostics.FileVersionInfo.GetVersionInfo(asm.Location).ProductVersion
                     ?? asm.GetName().Version?.ToString() ?? "unknown";
        }
        catch { /* version probe is best-effort — falls back to "unknown" */ }

        return new CompatEnvironment(
            Environment.OSVersion.Version.Build,
            Environment.Is64BitOperatingSystem ? "x64" : "x86",
            Environment.Version.Major,
            _steam.IsValid,
            free, bst, appVer);
    }

    /// <summary>Matrix × environment → findings. Empty list = fully compatible.</summary>
    public static IReadOnlyList<CompatFinding> Evaluate(CompatEnvironment env, CompatibilityMatrix m)
    {
        var findings = new List<CompatFinding>();

        if (env.OsBuild < m.MinWindowsBuild)
            findings.Add(CompatFinding.Of(CompatSeverity.Blocking, "os", env.OsBuild, m.MinWindowsBuild));

        if (!string.Equals(env.Arch, m.RequiredArch, StringComparison.OrdinalIgnoreCase))
            findings.Add(CompatFinding.Of(CompatSeverity.Blocking, "arch", env.Arch, m.RequiredArch));

        if (env.DotNetRuntimeMajor != m.DotNetMajor)
            findings.Add(CompatFinding.Of(CompatSeverity.Blocking, "runtime", env.DotNetRuntimeMajor, m.DotNetMajor));

        if (!env.SteamInstalled)
            // Warning, not blocking: vault management, file inspection and diagnostics all
            // work without Steam (RES-004 degraded mode), but the core unlock flows don't.
            findings.Add(CompatFinding.Of(CompatSeverity.Warning, "steam"));

        if (env.FreeDiskBytes is { } b && b < m.MinFreeDiskBytes)
            findings.Add(CompatFinding.Of(CompatSeverity.Warning, "disk", b / (1024 * 1024)));

        // Only applies when the matrix pins a minimum AND a DLL version is actually known —
        // a not-yet-loaded DLL is not a violation, it just can't be compared.
        if (m.BstMinVersion is { } min &&
            env.BstVersion is { } have &&
            Version.TryParse(min, out var minV) && Version.TryParse(have, out var haveV) &&
            haveV < minV)
        {
            findings.Add(CompatFinding.Of(CompatSeverity.Blocking, "dll", have, min));
        }

        return findings;
    }

    /// <summary>Preflight used at startup: probe the host against the shipped matrix.</summary>
    public IReadOnlyList<CompatFinding> Preflight() => Evaluate(Probe(), LoadMatrix(fs: _fs));
}
