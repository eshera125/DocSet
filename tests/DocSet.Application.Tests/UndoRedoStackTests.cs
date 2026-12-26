using DocSet.Application.Grid;

namespace DocSet.Application.Tests;

public class UndoRedoStackTests
{
    [Fact]
    public void Undo_and_redo_follow_lifo_order()
    {
        var log = new List<string>();
        var stack = new UndoRedoStack();
        stack.Push(new DelegateAction("1", () => log.Add("undo1"), () => log.Add("redo1")));
        stack.Push(new DelegateAction("2", () => log.Add("undo2"), () => log.Add("redo2")));

        Assert.Equal("2", stack.UndoDescription);
        Assert.True(stack.Undo());
        Assert.True(stack.Undo());
        Assert.False(stack.Undo());
        Assert.True(stack.Redo());
        Seq.Equal(["undo2", "undo1", "redo1"], log);
        Assert.Equal("1", stack.UndoDescription);
        Assert.Equal("2", stack.RedoDescription);
    }

    [Fact]
    public void New_action_clears_redo()
    {
        var stack = new UndoRedoStack();
        stack.Push(new DelegateAction("1", () => { }, () => { }));
        stack.Undo();
        Assert.True(stack.CanRedo);
        stack.Push(new DelegateAction("2", () => { }, () => { }));
        Assert.False(stack.CanRedo);
    }

    [Fact]
    public void Capacity_drops_oldest()
    {
        var stack = new UndoRedoStack(capacity: 3);
        for (int i = 1; i <= 5; i++)
        {
            int k = i;
            stack.Push(new DelegateAction(k.ToString(), () => { }, () => { }));
        }

        Assert.Equal(3, stack.UndoCount);
        stack.Undo();
        stack.Undo();
        Assert.Equal("3", stack.UndoDescription);
    }

    [Fact]
    public void Composite_undoes_in_reverse_order()
    {
        var log = new List<string>();
        var composite = new CompositeAction("c",
        [
            new DelegateAction("a", () => log.Add("-a"), () => log.Add("+a")),
            new DelegateAction("b", () => log.Add("-b"), () => log.Add("+b")),
        ]);
        composite.Undo();
        composite.Redo();
        Seq.Equal(["-b", "-a", "+a", "+b"], log);
    }

    [Fact]
    public void Changed_event_is_raised()
    {
        int changes = 0;
        var stack = new UndoRedoStack();
        stack.Changed += (_, _) => changes++;
        stack.Push(new DelegateAction("1", () => { }, () => { }));
        stack.Undo();
        stack.Redo();
        stack.Clear();
        Assert.Equal(4, changes);
    }
}
