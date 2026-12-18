using Folio.Core.Abstractions;
using Folio.Core.Services;
using Xunit;

namespace Folio.Core.Tests;

public sealed class CommandHistoryTests
{
    private sealed class AddCommand(List<int> target, int value, bool mergeable = false) : IUndoableCommand
    {
        public int Value { get; private set; } = value;
        public string Description => $"Add {Value}";

        public void Execute() => target.Add(Value);

        public void Undo() => target.RemoveAt(target.Count - 1);

        public bool TryMergeWith(IUndoableCommand next)
        {
            if (!mergeable || next is not AddCommand other)
                return false;

            target[^1] += Value;
            target.RemoveAt(target.Count - 2);
            Value += other.Value;
            return true;
        }
    }

    [Fact]
    public void Execute_Undo_Redo_MaintainsExpectedState()
    {
        var list = new List<int>();
        var history = new CommandHistory();

        history.Execute(new AddCommand(list, 10));
        history.Execute(new AddCommand(list, 20));
        Assert.Equal([10, 20], list);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);

        Assert.True(history.Undo());
        Assert.Equal([10], list);
        Assert.True(history.CanRedo);

        Assert.True(history.Redo());
        Assert.Equal([10, 20], list);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void ExecuteAfterUndo_ClearsRedoStack()
    {
        var list = new List<int>();
        var history = new CommandHistory();

        history.Execute(new AddCommand(list, 1));
        history.Execute(new AddCommand(list, 2));
        history.Undo();
        history.Execute(new AddCommand(list, 3));

        Assert.Equal([1, 3], list);
        Assert.False(history.CanRedo);
        Assert.False(history.Redo());
    }

    [Fact]
    public void MaxDepth_EvictsOldestCommand()
    {
        var list = new List<int>();
        var history = new CommandHistory(maxDepth: 2);

        history.Execute(new AddCommand(list, 1));
        history.Execute(new AddCommand(list, 2));
        history.Execute(new AddCommand(list, 3));

        Assert.Equal(2, history.UndoCount);
        history.Undo();
        history.Undo();
        Assert.False(history.CanUndo);
        Assert.Equal([1], list);
    }

    [Fact]
    public void MergeableCommands_CoalesceIntoSingleUndoStep()
    {
        var list = new List<int>();
        var history = new CommandHistory();

        history.Execute(new AddCommand(list, 5, mergeable: true));
        history.Execute(new AddCommand(list, 3, mergeable: true));

        Assert.Equal([8], list);
        Assert.Equal(1, history.UndoCount);

        history.Undo();
        Assert.Empty(list);
    }
}
