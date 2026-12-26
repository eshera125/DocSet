using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Tests;

public sealed class FoundationE2ApplicationTests
{
    [Fact]
    public void E21_Undo_restores_original_invalid_assignment_after_person_is_added()
    {
        var org = new Organization { Name = "Подрядчик" };
        var other = new Person { FullName = "Другой человек", CurrentOrganizationId = org.Id, CurrentPosition = "Инженер" };
        var assignment = new PersonAssignment { AuthorityDocument = "Приказ", ValidFrom = new DateOnly(2026, 11, 1) };
        var catalog = new ObjectCatalog(new ObjectSite(), [org], [other], [assignment], [], [], [], [], []);
        var data = new ObjectData(catalog, () => []);
        var row = Assert.Single(data.Assignments.Rows);

        row["Person"] = "Новый человек";
        string? personError = row.GetInputError("Person");
        string? organizationError = row.GetCellError("Organization");
        Assert.NotNull(personError);
        Assert.NotNull(organizationError);
        var invalid = row.CaptureCell("Person");
        catalog.AddPerson(new Person { FullName = "Новый человек" });
        row["Person"] = other.FullName;
        Assert.Equal((other.Id, org.Id, "Инженер"), (assignment.PersonId, assignment.OrganizationId, assignment.Position));

        Assert.True(data.Assignments.Undo());
        Assert.Equal(invalid, row.CaptureCell("Person"));
        Assert.Equal("Новый человек", row["Person"]);
        Assert.Equal(personError, row.GetInputError("Person"));
        Assert.Equal(organizationError, row.GetCellError("Organization"));
        Assert.True(row.IsDirty);
        Assert.Same(assignment, row.Item);
        Assert.Equal((Guid.Empty, Guid.Empty, "", "Приказ", new DateOnly(2026, 11, 1)),
            (assignment.PersonId, assignment.OrganizationId, assignment.Position, assignment.AuthorityDocument, assignment.ValidFrom));

        Assert.True(data.Assignments.Redo());
        Assert.Equal((other.Id, org.Id, "Инженер"), (assignment.PersonId, assignment.OrganizationId, assignment.Position));
        Assert.Null(row.GetInputError("Person"));
    }

    [Fact]
    public void E22_Failing_restore_leaves_item_input_errors_and_notifications_intact()
    {
        var failure = new InvalidOperationException("Ошибка восстановления");
        var row = NewRecord("Исходное", value => throw failure);
        var target = row.CaptureCell("Name") with { Text = "Целевое", Committed = "Целевое", Value = "Целевое" };
        row["Name"] = "!";
        row.IsDirty = false;
        var before = Read(row);
        int notifications = 0;
        row.PropertyChanged += (_, _) => notifications++;
        row.Errors.PropertyChanged += (_, _) => notifications++;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => row.RestoreCell("Name", target)));
        Assert.Equal(before, Read(row));
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void E23_Failed_group_undo_restores_actual_values_including_later_invalid_input()
    {
        var group = NewGroup("До");
        group.Rows[2].EditSink = null;
        group.Rows[2]["Name"] = "Вне истории";
        group.Rows[2]["Name"] = "!";
        group.Rows[2].IsDirty = false;
        var before = group.Rows.Select(Read).ToArray();
        int notifications = 0;
        foreach (var row in group.Rows) row.PropertyChanged += (_, _) => notifications++;

        Assert.Throws<InvalidOperationException>(() => group.Editor.Undo());
        Assert.Equal(before, group.Rows.Select(Read).ToArray());
        Assert.Equal(0, notifications);
        Assert.Equal((1, 0), (group.Editor.History.UndoCount, group.Editor.History.RedoCount));
    }

    [Fact]
    public void E24_Failed_group_redo_restores_actual_values_and_dirty_flags()
    {
        var group = NewGroup("После");
        Assert.True(group.Editor.Undo());
        group.Rows[0].IsDirty = false;
        var before = group.Rows.Select(Read).ToArray();
        int notifications = 0;
        foreach (var row in group.Rows) row.PropertyChanged += (_, _) => notifications++;

        Assert.Throws<InvalidOperationException>(() => group.Editor.Redo());
        Assert.Equal(before, group.Rows.Select(Read).ToArray());
        Assert.Equal(0, notifications);
        Assert.Equal((0, 1), (group.Editor.History.UndoCount, group.Editor.History.RedoCount));
    }

    [Fact]
    public void E25_Composite_replay_failure_keeps_history_position_and_can_be_retried()
    {
        bool fail = false;
        var first = NewRecord("До");
        var second = NewRecord("До", _ => { if (fail) throw new InvalidOperationException("Сбой"); });
        var editor = new GridEditor<RecordRow<Person>>(NameColumns, () => NewRecord(""));
        editor.Load([first, second]);
        var history = editor.History;
        history.Group("Группа", () =>
        {
            second["Name"] = "После";
            first["Name"] = "После";
            return true;
        }, () => { });
        first.IsDirty = false;
        var before = Read(first);

        fail = true;
        Assert.Throws<InvalidOperationException>(() => history.Undo());
        Assert.Equal(before, Read(first));
        Assert.Equal((1, 0, "Группа", null), Position());
        fail = false;
        Assert.True(history.Undo());
        Assert.Equal(("До", "До"), (first.Item.FullName, second.Item.FullName));
        Assert.Equal((0, 1, null, "Группа"), Position());

        fail = true;
        Assert.Throws<InvalidOperationException>(() => history.Redo());
        Assert.Equal(("До", "До"), (first.Item.FullName, second.Item.FullName));
        Assert.Equal((0, 1, null, "Группа"), Position());
        fail = false;
        Assert.True(history.Redo());
        Assert.Equal(("После", "После"), (first.Item.FullName, second.Item.FullName));
        Assert.Equal((1, 0, "Группа", null), Position());
        Assert.False(history.Redo());

        (int, int, string?, string?) Position() =>
            (history.UndoCount, history.RedoCount, history.UndoDescription, history.RedoDescription);
    }

    [Fact]
    public void E26_Failed_act_replay_preserves_typed_values_errors_and_link_instances()
    {
        var document = new SupportingDocument { Number = "С-1" };
        var materialDoc = new MaterialDocument { Number = "П-1" };
        var material = new ObjectMaterial { Documents = [materialDoc] };
        var link = new ActMaterial { ObjectMaterialId = material.Id, DocumentIds = [materialDoc.Id] };
        var act = new Act
        {
            Materials = [link], SupportingDocumentIds = [document.Id],
            Quantity = 12.5000m, StartDate = new DateOnly(2026, 11, 21), EndDate = new DateOnly(2026, 11, 20),
        };
        var row = new ActRow(act);
        row.ActDateText = "01.11.";
        row.IsDirty = false;
        long rowId = row.Id;
        Guid actId = act.Id;
        string? dateError = row.GetInputError(ColumnKeys.ActDate);
        string? dependentError = row.EndDateError;
        Assert.NotNull(dateError);
        Assert.NotNull(dependentError);

        Assert.Throws<InvalidOperationException>(() => row.RestoreCell(ColumnKeys.Volume, new("wrong", "99", 99m)));
        Assert.Equal(decimal.GetBits(12.5000m), decimal.GetBits(act.Quantity!.Value));
        Assert.Equal(new DateOnly(2026, 11, 21), act.StartDate);
        Assert.Equal("01.11.", row.ActDateText);
        Assert.Equal(dateError, row.GetInputError(ColumnKeys.ActDate));
        Assert.Equal(dependentError, row.EndDateError);
        Assert.False(row.IsDirty);
        Assert.Equal((rowId, actId), (row.Id, act.Id));
        Assert.Same(act, row.Act);
        Assert.Same(link, Assert.Single(act.Materials));
        Assert.Equal(material.Id, link.ObjectMaterialId);
        Assert.Equal(materialDoc.Id, Assert.Single(link.DocumentIds));
        Assert.Same(materialDoc, Assert.Single(material.Documents));
        Assert.Equal(document.Id, Assert.Single(act.SupportingDocumentIds));
    }

    [Theory]
    [InlineData(ActStatus.Signed)]
    [InlineData(ActStatus.Cancelled)]
    public void Protected_act_rejects_replay_without_changes(ActStatus status)
    {
        var row = new ActRow(new Act { Status = status, WorkName = "Работа" })
        {
            EditGuard = (_, _, _) => false,
        };
        Assert.Throws<InvalidOperationException>(() => row.RestoreCell(ColumnKeys.WorkName, new("Другие работы", "Другие работы")));
        Assert.Equal(("Работа", status, false), (row.Act.WorkName, row.Act.Status, row.IsDirty));
    }

    [Fact]
    public void Scheme_restores_unfinished_input_and_rolls_back_mismatches()
    {
        var doc = new SupportingDocument { Date = new DateOnly(2026, 11, 1), SheetCount = 3 };
        var row = new SchemeRow(doc, _ => "АОСР 1");
        var valid = row.CaptureCell(SchemeColumnKeys.Date);
        row.DateText = "01.11.";
        var raw = row.CaptureCell(SchemeColumnKeys.Date);
        var rawError = row.DateError;
        Assert.NotNull(rawError);
        row.IsDirty = false;

        Assert.Throws<InvalidOperationException>(() => row.RestoreCell(SchemeColumnKeys.Date, valid with { Text = "wrong" }));
        Assert.Equal(raw, row.CaptureCell(SchemeColumnKeys.Date));
        Assert.Equal(rawError, row.DateError);
        Assert.False(row.IsDirty);

        row.RestoreCell(SchemeColumnKeys.Date, valid);
        Assert.Equal(new DateOnly(2026, 11, 1), doc.Date);
        row.RestoreCell(SchemeColumnKeys.Date, raw);
        Assert.Equal(raw, row.CaptureCell(SchemeColumnKeys.Date));
        Assert.Equal(rawError, row.DateError);
        Assert.Null(doc.Date);
        Assert.Equal(3, doc.SheetCount);
        Assert.Equal("АОСР 1", row.LinkedActs);
    }

    [Fact]
    public void Throwing_change_handler_rolls_back_values_errors_and_history()
    {
        var row = NewRecord("До");
        var editor = new GridEditor<RecordRow<Person>>(NameColumns, () => NewRecord(""));
        editor.Load([row]);
        row["Name"] = "После";
        row.IsDirty = false;
        var before = Read(row);
        var failure = new InvalidOperationException("Сбой уведомления");
        editor.History.Changed += Throw;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => editor.Undo()));
        Assert.Equal(before, Read(row));
        Assert.Equal((1, 0), (editor.History.UndoCount, editor.History.RedoCount));
        editor.History.Changed -= Throw;
        Assert.True(editor.Undo());
        Assert.Equal("До", row.Item.FullName);

        void Throw(object? sender, EventArgs args) => throw failure;
    }

    [Fact]
    public void Throwing_on_edited_rolls_back_a_committed_record_and_its_dependent_validation()
    {
        var failure = new InvalidOperationException("Сбой OnEdited");
        var schema = new RecordSchema<Person>([
            RecordField<Person>.Text("Name", "Имя", p => p.FullName, (p, value) => p.FullName = value),
            RecordField<Person>.ReadOnly("Position", "Должность", p => p.CurrentPosition),
        ])
        {
            Validate = (p, key) => key == "Position" && p.FullName == "До" ? "Ошибка должности" : null,
        };
        var row = new RecordRow<Person>(new Person { FullName = "До" }, schema);
        var target = row.CaptureCell("Name") with { Text = "После", Committed = "После" };
        int edited = 0;
        schema.OnEdited = (item, key) =>
        {
            Assert.Same(row.Item, item);
            Assert.Equal("Name", key);
            Assert.Equal("После", item.FullName);
            Assert.Null(row.GetCellError("Position"));
            edited++;
            throw failure;
        };

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => row.RestoreCell("Name", target)));
        Assert.Equal(1, edited);
        Assert.Equal("До", row.Item.FullName);
        Assert.Equal("Ошибка должности", row.GetCellError("Position"));
        Assert.False(row.IsDirty);
    }

    [Fact]
    public void Default_grid_restore_rolls_back_a_setter_that_rejects_after_writing()
    {
        IGridRow row = new TextRow();
        var before = row.CaptureCell("Name");
        Assert.Throws<InvalidOperationException>(() => row.RestoreCell("Name", new("rejected", "rejected")));
        Assert.Equal(before, row.CaptureCell("Name"));
        Assert.False(row.IsDirty);
    }

    private static GridColumnSet NameColumns => new([new GridColumn("Name", "Имя", CellKind.Text)]);

    private static (GridEditor<RecordRow<Person>> Editor, RecordRow<Person>[] Rows) NewGroup(string rejectedValue)
    {
        var history = new UndoRedoStack();
        var editor = new GridEditor<RecordRow<Person>>(NameColumns, () => NewRecord(""));
        editor.UseSessionHistory(history);
        bool armed = false;
        var rows = new[] { NewRecord("До"), NewRecord("До", Reject), NewRecord("До") };
        editor.Load(rows);
        var applied = editor.PasteChecked("После\nПосле\nПосле", rows, ["Name"], [new(0, 0)], allowAddRows: false);
        Assert.Equal(3, applied.CellsChanged);
        armed = true;
        return (editor, rows);

        void Reject(string value)
        {
            if (armed && value == rejectedValue) throw new InvalidOperationException("Сбой средней ячейки");
        }
    }

    private static RecordRow<Person> NewRecord(string name, Action<string>? afterRestore = null)
    {
        var schema = new RecordSchema<Person>([
            new(new GridColumn("Name", "Имя", CellKind.Text), p => p.FullName,
                (p, value) =>
                {
                    if (value == "!") return "Некорректный ввод";
                    p.FullName = value;
                    return null;
                },
                Capture: p => p.FullName,
                Restore: (p, value) =>
                {
                    p.FullName = (string)value;
                    afterRestore?.Invoke(p.FullName);
                }),
        ])
        {
            Validate = (p, _) => p.FullName == "До" ? "Зависимая ошибка" : null,
            Clone = p => new Person { FullName = p.FullName },
        };
        return new RecordRow<Person>(new Person { FullName = name }, schema);
    }

    private static (Guid Id, string Name, GridCellState Cell, string? Error, bool Dirty) Read(RecordRow<Person> row) =>
        (row.Item.Id, row.Item.FullName, row.CaptureCell("Name"), row.GetCellError("Name"), row.IsDirty);

    private sealed class TextRow : IGridRow
    {
        private string _text = "before";
        public long Id => 0;
        public bool IsDirty { get; set; }
        public bool HasErrors => false;
        public IGridEditSink? EditSink { get; set; }
        public string GetCellText(string columnKey) => _text;
        public string? GetCellError(string columnKey) => null;
        public decimal? GetNumber(string columnKey) => null;
        public DateTime? GetDate(string columnKey) => null;
        public bool GetFlag(string columnKey) => false;
        public IGridRow CloneRow() => new TextRow { _text = _text };

        public bool TrySetCellText(string columnKey, string? text, out string? rejection)
        {
            _text = text ?? "";
            IsDirty = true;
            rejection = _text == "rejected" ? "Setter rejected the value" : null;
            return rejection is null;
        }
    }
}
