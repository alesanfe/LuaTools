using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// Persists the active queue snapshot to <c>%AppData%\LuaToolsGui\queue.json</c>, atomically via
/// <see cref="IAtomicFileWriter"/>. Loaded once at startup; corrupted/missing files degrade to
/// "empty queue" — never to a crash.
/// </summary>
public sealed class QueuePersistence(IAtomicFileWriter writer, IPlatformPaths? paths = null,
    IFileSystem? fs = null)
{
    internal const int CurrentVersion = 1;

    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    private readonly string _path = paths?.QueueFile ?? Path.Combine(Platform.AppData.Dir, "queue.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>Test-only: snapshot elsewhere.</summary>
    internal QueuePersistence(IAtomicFileWriter writer, string path) : this(writer) => _path = path;

    /// <summary>Writes land in call order, never overlapped. Without this a slow async write of an
    /// older snapshot can complete AFTER a newer one and leave stale state on disk — the file then
    /// replays the wrong state on next start (last-writer-wins on the atomic replace).</summary>
    private readonly object _writeGate = new();
    private Task _writeTail = Task.CompletedTask;

    /// <summary>Snapshot the currently-active items. Fire-and-forget safe. A viewer instance
    /// (LT-LOCK-002) never overwrites the owner's queue file.</summary>
    public void Save(IEnumerable<DownloadItem> items)
    {
        if (Platform.ReadOnlySession.Enabled) return;
        try
        {
            var snapshot = new QueueSnapshot(CurrentVersion, items
                .Where(i => i.IsActive)
                .Select(i => new QueueItemSnapshot(i.Job.DedupeKey, i.Job.Kind.ToString(), i.AppId,
                    i.Title, i.SubTitle, i.Status.ToString(), i.BytesRead, i.EnqueuedAt, i.Job.OutputPath,
                    i.Job.Spec,
                    // LT-QUEUE-003: depot jobs carry their verified-depot checkpoint.
                    i.Job.Kind is DownloadKind.Depot ? i.CompletedDepots.ToList() : null))
                .ToList());
            _fs.CreateDirectory(Path.GetDirectoryName(_path)!);
            string json = JsonSerializer.Serialize(snapshot, JsonOpts);
            lock (_writeGate)
                _writeTail = _writeTail
                    .ContinueWith((_, s) => SafeWriteAsync((string)s!), json, CancellationToken.None,
                        TaskContinuationOptions.None, TaskScheduler.Default)
                    .Unwrap();
        }
        catch { /* persistence is a safety net, never a reason to fail scheduling */ }
    }

    /// <summary>Test seam: the chained write tail — awaiting it guarantees every queued
    /// snapshot has hit disk. Production keeps <see cref="Save"/> fire-and-forget.</summary>
    internal Task PendingWrites
    {
        get
        {
            lock (_writeGate)
#pragma warning disable VSTHRD003 // returning the tail is the point — tests await the chain
                return _writeTail;
#pragma warning restore VSTHRD003
        }
    }

    /// <summary>One ordered write — exceptions land in the tail task, which the next
    /// <see cref="Task.ContinueWith(Task{Task}, object?, CancellationToken, TaskContinuationOptions, TaskScheduler)"/>
    /// runs past anyway (default = execute regardless of antecedent status).</summary>
    private Task SafeWriteAsync(string json)
    {
        try { return writer.WriteTextAsync(_path, json); }
        catch { return Task.CompletedTask; }
    }

    /// <summary>
    /// Items that were ACTIVE when the app last died. Called once at startup; a corrupt file
    /// yields an empty list rather than an exception (acceptance: a corrupt queue file must
    /// never prevent app start).
    /// </summary>
    public IReadOnlyList<QueueItemSnapshot> LoadInterrupted()
    {
        try
        {
            if (!_fs.FileExists(_path)) return [];
            var snap = JsonSerializer.Deserialize<QueueSnapshot>(_fs.ReadAllText(_path));
            if (snap is null || snap.Version != CurrentVersion) return [];
            return snap.Items;
        }
        catch (Exception ex)
        {
            // A corrupt queue snapshot silently forgets in-flight downloads; empty is the
            // right recovery, but the lost state deserves a trace.
            PluginLog.Log($"DownloadStateMachine: could not load '{_path}' ({ex.GetType().Name}: {ex.Message}) — queue starts empty");
            return [];
        }
    }

    /// <summary>Drop the file after a clean start — the in-memory queue now owns the truth.</summary>
    public void Clear()
    {
        if (Platform.ReadOnlySession.Enabled) return; // LT-LOCK-002: not the owner's file to drop
        try { if (_fs.FileExists(_path)) _fs.DeleteFile(_path); } catch { /* a lingering resume file is harmless */ }
    }
}
