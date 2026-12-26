using DocSet.Application.Grid;
using DocSet.Application.Acts;
using DocSet.Application.Poc;

namespace DocSet.Application.Tests;

public class ActGridEditorTests
{
    private static readonly string[] Keys = ActColumns.All.Select(c => c.Key).ToArray();

    private static int Col(string key) => Array.IndexOf(Keys, key);

    private static ActGridEditor CreateEditor(int rows)
    {
        var editor = new ActGridEditor();
        editor.Load(TestDataGenerator.Generate(rows, seed: 7));
        return editor;
    }

    [Fact]
    public void Paste_rectangle_replaces_values_and_is_undoable()
    {
        var editor = CreateEditor(20);
        var view = editor.Rows.ToList();
        string before = view[3].WorkName;

        var result = editor.Paste("Работа А\tУчасток А\r\nРабота Б\tУчасток Б\r\n", view, Keys, [new GridCell(3, Col(ColumnKeys.WorkName))]);

        Assert.Equal(4, result.CellsWritten);
        Assert.Equal(0, result.RowsAdded);
        Assert.Equal("Работа А", view[3].WorkName);
        Assert.Equal("Участок Б", view[4].Location);

        editor.Undo();
        Assert.Equal(before, view[3].WorkName);
        editor.Redo();
        Assert.Equal("Работа А", view[3].WorkName);
    }

    [Fact]
    public void Paste_beyond_the_end_adds_rows_and_undo_removes_them()
    {
        var editor = CreateEditor(10);
        var view = editor.Rows.ToList();
        var text = string.Concat(Enumerable.Range(1, 5).Select(i => $"Новая {i}\r\n"));

        var result = editor.Paste(text, view, Keys, [new GridCell(8, Col(ColumnKeys.WorkName))]);

        Assert.Equal(3, result.RowsAdded);
        Assert.Equal(13, editor.Rows.Count);
        Assert.Equal("Новая 5", editor.Rows[12].WorkName);
        Assert.Equal(ActRow.DefaultStatus, editor.Rows[12].Status);

        editor.Undo();
        Assert.Equal(10, editor.Rows.Count);
        Assert.Equal(view[8].WorkName, editor.Rows[8].WorkName);
        Assert.NotEqual("Новая 1", editor.Rows[8].WorkName);

        editor.Redo();
        Assert.Equal(13, editor.Rows.Count);
        Assert.Equal("Новая 1", editor.Rows[8].WorkName);
    }

    [Fact]
    public void Bad_cells_do_not_stop_the_paste()
    {
        var editor = CreateEditor(5);
        var view = editor.Rows.ToList();
        // Объём, Дата начала, Дата окончания, Статус
        string text = "много\t32.13.2026\t01.05.2026\tУтверждён\r\n12,5\t01.04.2026\t02.04.2026\tГотов\r\n";
        var result = editor.Paste(text, view, Keys, [new GridCell(0, Col(ColumnKeys.Volume))]);

        Assert.Equal(1, result.Rejected);   // «Утверждён» нет в списке статусов
        Assert.Equal(2, result.Invalid);    // «много» и «32.13.2026» записаны и подсвечены
        Assert.Equal("много", view[0].VolumeText);
        Assert.Null(view[0].Volume);
        Assert.NotNull(view[0].VolumeError);
        Assert.NotNull(view[0].StartDateError);
        Assert.Equal(12.5m, view[1].Volume);
        Assert.Equal("Готов", view[1].Status);
        Assert.NotEmpty(result.Messages);
    }

    [Fact]
    public void Undo_restores_invalid_raw_text()
    {
        var editor = CreateEditor(3);
        var row = editor.Rows[0];
        row.VolumeText = "абв";
        row.VolumeText = "10";
        editor.Undo();
        Assert.Equal("абв", row.VolumeText);
        Assert.NotNull(row.VolumeError);
    }

    [Fact]
    public void User_edits_are_recorded_one_per_change()
    {
        var editor = CreateEditor(3);
        var row = editor.Rows[1];
        string original = row.WorkName;
        row.WorkName = "Правка 1";
        row.WorkName = "Правка 2";
        row.WorkName = "Правка 2"; // без изменения — без записи

        Assert.Equal(2, editor.History.UndoCount);
        editor.Undo();
        Assert.Equal("Правка 1", row.WorkName);
        editor.Undo();
        Assert.Equal(original, row.WorkName);
    }

    [Fact]
    public void Single_value_fills_selection()
    {
        var editor = CreateEditor(10);
        var view = editor.Rows.ToList();
        int status = Col(ColumnKeys.Status);
        var selection = Enumerable.Range(0, 10).Select(r => new GridCell(r, status)).ToArray();

        var result = editor.Paste("подписан\r\n", view, Keys, selection);

        Assert.True(result.IsFill);
        Assert.All(view, r => Assert.Equal("Подписан", r.Status));
        editor.Undo();
        Assert.Contains(view, r => r.Status != "Подписан");
    }

    [Fact]
    public void Copy_produces_rectangle_with_blanks_for_unselected_cells()
    {
        var editor = CreateEditor(5);
        var view = editor.Rows.ToList();
        int name = Col(ColumnKeys.WorkName);
        int loc = Col(ColumnKeys.Location);
        string text = editor.Copy(view, Keys, [new GridCell(0, name), new GridCell(2, loc)], out int rows, out int cols);

        Assert.Equal(3, rows);
        Assert.Equal(2, cols);
        var parsed = TsvParser.Parse(text);
        Assert.Equal(3, parsed.Count);
        Assert.All(parsed, p => Assert.Equal(2, p.Length));
        Assert.Equal(view[0].WorkName, parsed[0][0]);
        Assert.Equal(string.Empty, parsed[0][1]);
        Assert.Equal(view[2].Location, parsed[2][1]);
    }

    [Fact]
    public void Copy_then_paste_round_trips_all_columns()
    {
        var source = CreateEditor(50);
        var view = source.Rows.ToList();
        var all = Enumerable.Range(0, view.Count).SelectMany(r => Enumerable.Range(0, Keys.Length).Select(c => new GridCell(r, c))).ToArray();
        string text = source.Copy(view, Keys, all, out _, out _);

        var target = new ActGridEditor();
        target.Load([new ActRow()]);
        target.Paste(text, target.Rows.ToList(), Keys, [new GridCell(0, 0)]);

        Assert.Equal(50, target.Rows.Count);
        for (int r = 0; r < 50; r++)
        {
            foreach (var key in Keys)
            {
                Assert.Equal(view[r].GetCellText(key), target.Rows[r].GetCellText(key));
            }
        }
    }

    [Fact]
    public void Clear_cells_and_undo()
    {
        var editor = CreateEditor(4);
        var view = editor.Rows.ToList();
        string name = view[0].WorkName;
        int n = editor.ClearCells(view, Keys, [new GridCell(0, Col(ColumnKeys.WorkName)), new GridCell(0, Col(ColumnKeys.Volume)), new GridCell(0, Col(ColumnKeys.IsSelected))]);

        Assert.True(n >= 2);
        Assert.Equal(string.Empty, view[0].WorkName);
        Assert.NotNull(view[0].WorkNameError); // обязательное поле подсвечено
        Assert.Null(view[0].Volume);
        Assert.False(view[0].IsSelected);
        editor.Undo();
        Assert.Equal(name, view[0].WorkName);
    }

    [Fact]
    public void Fill_down_copies_top_value()
    {
        var editor = CreateEditor(6);
        var view = editor.Rows.ToList();
        int unit = Col(ColumnKeys.Unit);
        view[1].Unit = "м3";
        editor.FillDown(view, Keys, Enumerable.Range(1, 4).Select(r => new GridCell(r, unit)).ToArray());
        Assert.All(view.Skip(1).Take(4), r => Assert.Equal("м3", r.Unit));
    }

    [Fact]
    public void Mass_status_change_and_undo()
    {
        var editor = CreateEditor(100);
        var before = editor.Rows.Select(r => r.Status).ToArray();
        int changed = editor.SetStatus(editor.Rows.ToArray(), "отменён");

        Assert.Equal(before.Count(s => s != "Отменён"), changed);
        Assert.All(editor.Rows, r => Assert.Equal("Отменён", r.Status));
        editor.Undo();
        Seq.Equal(before, editor.Rows.Select(r => r.Status));
    }

    [Fact]
    public void Delete_many_rows_and_undo_restores_positions()
    {
        var editor = CreateEditor(100);
        var ids = editor.Rows.Select(r => r.Id).ToArray();
        var toDelete = editor.Rows.Where((_, i) => i % 3 == 0).ToArray();

        Assert.Equal(toDelete.Length, editor.DeleteRows(toDelete));
        Assert.Equal(100 - toDelete.Length, editor.Rows.Count);
        editor.Undo();
        Seq.Equal(ids, editor.Rows.Select(r => r.Id));
        editor.Redo();
        Assert.Equal(100 - toDelete.Length, editor.Rows.Count);
    }

    [Fact]
    public void Duplicate_inserts_copies_after_last_selected()
    {
        var editor = CreateEditor(10);
        var picked = new[] { editor.Rows[5], editor.Rows[2] };
        var clones = editor.DuplicateRows(picked);

        Assert.Equal(12, editor.Rows.Count);
        Assert.Same(clones[0], editor.Rows[6]);
        Assert.Same(clones[1], editor.Rows[7]);
        Assert.Equal(editor.Rows[2].WorkName, clones[0].WorkName);
        Assert.NotEqual(editor.Rows[2].Id, clones[0].Id);
        editor.Undo();
        Assert.Equal(10, editor.Rows.Count);
    }

    [Fact]
    public void Add_row_inserts_at_position_with_next_number()
    {
        var editor = CreateEditor(5);
        var row = editor.AddRow(2);
        Assert.Same(row, editor.Rows[2]);
        Assert.Equal(6, row.Number);
        editor.Undo();
        Assert.DoesNotContain(row, editor.Rows);
    }

    [Fact]
    public void Toggle_flags_sets_all_then_clears_all()
    {
        var editor = CreateEditor(4);
        var view = editor.Rows.ToList();
        int flag = Col(ColumnKeys.IsSelected);
        var cells = Enumerable.Range(0, 4).Select(r => new GridCell(r, flag)).ToArray();
        view[0].IsSelected = false;
        editor.ToggleFlags(view, Keys, cells);
        Assert.All(view, r => Assert.True(r.IsSelected));
        editor.ToggleFlags(view, Keys, cells);
        Assert.All(view, r => Assert.False(r.IsSelected));
    }

    [Fact]
    public void Paste_of_thousand_rows_is_one_undo_step()
    {
        var editor = CreateEditor(1000);
        var view = editor.Rows.ToList();
        var text = string.Concat(Enumerable.Range(0, 1000).Select(i => $"Работа {i}\tУчасток\t1 этаж\tм2\t{i},5\t01.03.2026\t05.03.2026\tГотов\r\n"));
        int steps = editor.History.UndoCount;

        var result = editor.Paste(text, view, Keys, [new GridCell(500, Col(ColumnKeys.WorkName))]);

        Assert.Equal(500, result.RowsAdded);
        Assert.Equal(8000, result.CellsWritten);
        Assert.Equal(0, result.Rejected);
        Assert.Equal(steps + 1, editor.History.UndoCount);
        editor.Undo();
        Assert.Equal(1000, editor.Rows.Count);
    }

    [Fact]
    public void Load_clears_history()
    {
        var editor = CreateEditor(3);
        editor.Rows[0].WorkName = "x";
        Assert.True(editor.History.CanUndo);
        editor.Load(TestDataGenerator.Generate(3));
        Assert.False(editor.History.CanUndo);
    }
}
