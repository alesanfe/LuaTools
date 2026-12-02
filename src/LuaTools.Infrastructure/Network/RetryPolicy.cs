using System.Net.Http;
using System.Security.Cryptography;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Shared retry/backoff policy for outbound HTTP: bounded attempts, exponential waits with jitter, and
/// a hard rule that permanent failures are never retried.
/// </summary>
/// <remarks>
/// One policy object is reused everywhere rather than letting each caller invent its own loop — the
/// "no retry on 401/403/404/bad-hash" rule is a security property (a repeated 4xx is a poisoned
/// response, not a flake) and must not drift between call sites.
/// </remarks>
public static class RetryPolicy
{
    public const int MaxAttempts = 3;

    /// <summary>Base delays between attempts (attempt 0 → wait Delays[0], etc.).</summary>
    public static readonly TimeSpan[] Delays =
    {
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
    };

    // RandomNumberGenerator rather than Random: jitter is not a secret, but a shared crypto RNG is
    // thread-safe by contract and removes any question about the generator's quality.
    private static double JitterFraction() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000) / 1_000_000.0;

    /// <summary>HTTP statuses that must never be retried — they describe a permanent answer.</summary>
    public static bool IsPermanentStatus(int statusCode) =>
        statusCode is 401 or 403 or 404 or 410 or 422;

    /// <summary>Is this exception/response worth another attempt?</summary>
    public static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException { InnerException: not null } or TimeoutException;

    /// <summary>Delay before attempt <paramref name="attempt"/> (0-based), with ±20% jitter.</summary>
    public static TimeSpan DelayFor(int attempt)
    {
        TimeSpan base_ = Delays[Math.Min(attempt, Delays.Length - 1)];
        double jitter = 1.0 + (JitterFraction() * 0.4 - 0.2);
        return TimeSpan.FromTicks((long)(base_.Ticks * jitter));
    }

    /// <summary>
    /// Run <paramref name="op"/> until it returns a non-retriable result, throws a permanent failure, or
    /// exhausts <see cref="MaxAttempts"/>. The delegate returns <c>null</c> to signal "retry" or an
    /// <see cref="AppFailure"/>-style outcome; returning a value settles success.
    /// </summary>
    /// <typeparam name="T">Result type. The delegate returns <c>(T? value, AppFailure? failure, bool retriable)</c>.</typeparam>
    public static async Task<(T? Value, AppFailure? Failure)> RunAsync<T>(
        Func<int, CancellationToken, Task<(T? value, AppFailure? failure, bool retriable)>> op,
        Func<int, Task>? onRetry = null,
        CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var (value, failure, retriable) = await op(attempt, ct).ConfigureAwait(false);
            if (failure is null) return (value, null);

            bool canRetry = retriable && failure.IsTransient && attempt < MaxAttempts - 1;
            if (!canRetry)
            {
                Metrics.Increment("retry.exhausted", ("code", failure.Code));
                return (default, failure);
            }

            Metrics.Increment("retry.attempt", ("code", failure.Code));
            if (onRetry is not null) await onRetry(attempt + 1).ConfigureAwait(false);
            await Task.Delay(DelayFor(attempt), ct).ConfigureAwait(false);
        }

        throw new System.Diagnostics.UnreachableException(); // last attempt always returns above
    }
}
