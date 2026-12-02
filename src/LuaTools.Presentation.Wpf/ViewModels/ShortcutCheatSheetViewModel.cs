using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Presentation.Resources;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// Shortcut cheat-sheet state (UX-HELP-010..014): groups every registered command
/// by category with its gesture, filtered to the active context plus globals.
/// Generated entirely from <see cref="ShortcutService"/> — the same source the
/// dispatcher uses, so the sheet can never drift from reality.
/// </summary>
public partial class ShortcutCheatSheetViewModel : ObservableObject
{
    private readonly ShortcutService _shortcuts;

    public ShortcutCheatSheetViewModel(ShortcutService shortcuts) => _shortcuts = shortcuts;

    [ObservableProperty] private bool _isOpen;

#pragma warning disable S2325 // Bound in ShortcutCheatSheet.xaml — must stay instance members.
    public string Title => Strings.Help_Shortcuts_Title;
    public string FooterHint => Strings.Help_Shortcuts_Footer;
#pragma warning restore S2325

    /// <summary>Cached at <see cref="Open"/> — the registry doesn't change while the
    /// sheet is up, and a computed property would rebuild the list on every binding pass.</summary>
    public IReadOnlyList<ShortcutGroup> Groups { get; private set; } = [];

    private IReadOnlyList<ShortcutGroup> BuildGroups()
    {
        var context = _shortcuts.ActiveContext;
        return Enum.GetValues<CommandCategory>()
            .Select(cat => new ShortcutGroup(
                Strings.Get($"CmdCat_{cat}"),
                _shortcuts.PaletteCommands(context)
                    .Where(c => c.Category == cat)
                    .OrderBy(c => c.GestureText, StringComparer.Ordinal)
                    .Select(c => new ShortcutRow(
                        Strings.Get(c.NameKey), c.GestureText, c.Context))
                    .ToList()))
            .Where(g => g.Rows.Count > 0)
            .ToList();
    }

    public void Open() { Groups = BuildGroups(); IsOpen = true; OnPropertyChanged(nameof(Groups)); }
    public void Close() => IsOpen = false;
}
