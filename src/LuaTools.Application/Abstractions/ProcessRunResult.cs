namespace LuaTools.Application.Abstractions;


/// <summary>Bounded result of a child process run.</summary>
public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);
