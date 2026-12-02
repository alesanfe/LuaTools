
namespace LuaTools.Infrastructure.Downloads;


/// <summary>
/// DOW-008: which failures deserve an automatic retry, and how long to wait. Credentials,
/// permission and not-found errors are NEVER retried — hammering them changes nothing and
/// can get the account throttled. Bounded at <see cref="MaxAutoAttempts"/>; anything beyond
/// that stays a normal failure with a manual Retry button.
/// </summary>
public static class DownloadRetryPolicy
{
    public const int MaxAutoAttempts = 3;

    /// <summary>LT-QUEUE-004 + LT-DIAG-001: transiency is decided by the same classifier that
    /// stamps the failure code — one table, no drift. Retriable: 429/5xx, API-without-status,
    /// network errors, timeouts, IO contention. Never: aborts, 4xx, access-denied, unknowns.</summary>
    public static bool IsRetryable(Exception ex) =>
        FailureClassifier.FromException(ex, "queue").IsTransient;

    /// <summary>Exponential backoff: 10 s, 20 s, 40 s for attempts 1..3.</summary>
    public static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(10 * Math.Pow(2, attempt - 1));
}
