using LuaTools.Domain;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Typed extraction failure. <see cref="AppFailure.Code"/> is the stable machine-readable
/// discriminator — callers and tests match on it, never on message text. Codes:
/// <c>extract.unsupported-format</c>, <c>extract.format-mismatch</c>, <c>extract.corrupt</c>,
/// <c>extract.encrypted</c>, <c>extract.unsafe-path</c>, <c>extract.reserved-name</c>,
/// <c>extract.duplicate-entry</c>, <c>extract.too-many-entries</c>, <c>extract.entry-too-large</c>,
/// <c>extract.too-large</c>, <c>extract.expansion-ratio</c>, <c>extract.path-too-deep</c>,
/// <c>extract.path-too-long</c>, <c>extract.name-too-long</c>, <c>extract.nested-archive</c>,
/// <c>extract.link-not-allowed</c>, <c>extract.size-mismatch</c>, <c>extract.insufficient-space</c>,
/// <c>extract.io-failure</c>, <c>extract.commit-failed</c>, <c>extract.rollback-failed</c>.
/// Cancellation is NOT wrapped — it propagates as <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class ExtractionException : Exception
{
    public ExtractionException() => Failure = UnknownFailure();

    public ExtractionException(string message) : base(message) => Failure = UnknownFailure();

    public ExtractionException(string message, Exception innerException) : base(message, innerException) => Failure = UnknownFailure();

    public AppFailure Failure { get; }

    private ExtractionException(AppFailure failure) : base(failure.TechnicalMessage) => Failure = failure;

    private ExtractionException(AppFailure failure, Exception inner) : base(failure.TechnicalMessage, inner) => Failure = failure;

    private static AppFailure UnknownFailure() =>
        new("err.unknown", FailureCategory.Integrity, null, "unexpected extraction failure", false);

    public static ExtractionException Fail(string code, string technical) =>
        new(new AppFailure(code, FailureCategory.Integrity, null, technical, false));

    /// <summary>Failure caused by an underlying library/IO error — preserves the inner
    /// exception for diagnostics while giving callers a stable code to match on.</summary>
    public static ExtractionException Fail(string code, string technical, Exception inner) =>
        new(new AppFailure(code, FailureCategory.Integrity, null, technical, false), inner);

    /// <summary>True when this failure happened during the promote/commit phase — the
    /// extracted staging content was fine, the destination handoff failed.</summary>
    public bool IsCommitFailure => Failure.Code is "extract.commit-failed" or "extract.rollback-failed";
}
