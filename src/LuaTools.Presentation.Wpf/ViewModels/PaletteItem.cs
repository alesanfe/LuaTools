using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Presentation.Resources;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>One row in the command palette: a registered <see cref="AppCommand"/>
/// plus its localized display name and live enabled state.</summary>
public sealed partial class PaletteItem : ObservableObject
{
    public required AppCommand Command { get; init; }
    public required string DisplayName { get; init; }
    public string GestureText => Command.GestureText;
    public string CategoryLabel => Strings.Get($"CmdCat_{Command.Category}");
    public bool IsEnabled => Command.IsEnabled;
}
