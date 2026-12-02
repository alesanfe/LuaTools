using System.Globalization;
using LuaTools.Domain.Lua;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// DEP-001: one row in the no-selection panel's "recently captured" strip — the newest
/// variants across games, newest first. Clicking jumps to the game's builds via SelectAppAsync.
/// </summary>
public sealed class RecentBuildRow
{
    public RecentBuildRow(LuaTileViewModel game, LuaVariant variant)
    {
        AppId = game.AppId;
        GameName = game.Name;
        VariantLabel = LuaVariantDisplay.Label(variant);
        WhenLabel = variant.CapturedAt.ToString("g", CultureInfo.CurrentCulture);
    }

    public long AppId { get; }
    public string GameName { get; }
    public string VariantLabel { get; }
    public string WhenLabel { get; }
}
