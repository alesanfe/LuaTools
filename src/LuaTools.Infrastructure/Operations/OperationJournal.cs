using System.Collections.Generic;
using System.Linq;

namespace LuaTools.Infrastructure.Operations;

/// <summary>
/// DEBT-004: live handle for one running operation. Every transition rewrites the journal
/// atomically and synchronously before returning, so the on-disk state is never behind the
/// process state by more than the step currently executing.
/// </summary>
public sealed class OperationJournal
{
    private readonly object _gate = new();
    private readonly OperationJournalStore _store;
    private OperationRecord _record;
    private bool _terminal;

    internal OperationJournal(OperationJournalStore store, OperationRecord record)
    {
        _store = store;
        _record = record;
    }

    public string Id => _record.Id;

    public void StepDone(string name) => SetStep(name, "done");

    public void StepFailed(string name) => SetStep(name, "failed");

    public void Complete() => SetState("completed", null);

    public void Fail(string error) => SetState("failed", error);

    private void SetStep(string name, string state)
    {
        lock (_gate)
        {
            if (_terminal) return;
            List<OperationStep> steps = _record.Steps
                .Select(st => string.Equals(st.Name, name, System.StringComparison.Ordinal) ? st with { State = state } : st)
                .ToList();
            _record = _record with { Steps = steps };
            _store.Write(_record);
        }
    }

    private void SetState(string state, string? error)
    {
        lock (_gate)
        {
            if (_terminal) return;
            _terminal = true;
            _record = _record with { State = state, Error = error };
            _store.Write(_record);
            _store.Release(_record.Id);
        }
    }
}
