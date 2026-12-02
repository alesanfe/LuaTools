using System.Diagnostics;
using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Processes;

/// <summary>
/// Safe process execution: ArgumentList (no shell concat), timeout, bounded captured output, and
/// whole-tree kill on cancel.
/// </summary>
/// <remarks>
/// Two rules this exists to enforce: (1) arguments go through <see cref="ProcessStartInfo.ArgumentList"/>,
/// never a concatenated <c>Arguments</c> string — spaces/quotes in paths can't smuggle extra args;
/// (2) <c>Kill(entireProcessTree: true)</c> on timeout/cancel so a dead parent never orphans workers
/// (the depot downloader spawns helpers of its own). Captured output is capped so a
/// chatty child can't eat all of RAM through redirected streams.
/// </remarks>
public static class ProcessRunner
{
    /// <summary>Max bytes of stdout/stderr kept. Beyond that the stream is drained but discarded.</summary>
    public const int MaxCapturedBytes = 1 * 1024 * 1024;

    /// <summary>Per-run timeout when the caller doesn't supply one.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Run <paramref name="exePath"/> with <paramref name="args"/> (each element is ONE argument —
    /// no shell quoting needed), capturing output up to <see cref="MaxCapturedBytes"/>.
    /// </summary>
    /// <param name="onOutput">Optional live callback per stdout/stderr line (null = just capture).</param>
    /// <returns><see cref="ProcessRunResult"/>, or throws <see cref="OperationCanceledException"/>.</returns>
    public static Task<ProcessRunResult> RunAsync(
        string exePath,
        IEnumerable<string> args,
        TimeSpan? timeout = null,
        Action<string, bool>? onOutput = null,
        CancellationToken ct = default) =>
        RunInteractiveAsync(exePath, args, stdinLines: null, timeout, onOutput, ct);

    /// <summary>
    /// LT-AUTH-001: <see cref="RunAsync"/> plus stdin. The lines are written as soon as the
    /// process starts — the pipe buffers them and the child reads them as its prompts come.
    /// This is how a password reaches a child process without appearing on its command line.
    /// </summary>
    public static async Task<ProcessRunResult> RunInteractiveAsync(
        string exePath,
        IEnumerable<string> args,
        IReadOnlyList<string>? stdinLines,
        TimeSpan? timeout = null,
        Action<string, bool>? onOutput = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(exePath))
            throw new FileNotFoundException($"Executable not found: {exePath}", exePath);

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinLines is { Count: > 0 },
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a); // never a joined string

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        proc.OutputDataReceived += (_, e) => { if (e.Data is { } l) { CapAppend(stdout, l); onOutput?.Invoke(l, false); } };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is { } l) { CapAppend(stderr, l); onOutput?.Invoke(l, true); } };
        proc.Exited += (_, _) => tcs.TrySetResult(true);

        if (!proc.Start())
            throw new InvalidOperationException($"Failed to start {exePath}");

        await FeedStdinAsync(proc, stdinLines).ConfigureAwait(false);

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var limit = timeout ?? DefaultTimeout;
        using var timer = new Timer(_ => tcs.TrySetResult(false), null, limit, Timeout.InfiniteTimeSpan);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

        try
        {
            bool exited = await tcs.Task.ConfigureAwait(false);
            if (!exited)
            {
                KillTree(proc);
                return new ProcessRunResult(-1, stdout.ToString(), stderr.ToString(), TimedOut: true);
            }
            // Wait for async output to flush before reading builders.
            try { await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } catch { /* process already exited after the kill — read whatever output flushed */ }
            return new ProcessRunResult(proc.ExitCode, stdout.ToString(), stderr.ToString(), TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            KillTree(proc);
            throw;
        }
    }

    /// <summary>The OS pipe queues every line; the child consumes them as prompts appear.
    /// A closed stdin also tells the child there's no more input coming.</summary>
    private static async Task FeedStdinAsync(Process proc, IReadOnlyList<string>? stdinLines)
    {
        if (stdinLines is not { Count: > 0 }) return;
        try
        {
            foreach (string line in stdinLines)
                await proc.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            proc.StandardInput.Close();
        }
        catch (IOException) { /* child exited before reading — its output says why */ }
    }

    private static void CapAppend(System.Text.StringBuilder sb, string line)
    {
        if (sb.Length < MaxCapturedBytes) sb.AppendLine(line);
    }

    /// <summary>Kill the process and its whole child tree. Never throws.</summary>
    internal static void KillTree(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }
}
