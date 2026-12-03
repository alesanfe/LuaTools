namespace LuaTools.Domain.Lua;

/// <summary>
/// One kernel-reject found in a lua file: the line would run as a silent no-op in BST.
/// Carries no secret material — the detail is shape ("token has 23 chars"), never content.
/// </summary>
public record LuaKernelIssue
{
    /// <summary>1-based line number in the source file.</summary>
    public required int Line { get; init; }

    /// <summary>Function name as written, lower-cased.</summary>
    public required string Function { get; init; }

    /// <summary>Which kernel validation the line fails.</summary>
    public required LuaKernelIssueKind Kind { get; init; }

    /// <summary>AppId first argument when it did parse, else null.</summary>
    public long? AppId { get; init; }
}
