namespace LuaTools.Domain.Downloads;


/// <summary>
/// A job refused to start for a reason the user can act on — e.g. the game a Denuvo fix targets isn't
/// installed. Carries a ready-to-display, already-localized message.
/// </summary>
/// <remarks>
/// Distinct from <see cref="ApiException"/> on purpose: this is thrown *before* any request is made, so
/// nothing was spent (no bandwidth, and no slot of the server-side daily limit). Reusing ApiException
/// would surface the message correctly but would name the failure after a call that never happened.
/// </remarks>
public sealed class DownloadAbortedException(string message, bool isCancellation = false) : Exception(message)
{
    /// <summary>
    /// Settle the item as Cancelled rather than Failed, keeping this exception's message.
    /// </summary>
    /// <remarks>
    /// For outcomes that stop the job without anything having gone wrong — the user declining an
    /// elevation prompt, or a runtime that installed fine but wants a reboot. Those are not errors and
    /// should not be dressed as red failures. Throwing <see cref="OperationCanceledException"/> would
    /// give the right status but discard the specific message.
    /// </remarks>
    public bool IsCancellation { get; } = isCancellation;
}
