using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Local;

/// <summary>
/// Local file-integrity snapshots and diffs — nothing leaves the machine. A snapshot records
/// {relative path → size + SHA-256 + mtime} per file under an install dir, persisted to
/// <c>DataDir\integrity\{appid}.json</c>. Diffing answers "what changed since" — after an update,
/// a file drop, a fix apply or a restore.
/// </summary>
public sealed class LocalIntegrityService(IPlatformPaths? paths = null, IFileSystem? fs = null)
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;
    private readonly string _root = Path.Combine((paths ?? new PlatformPaths()).DataDir, "integrity");

    private sealed class FileMeta
    {
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public long MtimeUtc { get; set; }
    }

    private sealed class Snapshot
    {
        public long AppId { get; set; }
        public DateTime CreatedUtc { get; set; }
        public Dictionary<string, FileMeta> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Hash every file under the install dir and persist the snapshot. Returns the file
    /// count captured.</summary>
    public Task<int> SnapshotAsync(long appId, string installDir, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var snap = new Snapshot { AppId = appId, CreatedUtc = DateTime.UtcNow };
            foreach (var file in _fs.EnumerateFiles(installDir, "*", recursive: true))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(installDir, file).Replace('\\', '/');
                try
                {
                    snap.Files[rel] = new FileMeta
                    {
                        Size = _fs.GetFileLength(file),
                        Sha256 = Hash(file),
                        MtimeUtc = _fs.GetLastWriteTimeUtc(file).Ticks,
                    };
                }
                catch (IOException) { /* locked/transient file — skip it */ }
                catch (UnauthorizedAccessException) { /* ACL-restricted file — skip it */ }
            }
            _fs.CreateDirectory(_root);
            _fs.WriteAllText(Path.Combine(_root, $"{appId}.json"), JsonSerializer.Serialize(snap));
            return snap.Files.Count;
        }, ct);

    /// <summary>Compare the persisted snapshot against the folder as it is now. Null = no snapshot
    /// exists for this app (take one first).</summary>
    public Task<IntegrityDiff?> DiffAsync(long appId, string installDir, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var path = Path.Combine(_root, $"{appId}.json");
            if (!_fs.FileExists(path)) return (IntegrityDiff?)null;
            var snap = JsonSerializer.Deserialize<Snapshot>(_fs.ReadAllText(path));
            if (snap is null) return (IntegrityDiff?)null;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var added = new List<string>();
            var modified = new List<string>();
            foreach (var file in _fs.EnumerateFiles(installDir, "*", recursive: true))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(installDir, file).Replace('\\', '/');
                seen.Add(rel);
                if (!snap.Files.TryGetValue(rel, out var meta)) { added.Add(rel); continue; }
                if (meta.Size == _fs.GetFileLength(file)
                    && meta.MtimeUtc == _fs.GetLastWriteTimeUtc(file).Ticks)
                    continue; // cheap path: same size+mtime → unchanged
                if (!string.Equals(meta.Sha256, Hash(file), StringComparison.OrdinalIgnoreCase))
                    modified.Add(rel);
            }
            var removed = snap.Files.Keys.Where(k => !seen.Contains(k)).ToList();
            return new IntegrityDiff(added, removed, modified);
        }, ct);

    /// <summary>The snapshot's recorded creation time, or null.</summary>
    public DateTime? SnapshotTime(long appId)
    {
        var path = Path.Combine(_root, $"{appId}.json");
        if (!_fs.FileExists(path)) return null;
        try { return JsonSerializer.Deserialize<Snapshot>(_fs.ReadAllText(path))?.CreatedUtc; }
        catch { return null; }
    }

    private static string Hash(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }
}
