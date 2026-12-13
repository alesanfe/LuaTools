namespace LuaTools.Infrastructure.Operations;

/// <summary>One journaled step of a multi-file operation. State is "pending", "done" or
/// "failed" — a step still pending when the operation record itself is interrupted is the
/// exact point where execution stopped.</summary>
public sealed record OperationStep(string Name, string State);
