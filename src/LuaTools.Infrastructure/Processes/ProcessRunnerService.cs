using System.Diagnostics;
using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Processes;


/// <summary>Delegating wrapper — the safety rules still live in <see cref="ProcessRunner"/>.</summary>
public sealed class ProcessRunnerService : IProcessRunner
{
    public Task<ProcessRunResult> RunAsync(
        string exePath, IEnumerable<string> args, TimeSpan? timeout = null,
        Action<string, bool>? onOutput = null, CancellationToken ct = default) =>
        ProcessRunner.RunAsync(exePath, args, timeout, onOutput, ct);

    public Task<ProcessRunResult> RunInteractiveAsync(
        string exePath, IEnumerable<string> args, IReadOnlyList<string> stdinLines,
        TimeSpan? timeout = null, Action<string, bool>? onOutput = null,
        CancellationToken ct = default) =>
        ProcessRunner.RunInteractiveAsync(exePath, args, stdinLines, timeout, onOutput, ct);
}
