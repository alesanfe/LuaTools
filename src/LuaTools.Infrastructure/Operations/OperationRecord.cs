using System.Collections.Generic;

namespace LuaTools.Infrastructure.Operations;

/// <summary>
/// DEBT-004: persistent record of one multi-file operation (mode install, revert-to-vanilla,
/// fix apply). Written before the first mutation and rewritten atomically after every step, so
/// a process kill at any point leaves a truthful record: what was intended, what completed,
/// and where execution stopped. State is "in-progress", "completed", "failed" or "superseded".
/// A journal found in "in-progress" at startup is by definition interrupted — no live process
/// owns it. "superseded" means recovery for that interrupted operation was handed off to the
/// newer operation identified by <see cref="RecoveryOperationId"/>; the original steps remain
/// frozen as forensic evidence instead of being rewritten into a success it never had.
/// </summary>
public sealed record OperationRecord(
    string Id,
    string Kind,
    string Target,
    string StartedUtc,
    string State,
    string? Error,
    IReadOnlyList<OperationStep> Steps,
    IReadOnlyDictionary<string, string>? Options = null,
    string? RecoveryAction = null,
    string? RecoveryOperationId = null,
    string? RecoveryUtc = null);
