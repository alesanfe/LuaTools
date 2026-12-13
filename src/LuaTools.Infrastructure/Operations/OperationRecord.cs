using System.Collections.Generic;

namespace LuaTools.Infrastructure.Operations;

/// <summary>
/// DEBT-004: persistent record of one multi-file operation (mode install, revert-to-vanilla,
/// fix apply). Written before the first mutation and rewritten atomically after every step, so
/// a process kill at any point leaves a truthful record: what was intended, what completed,
/// and where execution stopped. State is "in-progress", "completed" or "failed". A journal
/// found in "in-progress" at startup is by definition interrupted — no live process owns it.
/// </summary>
public sealed record OperationRecord(
    string Id,
    string Kind,
    string Target,
    string StartedUtc,
    string State,
    string? Error,
    IReadOnlyList<OperationStep> Steps);
