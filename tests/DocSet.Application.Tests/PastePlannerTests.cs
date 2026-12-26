using DocSet.Application.Grid;

namespace DocSet.Application.Tests;

public class PastePlannerTests
{
    private static readonly Func<int, bool> AllEditable = _ => true;

    [Fact]
    public void Rectangle_is_placed_from_top_left_of_selection()
    {
        var data = TsvParser.Parse("a\tb\r\nc\td\r\n");
        var plan = PastePlanner.Plan(data, [new(5, 3), new(4, 2), new(4, 3), new(5, 2)], rowCount: 10, columnCount: 6, AllEditable);

        Assert.Equal(0, plan.RowsToAdd);
        Seq.Equal(
            [new CellAssignment(4, 2, "a"), new CellAssignment(4, 3, "b"), new CellAssignment(5, 2, "c"), new CellAssignment(5, 3, "d")],
            plan.Assignments);
    }

    [Fact]
    public void Sparse_selection_protects_unselected_cells_and_prevents_appending()
    {
        var plan = PastePlanner.Plan(TsvParser.Parse("a\tb\r\nc\td\r\ne\tf"), [new(0, 0), new(1, 1)], 2, 2, AllEditable);
        Seq.Equal([new CellAssignment(0, 0, "a"), new CellAssignment(1, 1, "d")], plan.Assignments);
        Assert.Equal(0, plan.RowsToAdd);
        Assert.Equal(1, plan.TruncatedRows);
    }

    [Fact]
    public void Append_into_protected_column_does_not_create_blank_rows()
    {
        var plan = PastePlanner.Plan(TsvParser.Parse("a\r\nb"), [new(2, 0)], 2, 1, _ => false);
        Assert.Empty(plan.Assignments);
        Assert.Equal(0, plan.RowsToAdd);
        Assert.Equal(2, plan.SkippedReadOnlyCells);
    }

    [Fact]
    public void Rows_beyond_the_end_become_new_rows()
    {
        var data = TsvParser.Parse("1\r\n2\r\n3\r\n4\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(8, 0)], rowCount: 10, columnCount: 3, AllEditable);

        Assert.Equal(2, plan.RowsToAdd);
        Assert.Equal(4, plan.Assignments.Count);
        Assert.Equal(11, plan.Assignments[^1].Row);
    }

    [Fact]
    public void Rows_beyond_the_end_are_dropped_when_adding_is_not_allowed()
    {
        var data = TsvParser.Parse("1\r\n2\r\n3\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(9, 0)], rowCount: 10, columnCount: 3, AllEditable, allowAddRows: false);

        Assert.Equal(0, plan.RowsToAdd);
        Assert.Equal(2, plan.TruncatedRows);
        Assert.Single(plan.Assignments);
    }

    [Fact]
    public void Columns_beyond_the_right_edge_are_truncated()
    {
        var data = TsvParser.Parse("a\tb\tc\td\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(0, 4)], rowCount: 3, columnCount: 6, AllEditable);

        Assert.Equal(2, plan.TruncatedColumns);
        Seq.Equal([new CellAssignment(0, 4, "a"), new CellAssignment(0, 5, "b")], plan.Assignments);
    }

    [Fact]
    public void Single_cell_fills_every_selected_cell()
    {
        var data = TsvParser.Parse("Готов\r\n");
        GridCell[] selection = [new(0, 1), new(1, 1), new(2, 1), new(7, 4)];
        var plan = PastePlanner.Plan(data, selection, rowCount: 10, columnCount: 6, AllEditable);

        Assert.True(plan.IsFill);
        Assert.Equal(4, plan.Assignments.Count);
        Assert.All(plan.Assignments, a => Assert.Equal("Готов", a.Text));
        Assert.Equal(0, plan.RowsToAdd);
    }

    [Fact]
    public void Single_cell_into_single_cell_is_a_normal_paste()
    {
        var plan = PastePlanner.Plan(TsvParser.Parse("x"), [new GridCell(3, 3)], 10, 6, AllEditable);
        Assert.False(plan.IsFill);
        Seq.Equal([new CellAssignment(3, 3, "x")], plan.Assignments);
    }

    [Fact]
    public void Read_only_columns_are_skipped()
    {
        var data = TsvParser.Parse("a\tb\tc\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(0, 0)], 5, 5, c => c != 1);

        Assert.Equal(1, plan.SkippedReadOnlyCells);
        Seq.Equal([new CellAssignment(0, 0, "a"), new CellAssignment(0, 2, "c")], plan.Assignments);
    }

    [Fact]
    public void Ragged_rows_do_not_overwrite_missing_cells()
    {
        var data = TsvParser.Parse("a\tb\r\nc\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(0, 0)], 5, 5, AllEditable);
        Assert.Equal(3, plan.Assignments.Count);
        Assert.DoesNotContain(plan.Assignments, a => a.Row == 1 && a.Column == 1);
    }

    [Fact]
    public void Empty_clipboard_or_selection_gives_empty_plan()
    {
        Assert.Empty(PastePlanner.Plan(TsvParser.Parse(""), [new GridCell(0, 0)], 5, 5, AllEditable).Assignments);
        Assert.Empty(PastePlanner.Plan(TsvParser.Parse("a"), [], 5, 5, AllEditable).Assignments);
    }

    [Fact]
    public void Paste_into_empty_table_adds_all_rows()
    {
        var data = TsvParser.Parse("a\r\nb\r\n");
        var plan = PastePlanner.Plan(data, [new GridCell(0, 0)], rowCount: 0, columnCount: 3, AllEditable);
        Assert.Equal(2, plan.RowsToAdd);
    }
}
