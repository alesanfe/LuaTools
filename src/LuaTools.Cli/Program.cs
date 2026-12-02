using LuaTools.Infrastructure.Cli;

// Standalone CLI entry point — same verbs the GUI binary exposes before WPF starts
// (`LuaTools.exe status` ⇄ `LuaTools.Cli.exe status`), minus the WinExe console attach.
// No args → help, mirroring the documented verb contract.
return CliRunner.Run(args is { Length: > 0 } ? args : ["help"]);
