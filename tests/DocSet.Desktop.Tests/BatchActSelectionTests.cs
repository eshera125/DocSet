using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Tests;

public sealed class BatchActSelectionTests
{
    [Fact]
    public void ReordersIncludedRowsAndPreservesSelectionWhenHiddenRowsAreIncludedLater()
    {
        var first = new BatchActChoice(Guid.NewGuid(), "Первый", true, true);
        var excluded = new BatchActChoice(Guid.NewGuid(), "Исключённый", true, false);
        var third = new BatchActChoice(Guid.NewGuid(), "Третий", true, true);
        var hidden = new BatchActChoice(Guid.NewGuid(), "За пределами фильтра", false, false);
        var selection = new BatchActSelection([first, excluded, third, hidden]);

        selection.Move(third, -1);
        Assert.Equal(new[] { third.Id, first.Id }, selection.SelectedIds());
        hidden.Included = true;
        Assert.Equal(new[] { third.Id, first.Id, hidden.Id }, selection.SelectedIds());
        third.Included = false;
        Assert.Equal(new[] { first.Id, hidden.Id }, selection.SelectedIds());
    }
}
