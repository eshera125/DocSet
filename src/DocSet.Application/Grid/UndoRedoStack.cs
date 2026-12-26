namespace DocSet.Application.Grid;

/// <summary>Отменяемое действие. Не универсальная история команд — только правки таблицы.</summary>
public interface IUndoableAction
{
    string Description { get; }

    void Undo();

    void Redo();
}

/// <summary>Стек отмены/повтора с ограничением глубины.</summary>
public sealed class UndoRedoStack
{
    private readonly LinkedList<IUndoableAction> _undo = new();
    private readonly Stack<IUndoableAction> _redo = new();
    private List<IUndoableAction>? _group;

    public UndoRedoStack(int capacity = 200)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public int UndoCount => _undo.Count;

    public int RedoCount => _redo.Count;

    public string? UndoDescription => _undo.Last?.Value.Description;

    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    public event EventHandler? Changed;

    public void Push(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_group is not null)
        {
            _group.Add(action);
            return;
        }
        _undo.AddLast(action);
        while (_undo.Count > Capacity)
        {
            _undo.RemoveFirst();
        }

        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public T Group<T>(string description, Func<T> edit, Action refresh)
    {
        if (_group is not null) return edit();
        var actions = new List<IUndoableAction>();
        _group = actions;
        T result;
        try
        {
            result = edit();
        }
        catch
        {
            new CompositeAction(description, actions).Undo();
            refresh();
            throw;
        }
        finally
        {
            _group = null;
        }

        if (actions.Count > 0)
        {
            var group = new CompositeAction(description, actions);
            Push(new DelegateAction(description,
                () => { try { group.Undo(); } finally { refresh(); } },
                () => { try { group.Redo(); } finally { refresh(); } }));
        }
        return result;
    }

    public bool Undo()
    {
        if (_undo.Last is null)
        {
            return false;
        }

        var action = _undo.Last.Value;
        CellReplay.Run(() =>
        {
            CellReplay.ApplyPart(action.Undo, action.Redo);
            _undo.RemoveLast();
            _redo.Push(action);
            CellReplay.OnRollback(() => { _redo.Pop(); _undo.AddLast(action); });
            RaiseReplayChanged();
        });

        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            return false;
        }

        var action = _redo.Peek();
        CellReplay.Run(() =>
        {
            CellReplay.ApplyPart(action.Redo, action.Undo);
            _redo.Pop();
            _undo.AddLast(action);
            CellReplay.OnRollback(() => { _undo.RemoveLast(); _redo.Push(action); });
            RaiseReplayChanged();
        });

        return true;
    }

    private void RaiseReplayChanged()
    {
        if (Changed is { } changed) CellReplay.Notify(() => changed(this, EventArgs.Empty));
    }

    internal sealed record Snapshot(IUndoableAction[] Undo, IUndoableAction[] Redo);

    internal Snapshot Capture() => new(_undo.ToArray(), _redo.Reverse().ToArray());

    internal void Restore(Snapshot snapshot)
    {
        _undo.Clear();
        _redo.Clear();
        foreach (var action in snapshot.Undo) _undo.AddLast(action);
        foreach (var action in snapshot.Redo) _redo.Push(action);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Составное действие: отмена в обратном порядке, повтор — в прямом.</summary>
public sealed class CompositeAction(string description, IReadOnlyList<IUndoableAction> parts) : IUndoableAction
{
    public string Description { get; } = description;

    public IReadOnlyList<IUndoableAction> Parts { get; } = parts;

    public void Undo() => CellReplay.Run(() =>
    {
        for (int i = Parts.Count - 1; i >= 0; i--)
        {
            var part = Parts[i];
            CellReplay.ApplyPart(part.Undo, part.Redo);
        }
        CellReplay.CoverPart();
    });

    public void Redo() => CellReplay.Run(() =>
    {
        foreach (var part in Parts)
        {
            CellReplay.ApplyPart(part.Redo, part.Undo);
        }
        CellReplay.CoverPart();
    });
}

/// <summary>Действие из двух делегатов (для тестов и простых случаев).</summary>
public sealed class DelegateAction(string description, Action undo, Action redo) : IUndoableAction
{
    public string Description { get; } = description;

    public void Undo() => undo();

    public void Redo() => redo();
}
