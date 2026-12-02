namespace LuaTools.Domain.Downloads;

/// <summary>
/// The persisted shape of a finished download. Deliberately a flat POCO of primitives: a
/// <see cref="DownloadJob"/> holds delegates and cannot be serialized, so history records what
/// happened rather than anything that could be resumed.
/// </summary>
public sealed record DownloadHistoryRecord(
    string Id,
    string Kind,
    long AppId,
    string Title,
    string SubTitle,
    long Bytes,
    string Status,
    string? Message,
    long CompletedAtMs,

    /// <summary>
    /// What "Show in folder" opens for this entry: the installed file, or the depot output folder.
    /// </summary>
    /// <remarks>
    /// Trailing and nullable so a downloads.json written before this field existed still deserializes —
    /// the property is simply absent and lands as null, which reads as "nothing to show" and hides the
    /// menu item rather than offering a dead path.
    /// </remarks>
    string? RevealPath = null,

    /// <summary>UX-001: where the content came from (trailing + nullable = backcompat).</summary>
    string? Source = null,

    /// <summary>UX-001: integrity check status key, when a verification ran.</summary>
    string? Verification = null,

    /// <summary>LT-DIAG-001: stable failure code (e.g. "http.429", "io.denied") when the entry
    /// settled failed. Trailing + nullable = backcompat with histories written before this existed.</summary>
    string? FailureCode = null);
