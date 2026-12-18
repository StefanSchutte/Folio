namespace Folio.Core.Abstractions;

/// <summary>
/// A reversible edit operation managed by <see cref="ICommandHistory"/>.
/// </summary>
public interface IUndoableCommand
{
    string Description { get; }
    void Execute();
    void Undo();

    /// <summary>
    /// Optionally absorbs a consecutive similar command (e.g., continuous drag or typing)
    /// so Undo reverts the whole gesture as a single step.
    /// </summary>
    bool TryMergeWith(IUndoableCommand following) => false;
}

/// <summary>
/// Shared undo/redo history stack used by all document modules.
/// </summary>
public interface ICommandHistory
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    string? UndoDescription { get; }
    string? RedoDescription { get; }
    int UndoCount { get; }
    int RedoCount { get; }

    event EventHandler? Changed;

    void Execute(IUndoableCommand command);
    bool Undo();
    bool Redo();
    void Clear();
}
