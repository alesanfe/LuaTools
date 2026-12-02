using System.IO;
using System.Net.Http;
using System.Net.Sockets;

namespace LuaTools.Presentation.Errors;

/// <summary>
/// Maps exceptions to <see cref="AppErrorKind"/> + a technical detail string.
/// Pure classification — the Presentation layer owns localization, so this stays
/// in Application and unit-testable without WPF.
/// </summary>
public static class ErrorClassifier
{
    public static AppErrorKind Classify(Exception ex) => ex switch
    {
        OperationCanceledException => AppErrorKind.Cancelled,
        HttpRequestException or SocketException or TimeoutException => AppErrorKind.Network,
        System.Security.Authentication.AuthenticationException => AppErrorKind.Auth,
        FormatException or ArgumentException { ParamName: not null } => AppErrorKind.Validation,
        IOException or UnauthorizedAccessException => AppErrorKind.Io,
        _ => InnerKind(ex) ?? AppErrorKind.Unknown,
    };

    /// <summary>Unwrap AggregateException/TargetInvocation-style wrappers once.</summary>
    private static AppErrorKind? InnerKind(Exception ex)
    {
        if (ex is AggregateException agg && agg.InnerExceptions.Count > 0)
            return Classify(agg.InnerExceptions[0]);
        return ex.InnerException is { } inner && !ReferenceEquals(inner, ex)
            ? Classify(inner)
            : null;
    }

    /// <summary>Technical detail for the Copy-details affordance — type + message + stack.</summary>
    public static string Detail(Exception ex) => ex.ToString();
}
