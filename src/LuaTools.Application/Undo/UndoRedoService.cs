namespace LuaTools.Application.Undo;

/// <summary>One reversible user action. Undo/Redo run synchronously on the UI
/// thread — pushers capture the minimal state (ids, labels) at commit time so the
/// delegates stay valid across navigation and vault refreshes.</summary>
public sealed record UndoableOperation(string Description, Action Undo, Action Redo);

/// <summary>
/// UX-UNDO-001: bounded undo/redo stack shared by the whole app (Ctrl+Z / Ctrl+Y).
/// New pushes clear the redo stack — standard editor semantics. <see cref="Changed"/>
/// lets views refresh CanExecute state; descriptions feed future undo-history UI.
/// Not thread-safe: UI-thread only by contract (all callers are VMs/commands).
/// </summary>
public sealed class UndoRedoService
{
    private const int MaxDepth = 100;

    private readonly List<UndoableOperation> _undo = [];
    private readonly List<UndoableOperation> _redo = [];

    public event EventHandler? Changed;

    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public string? UndoDescription => _undo.Count > 0 ? _undo[^1].Description : null;
    public string? RedoDescription => _redo.Count > 0 ? _redo[^1].Description : null;

    public void Push(UndoableOperation operation)
    {
        _undo.Add(operation);
        if (_undo.Count > MaxDepth) _undo.RemoveAt(0);
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool TryUndo()
    {
        if (_undo.Count == 0) return false;
        var op = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        op.Undo();
        _redo.Add(op);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool TryRedo()
    {
        if (_redo.Count == 0) return false;
        var op = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        op.Redo();
        _undo.Add(op);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Drop history (e.g. on sign-out or vault reset).</summary>
    public void Clear()
    {
        if (_undo.Count == 0 && _redo.Count == 0) return;
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
