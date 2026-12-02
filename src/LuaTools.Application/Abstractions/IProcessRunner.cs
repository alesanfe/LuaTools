namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: instance seam over the process runner. Consumers that launch tools
/// (DepotDownloader) depend on this so tests can fake a run instead of spawning a
/// real child — and a non-Windows port swaps the whole execution layer here.
/// </summary>
public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(
        string exePath,
        IEnumerable<string> args,
        TimeSpan? timeout = null,
        Action<string, bool>? onOutput = null,
        CancellationToken ct = default);

    /// <summary>
    /// LT-AUTH-001: like <see cref="RunAsync"/>, but writes <paramref name="stdinLines"/> to the
    /// child's stdin after start — the safe channel for secrets (a password in
    /// <paramref name="args"/> would be visible to every process-listing tool on the box).
    /// Lines are consumed in order as the child prompts for them. Default: unsupported —
    /// runners that can't feed stdin must say so, never silently drop a secret.
    /// </summary>
    Task<ProcessRunResult> RunInteractiveAsync(
        string exePath,
        IEnumerable<string> args,
        IReadOnlyList<string> stdinLines,
        TimeSpan? timeout = null,
        Action<string, bool>? onOutput = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} does not support interactive stdin");
}
