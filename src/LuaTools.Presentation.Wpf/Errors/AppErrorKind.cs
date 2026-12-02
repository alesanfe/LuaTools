namespace LuaTools.Presentation.Errors;

/// <summary>UX-ERR-001: coarse error taxonomy — drives which user-facing message
/// and which recovery action (retry/details) a failure gets.</summary>
public enum AppErrorKind
{
    Network,     // unreachable host, timeout, DNS, TLS — retry usually helps
    Auth,        // 401/403, expired session, missing sign-in
    Validation,  // bad input/format — retry won't help, fix the input
    Io,          // file/registry/permission failures
    Cancelled,   // user or timeout abort — usually not worth a toast at all
    Unknown,
}
