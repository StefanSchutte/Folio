using Folio.Core.Abstractions;

namespace Folio.Core.Services;

/// <summary>
/// Bounded undo/redo stack with optional command merging (coalescing).
/// </summary>
public sealed class CommandHistory : ICommandHistory
{
    private readonly LinkedList<IUndoableCommand> _undoStack = new();
    private readonly Stack<IUndoableCommand> _redoStack = new();
    private readonly int _maxDepth;

    public CommandHistory(int maxDepth = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        _maxDepth = maxDepth;
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public string? UndoDescription => _undoStack.Last?.Value.Description;
    public string? RedoDescription => _redoStack.Count > 0 ? _redoStack.Peek().Description : null;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public event EventHandler? Changed;

    public void Execute(IUndoableCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Execute();
        ClearRedoStack();

        if (_undoStack.Last is { } last && last.Value.TryMergeWith(command))
        {
            if (command is IDisposable mergedDisposable)
                mergedDisposable.Dispose();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _undoStack.AddLast(command);
        while (_undoStack.Count > _maxDepth)
        {
            var evicted = _undoStack.First!.Value;
            _undoStack.RemoveFirst();
            if (evicted is IDisposable d)
                d.Dispose();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undoStack.Last is not { } last)
            return false;

        var command = last.Value;
        command.Undo();
        _undoStack.RemoveLast();
        _redoStack.Push(command);

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
            return false;

        var command = _redoStack.Peek();
        command.Execute();
        _redoStack.Pop();
        _undoStack.AddLast(command);

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        if (_undoStack.Count == 0 && _redoStack.Count == 0)
            return;

        foreach (var cmd in _undoStack)
        {
            if (cmd is IDisposable d)
                d.Dispose();
        }
        _undoStack.Clear();
        ClearRedoStack();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ClearRedoStack()
    {
        while (_redoStack.Count > 0)
        {
            if (_redoStack.Pop() is IDisposable d)
                d.Dispose();
        }
    }
}
