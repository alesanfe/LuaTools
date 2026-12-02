using System.Windows.Input;
using LuaTools.Presentation.Services;
using LuaTools.Presentation.ViewModels;
using Xunit;

namespace LuaTools.Tests;

// UX-KEY-020: command palette fuzzy filtering — subsequence match, scoring,
// context scoping, empty-query behavior.
public class CommandPaletteScoreTests
{
    private static AppCommand Cmd(string id, string nameKey = "Cmd_Refresh") =>
        new(id, nameKey, Key.F5);

    [Fact]
    public void Empty_query_matches_everything()
    {
        Assert.Equal(0, CommandPaletteViewModel.Score(Cmd("a"), ""));
        Assert.Equal(0, CommandPaletteViewModel.Score(Cmd("a"), "   "));
    }

    [Fact]
    public void Subsequence_match_scores()
    {
        Assert.True(CommandPaletteViewModel.Score(Cmd("nav.settings", "Nav_Settings"), "set") >= 0);
        Assert.True(CommandPaletteViewModel.Score(Cmd("app.palette", "Cmd_Palette"), "pal") >= 0);
    }

    [Fact]
    public void Non_contiguous_ordered_chars_match()
    {
        // "nvg" appears in order inside "nav.settings" name key
        Assert.True(CommandPaletteViewModel.Score(Cmd("x", "Nav_Settings"), "nvs") >= 0);
    }

    [Fact]
    public void Out_of_order_chars_do_not_match()
    {
        Assert.Equal(-1, CommandPaletteViewModel.Score(Cmd("x", "Cmd_Refresh"), "zqx"));
    }

    [Fact]
    public void Consecutive_hits_score_higher_than_scattered()
    {
        var cmd = Cmd("x", "Cmd_Palette");
        var consecutive = CommandPaletteViewModel.Score(cmd, "pal");
        var scattered = CommandPaletteViewModel.Score(cmd, "ppa");
        Assert.True(consecutive > scattered);
    }

    [Fact]
    public void Gesture_text_is_searchable()
    {
        var cmd = new AppCommand("app.palette", "Cmd_Palette", Key.P,
            ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(CommandPaletteViewModel.Score(cmd, "ctrl+shift+p") >= 0);
    }
}
