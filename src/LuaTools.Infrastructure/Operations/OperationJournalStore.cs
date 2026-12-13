using System;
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
/// Interrupted detection is a pure scan: any record still "in-progress" when no live operation
/// owns it was interrupted by a kill/crash/power loss.
/// </summary>
public sealed class OperationJournalStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly string _dir;

    public OperationJournalStore(string journalDir) => _dir = journalDir;

    public OperationJournal Begin(string kind, string target, IReadOnlyList<string> stepNames, IClock clock)
    {
        Directory.CreateDirectory(_dir);
        string id = string.Format(CultureInfo.InvariantCulture, "op-{0:yyyyMMdd-HHmmss}-{1}",
            clock.UtcNow.UtcDateTime, Environment.ProcessId);
        var record = new OperationRecord(id, kind, target,
            clock.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            "in-progress", null,
            stepNames.Select(n => new OperationStep(n, "pending")).ToList());
        Write(record);
        return new OperationJournal(this, record);
    }

    /// <summary>All journals still marked in-progress. At startup — before any new operation
    /// begins — every one of these is an interrupted operation the user never saw finish.</summary>
    public IReadOnlyList<OperationRecord> ScanInterrupted()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<OperationRecord>();
        var result = new List<OperationRecord>();
        foreach (string file in Directory.EnumerateFiles(_dir, "op-*.json"))
        {
            OperationRecord? rec = TryRead(file);
            if (rec is not null && string.Equals(rec.State, "in-progress", StringComparison.Ordinal)) result.Add(rec);
        }
        return result;
    }

    internal void Write(OperationRecord record) =>
        AtomicFileWriter.ReplaceAllText(Path.Combine(_dir, record.Id + ".json"),
            JsonSerializer.Serialize(record, JsonOpts));

    private static OperationRecord? TryRead(string file)
    {
        try { return JsonSerializer.Deserialize<OperationRecord>(File.ReadAllText(file), JsonOpts); }
        catch (Exception) { return null; } // a journal that can't be parsed can't be recovered — skip, never throw
    }
}
