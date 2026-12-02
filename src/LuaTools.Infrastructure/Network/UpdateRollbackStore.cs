using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Platform;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// LT-UPDATE-001: remembers which version the last applied update replaced, so a bad
/// update can be rolled back to the exact prior build. One record — the current
/// rollback point — lives in <c>update-rollback.json</c> next to the other AppData stores.
/// The record persists until a rollback consumes it or a new update overwrites it;
/// a stale record is honest, never dangerous (rollback verifies the target still
/// exists on the release feed before touching anything).
/// </summary>
public sealed class UpdateRollbackStore
{
    private const int CurrentSchemaVersion = 1;
    private readonly string _path;
    private readonly IFileSystem _fs;
    private readonly IAtomicFileWriter _writer;

    public UpdateRollbackStore(string? path = null, IFileSystem? fs = null, IAtomicFileWriter? writer = null)
    {
        _path = path ?? Path.Combine(Platform.AppData.Dir, "update-rollback.json");
        _fs = fs ?? PhysicalFileSystem.Instance;
        _writer = writer ?? new AtomicFileWriter();
    }

    public sealed record RollbackPoint(string PreviousVersion, string AppliedVersion, DateTimeOffset At);

    private sealed class Doc
    {
        [JsonPropertyName("schemaVersion")] public int Schema { get; set; } = UpdateRollbackStore.CurrentSchemaVersion;
        [JsonPropertyName("previousVersion")] public string? PreviousVersion { get; set; }
        [JsonPropertyName("appliedVersion")] public string? AppliedVersion { get; set; }
        [JsonPropertyName("at")] public DateTimeOffset At { get; set; }
    }

    /// <summary>The stored rollback point, or null when none exists / the file is unreadable.</summary>
    public RollbackPoint? Load()
    {
        try
        {
            if (!_fs.FileExists(_path)) return null;
            var doc = JsonSerializer.Deserialize<Doc>(_fs.ReadAllText(_path));
            if (doc is null or { PreviousVersion: null or "" }) return null;
            return new RollbackPoint(doc.PreviousVersion, doc.AppliedVersion ?? "", doc.At);
        }
        catch { return null; } // corrupt file → no rollback point, never a crash
    }

    /// <summary>Called just before an update applies: record what we're leaving so it can come back.</summary>
    public void Save(string previousVersion, string appliedVersion, DateTimeOffset at)
    {
        if (ReadOnlySession.Enabled) return;
        try
        {
            string json = JsonSerializer.Serialize(new Doc
            {
                PreviousVersion = previousVersion,
                AppliedVersion = appliedVersion,
                At = at,
            }, new JsonSerializerOptions { WriteIndented = true });
#pragma warning disable VSTHRD002 // sync twin for a sync caller — the write is tiny; see LoadOrderStore for the same pattern
            _writer.WriteTextAsync(_path, json).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        catch { /* losing the rollback point must never block the update itself */ }
    }

    /// <summary>Drop the record — after a rollback consumed it, or a clean session ages it out.</summary>
    public void Clear()
    {
        if (ReadOnlySession.Enabled) return;
        try { if (_fs.FileExists(_path)) _fs.DeleteFile(_path); } catch { /* best effort */ }
    }
}
