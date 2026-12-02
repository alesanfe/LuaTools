using LuaTools.Application.Undo;
using Xunit;

namespace LuaTools.Tests;

/// <summary>UX-UNDO-001: stack semantics — LIFO undo, redo invalidation on new push,
/// depth bound, and the Changed notification contract.</summary>
public class UndoRedoServiceTests
{
    [Fact]
    public void Push_Undo_Restores_State_And_Moves_To_Redo()
    {
        var s = new UndoRedoService();
        int value = 1;
        s.Push(new UndoableOperation("set 2",
            () => value = 1, () => value = 2));
        value = 2; // the "committed" change the op describes

        Assert.True(s.TryUndo());
        Assert.Equal(1, value);
        Assert.Equal(0, s.UndoCount);
        Assert.Equal(1, s.RedoCount);

        Assert.True(s.TryRedo());
        Assert.Equal(2, value);
        Assert.Equal(1, s.UndoCount);
        Assert.Equal(0, s.RedoCount);
    }

    [Fact]
    public void New_Push_Clears_Redo_Stack()
    {
        var s = new UndoRedoService();
        s.Push(new UndoableOperation("a", () => { }, () => { }));
        Assert.True(s.TryUndo());
        Assert.Equal(1, s.RedoCount);

        s.Push(new UndoableOperation("b", () => { }, () => { }));
        Assert.Equal(0, s.RedoCount);
        Assert.Equal(1, s.UndoCount);
    }

    [Fact]
    public void TryUndo_TryRedo_On_Empty_Are_NoOps()
    {
        var s = new UndoRedoService();
        Assert.False(s.TryUndo());
        Assert.False(s.TryRedo());
        Assert.Null(s.UndoDescription);
        Assert.Null(s.RedoDescription);
    }

    [Fact]
    public void Depth_Is_Bounded_At_100()
    {
        var s = new UndoRedoService();
        for (int i = 0; i < 150; i++)
            s.Push(new UndoableOperation($"op{i}", () => { }, () => { }));
        Assert.Equal(100, s.UndoCount);
        Assert.Equal("op149", s.UndoDescription); // newest on top
    }

    [Fact]
    public void Clear_Empties_Both_Stacks()
    {
        var s = new UndoRedoService();
        s.Push(new UndoableOperation("a", () => { }, () => { }));
        s.TryUndo();
        s.Clear();
        Assert.Equal(0, s.UndoCount);
        Assert.Equal(0, s.RedoCount);
        Assert.False(s.TryUndo());
        Assert.False(s.TryRedo());
    }

    [Fact]
    public void Changed_Fires_On_Every_Mutation()
    {
        var s = new UndoRedoService();
        int fired = 0;
        s.Changed += (_, _) => fired++;
        s.Push(new UndoableOperation("a", () => { }, () => { }));
        s.TryUndo();
        s.TryRedo();
        Assert.Equal(3, fired);
    }
}
