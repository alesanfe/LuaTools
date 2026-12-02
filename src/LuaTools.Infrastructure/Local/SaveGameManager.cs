using System.Globalization;
using System.IO;
using System.IO.Compression;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Local;

/// <summary>
/// Save-game discovery + zipped backups with rotation, fully local. Sources for locations:
/// PCGamingWiki paths (passed in by the caller as <c>{{P|var}}</c> template paths) plus the
/// conventional folders saves live in (Saved Games, Documents\My Games, AppData). Backups land in
/// <c>DataDir\backups\{appid}\</c> and are pruned to a retention schedule of
/// 5 recent / 5 daily / 4 weekly / 6 monthly copies.
/// </summary>
public sealed class SaveGameManager(IPlatformPaths? paths = null, IFileSystem? fs = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly string _backupRoot = Path.Combine(
        (paths ?? new PlatformPaths()).DataDir, "backups");

    /// <summary>Existing save folders for a game. <paramref name="pcgwPaths"/> are wiki template
    /// paths (<c>{{p|appdata}}\foo</c>, <c>%APPDATA%\foo</c>) — env vars and PCGW placeholders are
    /// expanded; anything that doesn't resolve to a real directory is skipped.</summary>
    public IReadOnlyList<SaveLocation> Discover(string gameName, IEnumerable<string>? pcgwPaths = null)
    {
        var found = new List<SaveLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in pcgwPaths ?? [])
        {
            var expanded = ExpandPcgwPath(raw);
            if (expanded is not null && _fs.DirectoryExists(expanded) && seen.Add(expanded))
                found.Add(new SaveLocation(expanded, "pcgw"));
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var name = gameName.Trim();
        var candidates = new (string Dir, string Source)[]
        {
            (Path.Combine(home, "Saved Games", name), "convention"),
            (Path.Combine(docs, "My Games", name), "convention"),
            (Path.Combine(docs, name), "convention"),
            (Path.Combine(appData, name), "convention"),
            (Path.Combine(localAppData, name), "convention"),
        };
        foreach (var (dir, source) in candidates)
            if (_fs.DirectoryExists(dir) && seen.Add(dir))
                found.Add(new SaveLocation(dir, source));
        return found;
    }

    /// <summary>PCGW wikitext path → filesystem path. Handles {{p|appdata}}, {{p|userprofile}},
    /// {{p|localappdata}}, {{p|documents}}, {{p|game}} and %ENV% spellings; {{p|game}} resolves
    /// against the install dir the caller substitutes in beforehand. Null = unresolvable.</summary>
    internal static string? ExpandPcgwPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string p = raw.Trim();

        p = System.Text.RegularExpressions.Regex.Replace(p, @"\{\{[pP]\|(?<env>[^}|]+)\}\}",
            m => EnvFor(m.Groups["env"].Value) ?? m.Value,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.ExplicitCapture,
            TimeSpan.FromSeconds(2));
        if (p.Contains("{{")) return null; // a placeholder we don't know → not a real path
        p = Environment.ExpandEnvironmentVariables(p);
        return Path.IsPathRooted(p) ? p : null;
    }

    private static string? EnvFor(string token) => token.Trim().ToLowerInvariant() switch
    {
        "appdata" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "localappdata" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "userprofile" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "documents" or "mydocuments" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "public" => Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
        _ => null,
    };

    /// <summary>Zip a save folder into the backup root and prune per the retention schedule.
    /// Returns the backup record (or null if the folder vanished).</summary>
    public Task<SaveBackup?> BackupAsync(long appId, string saveDir, CancellationToken ct = default)
    {
        if (!_fs.DirectoryExists(saveDir)) return Task.FromResult<SaveBackup?>(null);
        var dir = Path.Combine(_backupRoot, appId.ToString(CultureInfo.InvariantCulture));
        _fs.CreateDirectory(dir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var zip = Path.Combine(dir, $"saves-{stamp}.zip");

        return Task.Run<SaveBackup?>(() =>
        {
            ZipFile.CreateFromDirectory(saveDir, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
            var backup = new SaveBackup
            {
                AppId = appId,
                Path = zip,
                CreatedUtc = DateTime.UtcNow,
                SizeBytes = _fs.GetFileLength(zip),
            };
            Prune(dir);
            return backup;
        }, ct);
    }

    /// <summary>Restore a backup zip into a folder via the shared safe extractor — same
    /// containment, limits and staged-commit guarantees as every other archive install.
    /// Entries that fail validation are skipped (restore is best-effort per file).</summary>
    public Task<int> RestoreAsync(string backupZip, string targetDir, CancellationToken ct = default)
    {
        if (!_fs.FileExists(backupZip)) return Task.FromResult(0);
        return Task.Run(() =>
        {
            int restored = 0;
            using var reader = ArchiveReader.Open(backupZip);
            foreach (var entry in reader.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory || entry.LinkTarget is not null) continue;
                if (SafeExtractor.ResolveEntryPath(targetDir, entry.Path) is not { } dest) continue;
                try
                {
                    _fs.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var dst = _fs.CreateFile(dest);
                    ArchiveEntryIO.CopyBounded(entry, dst, ArchiveEntryIO.DefaultMaxEntryBytes, ct);
                    restored++;
                }
                catch { /* per-entry best effort — one bad member doesn't sink the restore */ }
            }
            return restored;
        }, ct);
    }

    /// <summary>All backups for a game, newest first.</summary>
    public IReadOnlyList<SaveBackup> ListBackups(long appId)
    {
        var dir = Path.Combine(_backupRoot, appId.ToString(CultureInfo.InvariantCulture));
        if (!_fs.DirectoryExists(dir)) return [];
        return _fs.EnumerateFiles(dir, "saves-*.zip")
            .Select(p => new SaveBackup
            {
                AppId = appId,
                Path = p,
                CreatedUtc = _fs.GetLastWriteTimeUtc(p),
                SizeBytes = _fs.GetFileLength(p),
            })
            .OrderByDescending(b => b.CreatedUtc).ToList();
    }

    /// <summary>Retention: 5 most recent + first-of-day ×5 + first-of-week ×4 + first-of-month ×6.
    /// Pure function on timestamped zip names — testable without IO.</summary>
    internal static IReadOnlyList<string> PruneList(IReadOnlyList<(string Path, DateTime Time)> backups)
    {
        var sorted = backups.OrderByDescending(b => b.Time).ToList();
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in sorted.Take(5)) keep.Add(b.Path);
        var days = new HashSet<string>(StringComparer.Ordinal);
        var weeks = new HashSet<int>();
        var months = new HashSet<string>(StringComparer.Ordinal);
        int keptDays = 0, keptWeeks = 0, keptMonths = 0;
        foreach (var b in sorted.Skip(5))
        {
            var t = b.Time;
            if (keptDays < 5 && days.Add(t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
            { keep.Add(b.Path); keptDays++; continue; }
            if (keptWeeks < 4 && weeks.Add(ISOWeek.GetWeekOfYear(t) + (t.Year * 100)))
            { keep.Add(b.Path); keptWeeks++; continue; }
            if (keptMonths < 6 && months.Add(t.ToString("yyyy-MM", CultureInfo.InvariantCulture)))
            { keep.Add(b.Path); keptMonths++; }
        }
        return sorted.Where(b => !keep.Contains(b.Path)).Select(b => b.Path).ToList();
    }

    private void Prune(string backupDir)
    {
        try
        {
            var backups = _fs.EnumerateFiles(backupDir, "saves-*.zip")
                .Select(p => (Path: p, Time: _fs.GetLastWriteTimeUtc(p))).ToList();
            foreach (var old in PruneList(backups))
                try { _fs.DeleteFile(old); } catch { /* a prune failure keeps the extra copy */ }
        }
        catch { /* retention is best-effort */ }
    }
}
