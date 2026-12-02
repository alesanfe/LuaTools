using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Diagnostics;

/// <summary>
/// LT-DIAG-001: classify a thrown exception into a stable <see cref="AppFailure"/>. Lives in
/// Infrastructure because classification needs <see cref="System.Net.Http.HttpRequestException"/>
/// and Domain/Application must not reference the network stack (gated by ArchitectureTests).
/// Transiency mirrors the queue's retry policy — both must agree or a "transient" failure would
/// retry-forever in one place and go terminal in another.
/// </summary>
public static class FailureClassifier
{
    public static AppFailure FromException(Exception ex, string context, string? correlationId = null)
    {
        return ex switch
        {
            ApiException { Status: { } s } => AppFailure.FromHttpStatus((int)s, context, correlationId),
            ApiException => new AppFailure("api.unreachable", FailureCategory.Network, null,
                $"{context}: API call failed ({ex.Message})", IsTransient: true, correlationId),
            System.Net.Http.HttpRequestException => new AppFailure("net.request", FailureCategory.Network, null,
                $"{context}: {ex.Message}", IsTransient: true, correlationId),
            TimeoutException => new AppFailure("net.timeout", FailureCategory.Network, null,
                $"{context}: timed out", IsTransient: true, correlationId),
            UnauthorizedAccessException => new AppFailure("io.denied", FailureCategory.Storage, null,
                $"{context}: access denied — {ex.Message}", IsTransient: false, correlationId),
            System.IO.IOException => new AppFailure("io.error", FailureCategory.Storage, null,
                $"{context}: {ex.Message}", IsTransient: true, correlationId), // AV/disk contention
            DownloadAbortedException => new AppFailure("job.aborted", FailureCategory.Unexpected, null,
                $"{context}: {ex.Message}", IsTransient: false, correlationId),
            OperationCanceledException => new AppFailure("job.cancelled", FailureCategory.Unexpected, null,
                $"{context}: cancelled", IsTransient: false, correlationId),
            _ => new AppFailure("error.unexpected", FailureCategory.Unexpected, null,
                $"{context}: {ex.GetType().Name}: {ex.Message}", IsTransient: false, correlationId),
        };
    }
}
