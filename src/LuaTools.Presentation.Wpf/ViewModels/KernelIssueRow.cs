namespace LuaTools.Presentation.ViewModels;

/// <summary>LT-UNLOCK-017: one row of the kernel-application section — a dead line the kernel
/// will silently ignore, with the localized explanation of why.</summary>
public sealed record KernelIssueRow(string Function, int Line, string Explanation);
