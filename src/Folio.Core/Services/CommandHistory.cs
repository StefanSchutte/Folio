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
        _redoStack.Clear();

        if (_undoStack.Last is { } last && last.Value.TryMergeWith(command))
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _undoStack.AddLast(command);
        while (_undoStack.Count > _maxDepth)
        {
            _undoStack.RemoveFirst();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undoStack.Last is not { } last)
            return false;

        var command = last.Value;
        _undoStack.RemoveLast();
        command.Undo();
        _redoStack.Push(command);

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
            return false;

        var command = _redoStack.Pop();
        command.Execute();
        _undoStack.AddLast(command);

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        if (_undoStack.Count == 0 && _redoStack.Count == 0)
            return;

        _undoStack.Clear();
        _redoStack.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
