using System.Diagnostics;
using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using Xunit.Abstractions;

namespace DocSet.Application.Tests;

public sealed class FoundationEEditingTests(ITestOutputHelper output)
{
    [Fact]
    public void History_orders_edits_across_grids_and_inactive_document_contexts()
    {
        var site = new ObjectSite();
        var catalog = new ObjectCatalog(site, [], [], [], [], [], [], [], []);
        var history = new UndoRedoStack();
        var acts = new ActGridEditor();
        acts.UseSessionHistory(history);
        var data = new ObjectData(catalog, () => acts.Rows.Select(row => row.Act), history: history);
        var act = acts.AddRow();
        act.WorkName = "До сохранения";
        var first = data.CreateCard("Труба");
        var second = data.CreateCard("Муфта");
        data.SelectCard(first);
        var document = data.CardDocuments.AddRow();
        document["Number"] = "С-101";
        data.SelectCard(second);
        Assert.Empty(data.CardDocuments.Rows);

        Assert.True(acts.Undo());
        Assert.Equal("б/н", first.Documents.Single().Number);
        Assert.True(acts.Undo());
        Assert.Empty(first.Documents);
        Assert.True(data.LibraryMaterials.Redo());
        Assert.True(data.LibraryMaterials.Redo());
        Assert.Same(document.Item, first.Documents.Single());
        Assert.Equal("С-101", document.Item.Number);
        Assert.Same(second, data.CurrentCard);
        Assert.Empty(data.CardDocuments.Rows);

        var separate = new ActGridEditor();
        Assert.False(separate.Undo());
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void Relations_and_orders_replay_against_original_act_after_selection_changes()
    {
        var site = new ObjectSite();
        var catalog = new ObjectCatalog(site, [], [], [], [], [], [], [], []);
        var material = new ObjectMaterial { ObjectId = site.Id, DisplayName = "Синтетический материал" };
        catalog.AddObjectMaterial(material);
        var history = new UndoRedoStack();
        var first = new ActRow(new Act { ObjectId = site.Id });
        var second = new ActRow(new Act { ObjectId = site.Id });
        var editor = new ActEditorModel(catalog) { History = history };
        editor.Load(first);
        editor.AddMaterial(material.Id);
        editor.SetMaterialNameOverride(material.Id, "Название в акте");
        editor.AddNormativeText("Норма 1");
        editor.AddNormativeText("Норма 2");
        editor.MoveNormative(1, -1);
        editor.Load(second);

        Assert.True(history.Undo());
        Assert.Equal(new[] { "Норма 1", "Норма 2" }, first.Act.NormativeRefs.Select(value => value.Text));
        Assert.Empty(second.Act.NormativeRefs);
        Assert.True(history.Redo());
        Assert.Equal("Норма 2", first.Act.NormativeRefs[0].Text);
        for (int i = 0; i < 5; i++) Assert.True(history.Undo());
        Assert.Empty(first.Act.NormativeRefs);
        Assert.Empty(first.Act.Materials);
        Assert.True(history.Redo());
        Assert.True(history.Redo());
        Assert.Equal("Название в акте", first.Act.Materials.Single().DisplayNameOverride);
        editor.AddNormativeText("Новый шаг");
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Copy_and_delete_restore_the_same_ids()
    {
        var editor = new ActGridEditor();
        var a = editor.AddRow();
        a.WorkName = "Синтетическая работа";
        Guid copyId = Assert.Single(editor.CopyActs([a], ActCopyOptions.Full)).ActId;
        Assert.True(editor.Undo());
        Assert.Single(editor.Rows);
        Assert.True(editor.Redo());
        var copy = editor.Rows[1];
        Assert.Equal(copyId, copy.ActId);
        Assert.Equal(1, editor.DeleteRows([copy]));
        Assert.True(editor.Undo());
        Assert.Same(copy, editor.Rows[1]);
        Assert.True(editor.Redo());
        Assert.Single(editor.Rows);
    }

    [Fact]
    public void Invalid_record_paste_leaves_original_rows_and_dirty_flags_unchanged()
    {
        var site = new ObjectSite();
        var first = new MaterialDocument { Scope = MaterialDocumentScope.Object, SheetCount = 1, Number = "до" };
        var material = new ObjectMaterial { ObjectId = site.Id, DisplayName = "Труба", Documents = { first } };
        var catalog = new ObjectCatalog(site, [], [], [], [], [material], [], [], []);
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => [], history: history);
        data.SelectObjectMaterial(material);
        var rows = data.ObjectDocuments.Rows.ToArray();
        var result = data.ObjectDocuments.Paste("новый\tошибка", rows, ["Number", "Sheets"], [new(0, 0)]);
        Assert.Equal(0, result.CellsWritten);
        Assert.Equal(("до", 1), (first.Number, first.SheetCount));
        Assert.False(data.HasChanges);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void Checked_paste_uses_visible_order_and_rejects_the_entire_invalid_range()
    {
        var editor = new ActGridEditor();
        var hidden = new ActRow(new Act { WorkName = "Скрытый" });
        var a = new ActRow(new Act { WorkName = "Первый", Quantity = 0.1234567m });
        var b = new ActRow(new Act { WorkName = "Второй" });
        editor.Load([a, hidden, b]);
        string[] columns = [ColumnKeys.WorkName, ColumnKeys.Volume, ColumnKeys.ActDate];
        var failed = editor.PasteChecked("Цена\t1.234\t2026-10-01\r\nМедь\tошибка\t31.02.2026",
            [b, a], columns, [new(0, 0)]);
        Assert.Equal(0, failed.CellsWritten);
        Assert.Equal(3, failed.Invalid);
        Assert.Equal("Второй", b.WorkName);
        Assert.False(editor.History.CanUndo);

        var result = editor.PasteChecked("\"Строка 1\r\nСтрока\t2\"\t12.5\t2026-10-01\r\nМедь\t0,001\t02.10.2026",
            [b, a], columns, [new(0, 0)]);
        Assert.Equal(6, result.CellsWritten);
        Assert.Equal("Строка 1\r\nСтрока\t2", b.WorkName);
        Assert.Equal(0.001m, a.Act.Quantity);
        Assert.Equal("Скрытый", hidden.WorkName);
        Assert.True(editor.Undo());
        Assert.Equal(0.1234567m, a.Act.Quantity);
        Assert.Equal("Второй", b.WorkName);
        Assert.True(editor.Redo());
        Assert.Equal(new DateOnly(2026, 10, 1), b.Act.ActDate);
    }

    [Fact]
    public void Search_respects_case_scope_and_replacement_is_explicit_and_grouped()
    {
        var editor = new ActGridEditor();
        var a = new ActRow(new Act { WorkName = "Труба труба", Note = "труба" });
        var b = new ActRow(new Act { WorkName = "Труба", Status = ActStatus.Signed });
        var c = new ActRow(new Act { WorkName = "Труба", Status = ActStatus.Cancelled });
        editor.Load([a, b, c]);
        string[] keys = [ColumnKeys.WorkName, ColumnKeys.Note];
        var query = new GridSearchQuery("труба", MatchCase: true);
        Assert.Equal(new[] { new GridCell(0, 0) }, GridSearch.Find([a, b, c], keys, query, new HashSet<int> { 0 }));
        Assert.Equal(new[] { new GridCell(0, 1) }, GridSearch.Find([a], keys, query with { WholeValue = true },
            new HashSet<int> { 0, 1 }, new HashSet<GridCell> { new(0, 1) }));

        var denied = editor.PlanCells([(a, ColumnKeys.WorkName, "Муфта"), (b, ColumnKeys.WorkName, "Муфта"),
            (c, ColumnKeys.WorkName, "Муфта"), (a, ColumnKeys.FinalNumber, "2"), (a, ColumnKeys.Status, "Подписан")], "Замена");
        Assert.Equal(3, denied.Summary.Protected);
        Assert.Equal(1, denied.Summary.Skipped);
        Assert.False(denied.Apply());
        var plan = editor.PlanCells([(a, ColumnKeys.WorkName, query.Replace(a.WorkName, "муфта")),
            (a, ColumnKeys.Note, "муфта")], "Замена");
        Assert.Equal("Труба труба", a.WorkName);
        Assert.Equal(2, plan.Summary.ChangedCells);
        Assert.True(plan.Apply());
        Assert.False(plan.Apply());
        Assert.Equal("Труба муфта", a.WorkName);
        Assert.True(editor.Undo());
        Assert.Equal(("Труба труба", "труба"), (a.WorkName, a.Note));
    }

    [Theory]
    [InlineData(1000, 100)]
    [InlineData(1000, 1000)]
    [InlineData(10000, 1000)]
    [InlineData(10000, 10000)]
    public void Range_edit_measurement(int rowCount, int editedRows)
    {
        var editor = new ActGridEditor();
        var rows = Enumerable.Range(0, rowCount).Select(i => new ActRow(new Act { WorkName = $"Монтаж {i}" })).ToArray();
        editor.Load(rows);
        var text = string.Join("\r\n", Enumerable.Range(0, editedRows).Select(i => $"Труба {i}\tм\t12,5"));
        var stopwatch = Stopwatch.StartNew();
        var result = editor.PasteChecked(text, rows, [ColumnKeys.WorkName, ColumnKeys.Unit, ColumnKeys.Volume], [new(0, 0)]);
        double paste = stopwatch.Elapsed.TotalMilliseconds;
        stopwatch.Restart();
        Assert.True(editor.Undo());
        double undo = stopwatch.Elapsed.TotalMilliseconds;
        Assert.Equal("Монтаж 0", rows[0].WorkName);
        stopwatch.Restart();
        Assert.True(editor.Redo());
        double redo = stopwatch.Elapsed.TotalMilliseconds;
        Assert.Equal(editedRows * 3, result.CellsWritten);
        Assert.Equal($"Труба {editedRows - 1}", rows[editedRows - 1].WorkName);
        output.WriteLine(FormattableString.Invariant($"rows={rowCount}; cells={editedRows * 3}; paste={paste:F2} ms; undo={undo:F2} ms; redo={redo:F2} ms"));
    }
}
