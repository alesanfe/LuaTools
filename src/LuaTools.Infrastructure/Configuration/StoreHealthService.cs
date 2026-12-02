using System.IO;
using System.Text.Json;
using LuaTools.Domain.Health;
using LuaTools.Infrastructure.Logging;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Time;

namespace LuaTools.Infrastructure.Configuration;

/// <summary>
/// LT-DATA-002/003: a single audit+repair pass over every versioned JSON store the app owns.
/// Stores each version themselves (schemaVersion envelope), but until now nothing LOOKED:
/// a truncated write made the owning service load-as-empty with no trace. Audit reports
/// Missing/Ok/LegacyFormat/TooNew/Corrupt per file; Repair quarantines Corrupt files to
/// <c>&lt;file&gt;.corrupt-&lt;ts&gt;</c> so the owner starts clean instead of silently
/// forgetting the user's data — the quarantine copy preserves it for inspection.
/// </summary>
public sealed class StoreHealthService(IFileSystem? fs = null, IClock? clock = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly IClock _clock = clock ?? SystemClock.Instance;

    /// <summary>Every store the app currently persists, under the (possibly isolated) data root.</summary>
    public static IReadOnlyList<StoreProbe> DefaultProbes() =>
    [
        new("download-queue", Path.Combine(AppData.Dir, "queue.json"), int.MaxValue),
        new("settings", Path.Combine(AppData.Dir, "settings.json"), int.MaxValue),
        new("manifest-watch", AppData.Combine("manifest-watch.json"), 1),
        new("vault-index", AppData.Combine("luavault", "index.json"), int.MaxValue),
    ];

    /// <summary>Audit one probe (single file or every glob match).</summary>
    public IReadOnlyList<StoreHealthReport> Audit(StoreProbe probe)
    {
        if (probe.Glob is { } glob)
        {
            var reports = new List<StoreHealthReport>();
            try
            {
                if (!_fs.DirectoryExists(probe.Path)) return reports;
                foreach (string file in _fs.EnumerateFiles(probe.Path, glob))
                    reports.Add(Check(probe, file));
            }
            catch (Exception ex)
            {
                PluginLog.Log($"StoreHealth audit of '{probe.Path}' failed: {ex.GetType().Name}: {ex.Message}");
            }
            return reports;
        }
        return [Check(probe, probe.Path)];
    }

    public IReadOnlyList<StoreHealthReport> AuditAll(IEnumerable<StoreProbe>? probes = null) =>
        (probes ?? DefaultProbes()).SelectMany(Audit).ToList();

    /// <summary>One file's verdict. Read errors report as Corrupt — a file we can't read IS
    /// the repair case.</summary>
    private StoreHealthReport Check(StoreProbe probe, string path)
    {
        if (!_fs.FileExists(path))
            return new(probe.Name, path, StoreHealthStatus.Missing, null, null);
        try
        {
            using var doc = JsonDocument.Parse(_fs.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(probe.Name, path, StoreHealthStatus.Corrupt, null,
                    $"root is {root.ValueKind}, expected object");

            if (!root.TryGetProperty("schemaVersion", out var sv)
                || sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out int schema))
                return new(probe.Name, path, StoreHealthStatus.LegacyFormat, null,
                    "no schemaVersion — owner migrates on save");

            if (schema > probe.MaxVersion)
                return new(probe.Name, path, StoreHealthStatus.TooNew, schema,
                    $"schema {schema} > supported {probe.MaxVersion} — update the app");

            return new(probe.Name, path, StoreHealthStatus.Ok, schema, null);
        }
        catch (JsonException ex)
        {
            return new(probe.Name, path, StoreHealthStatus.Corrupt, null, ex.Message);
        }
        catch (Exception ex)
        {
            return new(probe.Name, path, StoreHealthStatus.Corrupt, null,
                $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Move every Corrupt file aside. Returns the quarantine paths. The owner's next
    /// load then behaves as a fresh store — with the user's bytes preserved for forensics.</summary>
    public IReadOnlyList<string> Repair(IEnumerable<StoreHealthReport> reports)
    {
        // LT-LOCK-002: a viewer audits but never quarantines — the owner repairs its own files.
        if (Platform.ReadOnlySession.Enabled) return [];
        var moved = new List<string>();
        foreach (string path in reports.Where(r => r.Reparable).Select(r => r.Path))
        {
            try
            {
                string quarantine = $"{path}.corrupt-{_clock.UtcNow:yyyyMMddHHmmss}";
                _fs.MoveFile(path, quarantine, overwrite: false);
                moved.Add(quarantine);
            }
            catch (Exception ex)
            {
                PluginLog.Log($"StoreHealth could not quarantine '{path}': {ex.GetType().Name}: {ex.Message}");
            }
        }
        return moved;
    }
}
