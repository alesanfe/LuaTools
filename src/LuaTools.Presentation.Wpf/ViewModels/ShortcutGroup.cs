namespace LuaTools.Presentation.ViewModels;

/// <summary>Commands grouped under a localized category header.</summary>
public sealed record ShortcutGroup(string Title, IReadOnlyList<ShortcutRow> Rows);
