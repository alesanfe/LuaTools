namespace LuaTools.Presentation.ViewModels;

/// <summary>One shortcut row in the cheat-sheet overlay.</summary>
public sealed record ShortcutRow(string Name, string Gesture, string? Context);
