using System.IO;

namespace LuaTools.Infrastructure.Processes;

/// <summary>S4036: never launch a bare tool name — PATH search order can be hijacked to run an
/// attacker-placed binary. These resolve the well-known System32/Windows locations instead.</summary>
public static class SystemTools
{
    public static string CmdExe { get; } = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    public static string NetshExe { get; } = Path.Combine(Environment.SystemDirectory, "netsh.exe");
    public static string ExplorerExe { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
