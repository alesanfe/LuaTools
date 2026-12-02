namespace LuaTools.Domain;

/// <summary>
/// A structured, typed failure. The point of the record is that callers stop pattern-matching on
/// exception message text: <see cref="Code"/> is stable for logic, <see cref="UserMessageKey"/> is the
/// resource key for UI, and <see cref="TechnicalMessage"/> is what lands in logs.
/// </summary>
/// <param name="Code">Stable machine-readable code, e.g. <c>"net.timeout"</c>, <c>"http.429"</c>.</param>
/// <param name="Category">Coarse bucket; drives diagnostics grouping.</param>
/// <param name="UserMessageKey">Resources.Strings key for the user-facing message. Null → the caller
/// shows a generic error rather than leaking <see cref="TechnicalMessage"/>.</param>
/// <param name="TechnicalMessage">Full detail for logs. Never surfaced raw in UI.</param>
/// <param name="IsTransient">True when a retry may succeed (timeouts, 429, 5xx). Permanent failures
/// (401/403/404, bad hash, bad signature) must be false so no caller retries them.</param>
/// <param name="CorrelationId">Optional id tying this failure to a job/operation in logs.</param>
public sealed record AppFailure(
    string Code,
    FailureCategory Category,
    string? UserMessageKey,
    string TechnicalMessage,
    bool IsTransient,
    string? CorrelationId = null)
{
    /// <summary>Map an HTTP status code to a failure. Retriable statuses are marked transient.</summary>
    public static AppFailure FromHttpStatus(int status, string context, string? correlationId = null)
    {
        return status switch
        {
            401 => new AppFailure("http.401", FailureCategory.Authentication, "Err_Unauthorized",
                $"{context}: HTTP 401", IsTransient: false, correlationId),
            403 => new AppFailure("http.403", FailureCategory.Authorization, "Err_Forbidden",
                $"{context}: HTTP 403", IsTransient: false, correlationId),
            404 => new AppFailure("http.404", FailureCategory.RemoteService, "Err_NotFound",
                $"{context}: HTTP 404", IsTransient: false, correlationId),
            429 => new AppFailure("http.429", FailureCategory.RemoteService, "Err_RateLimited",
                $"{context}: HTTP 429", IsTransient: true, correlationId),
            >= 500 and < 600 => new AppFailure($"http.{status}", FailureCategory.RemoteService,
                "Err_ServerError", $"{context}: HTTP {status}", IsTransient: true, correlationId),
            _ => new AppFailure($"http.{status}", FailureCategory.RemoteService, null,
                $"{context}: HTTP {status}", IsTransient: false, correlationId),
        };
    }

    // NOTE: the exception→failure classifier lives in Infrastructure (FailureClassifier) — classifying
    // needs System.Net.Http types, and this assembly must stay free of network references (gated by
    // Domain_Uses_No_Infrastructure_Apis).
}
