using System.Windows.Input;
using LuaTools.Presentation.Services;
using Xunit;

namespace LuaTools.Tests;

// UX-KEY-001/004: central shortcut registry — dispatch, context scoping,
// conflict detection, gesture formatting. Pure logic, no WPF window needed.
public class ShortcutServiceTests
{
    private static AppCommand Cmd(string id, Key key = Key.F5, ModifierKeys mods = ModifierKeys.None,
        string? context = null, Func<bool>? can = null, Func<Task>? exec = null) =>
        new(id, "Cmd_Refresh", key, mods, context, CanExecute: can, Execute: exec);

    [Fact]
    public async Task Global_command_fires_anywhere()
    {
        var s = new ShortcutService();
        var ran = false;
        s.Register(Cmd("a", exec: () => { ran = true; return Task.CompletedTask; }));
        Assert.True(s.TryHandle(Key.F5, ModifierKeys.None));
        await Task.Delay(50); // RunSafelyAsync is fire-and-forget
        Assert.True(ran);
    }

    [Fact]
    public async Task Page_command_only_fires_in_its_context()
    {
        var s = new ShortcutService();
        var ran = false;
        s.Register(Cmd("page.refresh", context: "BuildsView",
            exec: () => { ran = true; return Task.CompletedTask; }));

        s.SetActiveContext("ManageView");
        Assert.False(s.TryHandle(Key.F5, ModifierKeys.None));
        Assert.False(ran);

        s.SetActiveContext("BuildsView");
        Assert.True(s.TryHandle(Key.F5, ModifierKeys.None));
        await Task.Delay(50);
        Assert.True(ran);
    }

    [Fact]
    public void Same_gesture_same_scope_throws()
    {
        var s = new ShortcutService();
        s.Register(Cmd("a", Key.F5));
        Assert.Throws<InvalidOperationException>(() => s.Register(Cmd("b", Key.F5)));
    }

    [Fact]
    public void Same_gesture_different_page_scopes_is_allowed()
    {
        var s = new ShortcutService();
        s.Register(Cmd("a", Key.F5, context: "BuildsView"));
        s.Register(Cmd("b", Key.F5, context: "FixesView")); // disjoint contexts — fine
        Assert.Equal(2, s.Commands.Count);
    }

    [Fact]
    public void Same_gesture_page_vs_global_conflicts()
    {
        var s = new ShortcutService();
        s.Register(Cmd("global", Key.F5));
        Assert.Throws<InvalidOperationException>(() => s.Register(Cmd("page", Key.F5, context: "BuildsView")));
    }

    [Fact]
    public void ReRegistering_same_id_replaces()
    {
        var s = new ShortcutService();
        s.Register(Cmd("a", Key.F5));
        s.Register(Cmd("a", Key.F6)); // same id — replaces, no conflict
        Assert.Single(s.Commands);
        Assert.Equal(Key.F6, s.Commands[0].Gesture);
    }

    [Fact]
    public void Disabled_command_does_not_fire()
    {
        var s = new ShortcutService();
        var ran = false;
        s.Register(Cmd("a", can: () => false, exec: () => { ran = true; return Task.CompletedTask; }));
        Assert.False(s.TryHandle(Key.F5, ModifierKeys.None));
        Assert.False(ran);
    }

    [Fact]
    public async Task Modifier_mismatch_does_not_fire()
    {
        var s = new ShortcutService();
        var ran = false;
        s.Register(Cmd("a", mods: ModifierKeys.Control, exec: () => { ran = true; return Task.CompletedTask; }));
        Assert.False(s.TryHandle(Key.F5, ModifierKeys.None));   // plain F5 — no
        Assert.True(s.TryHandle(Key.F5, ModifierKeys.Control)); // Ctrl+F5 — yes
        await Task.Delay(50);
        Assert.True(ran);
    }

    [Fact]
    public void Unregister_removes_command()
    {
        var s = new ShortcutService();
        s.Register(Cmd("a"));
        s.Unregister("a");
        Assert.Empty(s.Commands);
        Assert.False(s.TryHandle(Key.F5, ModifierKeys.None));
    }

    [Fact]
    public void PaletteCommands_includes_globals_and_active_context_only()
    {
        var s = new ShortcutService();
        s.Register(Cmd("g", Key.F1));
        s.Register(Cmd("b", Key.F5, context: "BuildsView"));
        s.Register(Cmd("f", Key.F5, context: "FixesView"));
        s.SetActiveContext("BuildsView");
        var ids = s.PaletteCommands(s.ActiveContext).Select(c => c.Id).OrderBy(x => x).ToList();
        Assert.Equal(["b", "g"], ids);
    }

    [Fact]
    public void FormatGesture_renders_modifiers()
    {
        Assert.Equal("Ctrl+Shift+P", ShortcutService.FormatGesture(Key.P, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal("F1", ShortcutService.FormatGesture(Key.F1, ModifierKeys.None));
        Assert.Equal("Alt+Left", ShortcutService.FormatGesture(Key.Left, ModifierKeys.Alt));
    }

    [Fact]
    public void Context_changed_event_fires_on_switch()
    {
        var s = new ShortcutService();
        var fired = 0;
        s.ContextChanged += (_, _) => fired++;
        s.SetActiveContext("BuildsView");
        s.SetActiveContext("BuildsView"); // same — no event
        s.SetActiveContext("FixesView");
        Assert.Equal(2, fired);
    }
}
