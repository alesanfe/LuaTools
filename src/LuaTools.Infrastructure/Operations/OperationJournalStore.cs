using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Operations;

/// <summary>
/// DEBT-004: owns the journal directory (<c>DataDir/journal</c>). Every mutation rewrite goes
/// through <see cref="AtomicFileWriter.ReplaceAllText"/> — a kill mid-write can never produce a
/// torn journal, the worst case is the previous step's record surviving, which is still truthful.
/// Interrupted detection is a scan over records still "in-progress" that no live operation in
/// this process owns; after a process restart that ownership set is empty by definition.
/// </summary>
public sealed class OperationJournalStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.Ordinal);
    private readonly string _dir;

    public OperationJournalStore(string journalDir) => _dir = journalDir;

    /// <summary>Raised after any journal transition. Listeners must treat this as a nudge to rescan;
    /// the record passed by value is not shared through the event.</summary>
    public event EventHandler? Changed;

    public OperationJournal Begin(string kind, string target, IReadOnlyList<string> stepNames, IClock clock,
        IReadOnlyDictionary<string, string>? options = null)
    {
        Directory.CreateDirectory(_dir);
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string id = string.Format(CultureInfo.InvariantCulture, "op-{0:yyyyMMdd-HHmmss}-{1}-{2}",
            clock.UtcNow.UtcDateTime, Environment.ProcessId, suffix);
        var record = new OperationRecord(id, kind, target,
            clock.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            "in-progress", null,
            stepNames.Select(n => new OperationStep(n, "pending")).ToList(),
            options);
        Write(record);
        _active[id] = 1;
        return new OperationJournal(this, record);
    }

    /// <summary>True while this process still owns the operation. Interrupted detection uses this to
    /// distinguish a crashed/killed operation from one that is merely running in the background.</summary>
    public bool IsLive(string operationId) => _active.ContainsKey(operationId);

    /// <summary>All well-formed journals still marked in-progress, whether or not this process owns them.</summary>
    public IReadOnlyList<OperationRecord> ScanInProgress()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<OperationRecord>();
        var result = new List<OperationRecord>();
        foreach (string file in Directory.EnumerateFiles(_dir, "op-*.json"))
        {
            OperationRecord? rec = TryRead(file);
            if (rec is null) continue;
            if (!string.Equals(rec.State, "in-progress", StringComparison.Ordinal)) continue;
            if (!IsSafeId(rec.Id)) continue;
            // The filename is the authority for the id. A hand-edited record whose embedded id
            // points elsewhere is hostile or corrupt; it must never become a write path later.
            if (!string.Equals(rec.Id, Path.GetFileNameWithoutExtension(file), StringComparison.Ordinal)) continue;
            result.Add(rec);
        }
        return result
            .OrderByDescending(r => r.StartedUtc, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>All journals still marked in-progress whose operation is not live in this process.
    /// At startup — before any new operation begins — every one of these is an interrupted operation
    /// the user never saw finish. A same-process scan excludes live operations so navigation during
    /// a running install can never mislabel it as a crash.</summary>
    public IReadOnlyList<OperationRecord> ScanInterrupted() =>
        ScanInProgress().Where(r => !IsLive(r.Id)).ToList();

    /// <summary>Close an interrupted journal as superseded by the recovery operation just created.
    /// Returns false when the original is missing, live, already terminal, or unsafe — the recovery
    /// operation itself still proceeds, because losing the lineage marker must never mutate files
    /// less safely than having no journal at all.</summary>
    public bool TryMarkRecoveryStarted(string interruptedId, string action, string recoveryOperationId, IClock clock)
    {
        if (!IsSafeId(interruptedId) || !IsSafeId(recoveryOperationId)) return false;
        if (_active.ContainsKey(interruptedId)) return false;

        string path = Path.Combine(_dir, interruptedId + ".json");
        OperationRecord? original = TryRead(path);
        if (original is null
            || !string.Equals(original.Id, interruptedId, StringComparison.Ordinal)
            || !string.Equals(original.State, "in-progress", StringComparison.Ordinal))
            return false;

        OperationRecord updated = original with
        {
            State = "superseded",
            RecoveryAction = action,
            RecoveryOperationId = recoveryOperationId,
            RecoveryUtc = clock.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        };
        Write(updated);
        return true;
    }

    internal void Release(string id)
    {
        _active.TryRemove(id, out _);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Write(OperationRecord record)
    {
        AtomicFileWriter.ReplaceAllText(Path.Combine(_dir, record.Id + ".json"),
            JsonSerializer.Serialize(record, JsonOpts));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsSafeId(string id) =>
        id.StartsWith("op-", StringComparison.Ordinal)
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static OperationRecord? TryRead(string file)
    {
        try { return JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(file), JsonOpts); }
        catch (Exception) { return null; } // a journal that can't be parsed can't be recovered — skip, never throw
    }
}
