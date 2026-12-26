using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Tests;

public sealed class FoundationE1ApplicationTests
{
    [Fact]
    public void E01_CompositeAction_rolls_back_applied_parts_and_preserves_stack_counts_on_mid_Undo_and_mid_Redo_failures()
    {
        var stack = new UndoRedoStack();
        int stateA = 0;
        int stateB = 0;
        bool failUndoA = false;
        bool failRedoB = false;

        var partA = new DelegateAction(
            "Part A",
            () =>
            {
                if (failUndoA) throw new InvalidOperationException("Controlled Undo failure in Part A.");
                stateA--;
            },
            () => stateA++);

        var partB = new DelegateAction(
            "Part B",
            () => stateB -= 10,
            () =>
            {
                if (failRedoB) throw new InvalidOperationException("Controlled Redo failure in Part B.");
                stateB += 10;
            });

        var composite = new CompositeAction("Composite AB", [partA, partB]);
        composite.Redo();
        stack.Push(composite);
        Assert.Equal((1, 10), (stateA, stateB));
        Assert.Equal((1, 0), (stack.UndoCount, stack.RedoCount));

        // 1. Исключение в середине составного Undo: Part B уже откатилась, Part A бросает исключение -> Part B обязана восстановиться.
        failUndoA = true;
        Assert.Throws<InvalidOperationException>(() => stack.Undo());
        Assert.Equal((1, 10), (stateA, stateB));
        Assert.Equal((1, 0), (stack.UndoCount, stack.RedoCount));

        // Штатный Undo проходит, когда ошибка снята.
        failUndoA = false;
        Assert.True(stack.Undo());
        Assert.Equal((0, 0), (stateA, stateB));
        Assert.Equal((0, 1), (stack.UndoCount, stack.RedoCount));

        // 2. Исключение в середине составного Redo: Part A уже применилась, Part B бросает исключение -> Part A обязана откатиться.
        failRedoB = true;
        Assert.Throws<InvalidOperationException>(() => stack.Redo());
        Assert.Equal((0, 0), (stateA, stateB));
        Assert.Equal((0, 1), (stack.UndoCount, stack.RedoCount));

        failRedoB = false;
        Assert.True(stack.Redo());
        Assert.Equal((1, 10), (stateA, stateB));
        Assert.Equal((1, 0), (stack.UndoCount, stack.RedoCount));
    }

    [Fact]
    public void E01_ReplayBulk_and_ApplyParameters_stay_atomic_when_validation_or_entity_protection_changes()
    {
        var history = new UndoRedoStack();
        var editor = new ActGridEditor();
        editor.UseSessionHistory(history);

        var row1 = new ActRow(new Act { NumberBase = 50, WorkName = "Акт 1" });
        editor.NewRow = () => new ActRow(new Act { WorkName = "Новый акт" });
        editor.Load([row1]);

        editor.ValidateBulk = previews =>
        {
            var replacements = previews.Values.ToDictionary(r => r.ActId, r => r.Act);
            var working = editor.Rows.Select(r => r.Act).Where(a => !replacements.ContainsKey(a.Id)).Concat(replacements.Values).ToArray();
            var dups = working.Where(a => a.NumberBase is not null).GroupBy(a => (a.NumberBase, a.NumberSuffix)).Where(g => g.Count() > 1).ToArray();
            return dups.Length == 0 ? [] : ["Конфликт номера акта в наборе."];
        };

        // Вставка меняет row1 с 50 на 51 и одновременно добавляет новую строку с номером 50.
        string[] cols = [ColumnKeys.Number, ColumnKeys.WorkName];
        var paste = editor.PasteChecked("51\tАкт 1 обновлён\r\n50\tДобавленный акт", editor.Rows.ToArray(), cols, [new(0, 0)]);
        Assert.Equal(1, paste.RowsAdded);
        Assert.Equal(2, editor.Rows.Count);
        Assert.Equal(51, row1.Number);
        Assert.Equal(50, editor.Rows[1].Number);

        // Undo должен удалить добавленную строку (50) и вернуть row1 номер 50 без ложного конфликта сам с собой!
        Assert.True(editor.Undo());
        Assert.Single(editor.Rows);
        Assert.Equal(50, row1.Number);
        Assert.Equal((0, 1), (history.UndoCount, history.RedoCount));

        // Теперь добавим конкурирующий акт с номером 51? Нет, заблокируем внешний конфликт при попытке Redo:
        bool blockNumber51 = true;
        var prevValidate = editor.ValidateBulk;
        editor.ValidateBulk = previews => blockNumber51 && previews.Values.Any(r => r.Number == 51)
            ? ["Номер 51 занят в другой базе строительства."]
            : prevValidate(previews);

        Assert.Throws<InvalidOperationException>(() => editor.Redo());
        Assert.Single(editor.Rows);
        Assert.Equal(50, row1.Number);
        Assert.Equal("Акт 1", row1.WorkName);
        Assert.Equal((0, 1), (history.UndoCount, history.RedoCount));

        // ApplyParameters: если после применения один из актов стал защищённым (Signed), Undo не изменяет ни одну строку пакета.
        blockNumber51 = false;
        var row2 = editor.AddRow();
        row2.NumberText = "52";
        row2.WorkName = "Акт 2";
        Assert.Equal(2, editor.ApplyParameters([row1, row2], "4", "ВК", "Штукатурка"));
        Assert.Equal(("ВК", "ВК"), (row1.Suffix, row2.Suffix));

        int undoBefore = history.UndoCount;
        int redoBefore = history.RedoCount;
        row2.Act.Status = ActStatus.Signed;
        Assert.Throws<InvalidOperationException>(() => editor.Undo());
        Assert.Equal(("ВК", "ВК"), (row1.Suffix, row2.Suffix));
        Assert.Equal(("4", "4"), (row1.Act.Copies, row2.Act.Copies));
        Assert.Equal((undoBefore, redoBefore), (history.UndoCount, history.RedoCount));
    }

    [Fact]
    public void E02_Bulk_ToggleFlags_and_SetChoice_validate_entire_range_in_session_and_reject_protected_or_link_error_ranges()
    {
        var site = new ObjectSite();
        var sharedOrg = new Organization { Name = "ООО Общая" };
        var objectOnlyOrg = new Organization { Name = "ООО Объектная", IsObjectOnly = true };
        var objectPerson = new Person { FullName = "Петров П.П.", IsObjectOnly = true };
        var sharedPerson = new Person { FullName = "Сидоров С.С.", IsObjectOnly = false };

        var sharedDocSigned = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "П-1" };
        var sharedDocDraft = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "С-2" };
        var card = new Material { Name = "Кабель", Documents = { sharedDocSigned, sharedDocDraft } };
        var om = new ObjectMaterial
        {
            ObjectId = site.Id,
            MaterialId = card.Id,
            CardSnapshot = card.Snapshot(),
            DisplayName = "Кабель силовой",
            Documents = { new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Протокол", Number = "О-3" } },
        };

        var signedAct = new Act
        {
            ObjectId = site.Id,
            Status = ActStatus.Signed,
            Materials = { new ActMaterial { ObjectMaterialId = om.Id, DocumentIds = { sharedDocSigned.Id } } },
        };
        var draftAct = new Act
        {
            ObjectId = site.Id,
            Status = ActStatus.Draft,
            Materials = { new ActMaterial { ObjectMaterialId = om.Id, DocumentIds = { sharedDocDraft.Id } } },
        };

        var catalog = new ObjectCatalog(site, [sharedOrg, objectOnlyOrg], [objectPerson, sharedPerson], [], [card], [om], [], [], []);
        var history = new UndoRedoStack();
        var acts = new ActGridEditor();
        acts.UseSessionHistory(history);
        var draftRow = new ActRow(draftAct);
        var signedRow = new ActRow(signedAct);
        acts.Load([draftRow, signedRow]);

        var data = new ObjectData(catalog, () => acts.Rows.Select(r => r.Act), history: history);
        data.SelectObjectMaterial(om);

        // 1. ToggleFlags по UsedOnObject: диапазон включает защищённый документ (используется в Signed акте и/или документ объекта)
        // и обычный общий документ (в Draft акте). Частичное изменение недопустимо!
        var docRows = data.ObjectDocuments.Rows.ToArray();
        string[] docCols = ["UsedOnObject"];
        int toggledProtected = data.ObjectDocuments.ToggleFlags(docRows, docCols, [new(0, 0), new(1, 0), new(2, 0)]);
        Assert.Equal(0, toggledProtected);
        Assert.True(om.Uses(sharedDocSigned));
        Assert.True(om.Uses(sharedDocDraft));
        Assert.Contains(sharedDocDraft.Id, draftAct.Materials.Single().DocumentIds);
        Assert.False(history.CanUndo);
        Assert.NotNull(data.ObjectDocuments.LastSelectionEdit);
        Assert.False(data.ObjectDocuments.LastSelectionEdit!.CanApply);

        // Тот же ToggleFlags только для допустимого общего документа проходит одним обратимым шагом и восстанавливает связь акта по Undo!
        int toggledValid = data.ObjectDocuments.ToggleFlags(docRows, docCols, [new(1, 0)]);
        Assert.Equal(1, toggledValid);
        Assert.False(om.Uses(sharedDocDraft));
        Assert.DoesNotContain(sharedDocDraft.Id, draftAct.Materials.Single().DocumentIds);
        Assert.Equal(1, history.UndoCount);
        Assert.True(history.Undo());
        Assert.True(om.Uses(sharedDocDraft));
        Assert.Contains(sharedDocDraft.Id, draftAct.Materials.Single().DocumentIds);
        Assert.True(history.Redo());
        Assert.False(om.Uses(sharedDocDraft));
        Assert.True(history.Undo());
        history.Clear();

        // 2. SetChoice в рабочем сеансе: защищённый Signed акт блокирует весь диапазон (Draft акт не меняется).
        int choiceProtected = acts.SetChoice([draftRow, signedRow], ColumnKeys.ActKind, ActTypes.All[^1]);
        Assert.Equal(0, choiceProtected);
        Assert.Equal(ActTypes.Aosr, draftRow.ActKind);
        Assert.False(history.CanUndo);

        // 3. SetChoice в справочнике людей: ошибка связи на второй строке (общий человек + объектная организация) отклоняет весь диапазон!
        int choiceLinkError = data.Persons.SetChoice(data.Persons.Rows.ToArray(), "CurrentOrganization", "ООО Объектная");
        Assert.Equal(0, choiceLinkError);
        Assert.All(data.Persons.Rows, r =>
        {
            Assert.Null(r.Item.CurrentOrganizationId);
            Assert.False(r.HasErrors);
        });
        Assert.False(history.CanUndo);

        // Допустимая общая организация применяется ко всем строкам одним шагом и откатывается целиком.
        int choiceValid = data.Persons.SetChoice(data.Persons.Rows.ToArray(), "CurrentOrganization", "ООО Общая");
        Assert.Equal(2, choiceValid);
        Assert.All(data.Persons.Rows, r => Assert.Equal(sharedOrg.Id, r.Item.CurrentOrganizationId));
        Assert.Equal(1, history.UndoCount);
        Assert.True(history.Undo());
        Assert.All(data.Persons.Rows, r => Assert.Null(r.Item.CurrentOrganizationId));
    }

    [Fact]
    public void E03_PlanCells_and_RestoreCell_detect_mid_range_apply_rejection_roll_back_prior_cells_and_preserve_dependent_fields()
    {
        // 1. Контролируемый отказ в середине применения диапазона (PreviewRow прошёл, но живая строка #2 отклоняет запись).
        var columns = new GridColumnSet([new GridColumn("Name", "Имя", CellKind.Text)]);
        var editor = new ControlledGridEditor(columns);
        var history = new UndoRedoStack();
        editor.UseSessionHistory(history);

        var r0 = new ControlledRow("Исходное 0") { IsDirty = false };
        var r1 = new ControlledRow("Исходное 1") { IsDirty = false, RejectLiveApply = true };
        var r2 = new ControlledRow("Исходное 2") { IsDirty = false };
        editor.Load([r0, r1, r2]);

        var plan = editor.PlanCells([(r0, "Name", "Новое 0"), (r1, "Name", "Новое 1"), (r2, "Name", "Новое 2")], "Замена");
        Assert.True(plan.Summary.CanApply);
        Assert.Equal(3, plan.Summary.ChangedCells);

        Assert.False(plan.Apply());
        Assert.Equal(("Исходное 0", "Исходное 1", "Исходное 2"), (r0.Text, r1.Text, r2.Text));
        Assert.Equal((false, false, false), (r0.IsDirty, r1.IsDirty, r2.IsDirty));
        Assert.False(history.CanUndo);

        // 2. Отказ на справочной строке, когда между PlanCells и Apply целевая организация удалена (TrySetCellText записал бы ошибку ввода вместо значения).
        var site = new ObjectSite();
        var org = new Organization { Name = "ООО Временная" };
        var p1 = new Person { FullName = "Первый И.И." };
        var p2 = new Person { FullName = "Второй П.П." };
        var catalog = new ObjectCatalog(site, [org], [p1, p2], [], [], [], [], [], []);
        var data = new ObjectData(catalog, () => [], history: history);

        var orgPlan = data.Persons.PlanCells(
            data.Persons.Rows.Select(r => (r, "CurrentOrganization", "ООО Временная")),
            "Назначить организацию");
        Assert.True(orgPlan.Summary.CanApply);

        // Удаляем организацию до вызова Apply():
        catalog.RemoveOrganization(org.Id);
        Assert.False(orgPlan.Apply());
        Assert.All(data.Persons.Rows, r =>
        {
            Assert.Null(r.Item.CurrentOrganizationId);
            Assert.Null(r.GetInputError("CurrentOrganization"));
        });
        Assert.False(history.CanUndo);

        // 3. Проверка зависимых дат акта в PlanCells (сдвиг StartDate позже существующей EndDate ломает зависимое поле EndDateError)
        // и сохранение сопутствующих полей PersonAssignment при вставке и Undo/Redo.
        var actEditor = new ActGridEditor();
        actEditor.UseSessionHistory(history);
        var datedAct = new ActRow(new Act
        {
            WorkName = "Работы по графику",
            StartDate = new DateOnly(2026, 5, 1),
            EndDate = new DateOnly(2026, 5, 10),
        });
        actEditor.Load([datedAct]);
        var badDatePlan = actEditor.PlanCells([(datedAct, ColumnKeys.StartDate, "20.05.2026")], "Сдвиг даты начала");
        Assert.False(badDatePlan.Summary.CanApply);
        Assert.False(badDatePlan.Apply());
        Assert.Equal(new DateOnly(2026, 5, 1), datedAct.Act.StartDate);

        // Сопутствующие изменения PersonAssignment (выбор человека подставляет организацию и должность, Undo/Redo сохраняет их точно).
        var orgDefault = new Organization { Name = "ООО Подряд" };
        catalog.AddOrganization(orgDefault);
        p1.CurrentOrganizationId = orgDefault.Id;
        p1.CurrentPosition = "Главный инженер";
        var assignmentRow = data.Assignments.AddRow();
        history.Clear();

        var assignPaste = data.Assignments.PasteChecked("Первый И.И.", [assignmentRow], ["Person"], [new(0, 0)], allowAddRows: false);
        Assert.Equal(1, assignPaste.CellsWritten);
        Assert.Equal((p1.Id, orgDefault.Id, "Главный инженер"),
            (assignmentRow.Item.PersonId, assignmentRow.Item.OrganizationId, assignmentRow.Item.Position));

        Assert.True(history.Undo());
        Assert.Equal((Guid.Empty, Guid.Empty, string.Empty),
            (assignmentRow.Item.PersonId, assignmentRow.Item.OrganizationId, assignmentRow.Item.Position));

        Assert.True(history.Redo());
        Assert.Equal((p1.Id, orgDefault.Id, "Главный инженер"),
            (assignmentRow.Item.PersonId, assignmentRow.Item.OrganizationId, assignmentRow.Item.Position));
    }

    [Fact]
    public void E04_CaptureCell_and_RestoreCell_preserve_exact_decimals_dates_unfinished_and_empty_invalid_inputs_and_dependent_errors()
    {
        var history = new UndoRedoStack();
        var actEditor = new ActGridEditor();
        actEditor.UseSessionHistory(history);
        var act = new Act
        {
            NumberBase = 12,
            WorkName = "Точный ввод",
            Quantity = 12.5000m,
            StartDate = new DateOnly(2026, 10, 5),
            EndDate = new DateOnly(2026, 10, 10),
            ActDate = new DateOnly(2026, 10, 12),
        };
        var row = new ActRow(act);
        actEditor.Load([row]);

        // Точное числовое значение (включая масштаб decimal и >4 знаков) -> незавершённый ввод -> пустое -> Undo/Redo.
        row.VolumeText = "0,123456789";
        Assert.Equal(0.123456789m, row.Volume);
        row.VolumeText = "12,";
        row.VolumeText = "не_число";
        Assert.Null(row.Volume);
        Assert.NotNull(row.GetInputError(ColumnKeys.Volume));
        row.VolumeText = string.Empty;
        Assert.Null(row.Volume);
        Assert.Null(row.VolumeError);

        Assert.True(history.Undo()); // -> "не_число"
        Assert.Equal("не_число", row.VolumeText);
        Assert.Null(row.Volume);
        Assert.NotNull(row.GetInputError(ColumnKeys.Volume));

        Assert.True(history.Undo()); // -> "12," (было распознано как 12)
        Assert.Equal(12m, row.Volume);
        Assert.Null(row.VolumeError);

        Assert.True(history.Undo()); // -> 0,123456789
        Assert.Equal(0.123456789m, row.Volume);

        Assert.True(history.Undo()); // -> исходное 12.5000m (с масштабом!)
        Assert.Equal(12.5000m, row.Volume);
        Assert.Equal("12.5000", row.Volume!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Незавершённая дата "01.10." и зависимая ошибка дат (StartDate > EndDate):
        row.ActDateText = "01.10.";
        Assert.Null(row.Act.ActDate);
        Assert.NotNull(row.GetInputError(ColumnKeys.ActDate));
        Assert.True(history.Undo());
        Assert.Equal(new DateOnly(2026, 10, 12), row.Act.ActDate);
        Assert.Null(row.ActDateError);
        Assert.True(history.Redo());
        Assert.Equal("01.10.", row.ActDateText);
        Assert.NotNull(row.GetInputError(ColumnKeys.ActDate));
        Assert.True(history.Undo());

        row.StartDateText = "15.10.2026";
        Assert.NotNull(row.EndDateError);
        Assert.True(history.Undo());
        Assert.Null(row.EndDateError);
        Assert.True(history.Redo());
        Assert.NotNull(row.EndDateError);

        // RecordRow: пустое обязательное поле vs явный пустой невалидный ввод в PersonAssignment ("Выберите человека" vs "Нет такого человека...").
        var site = new ObjectSite();
        var catalog = new ObjectCatalog(site, [], [new Person { FullName = "Иванов И.И." }], [], [], [], [], [], []);
        var data = new ObjectData(catalog, () => [], history: history);
        var assign = data.Assignments.AddRow();
        Assert.Null(assign.GetInputError("Person"));
        Assert.Equal("Выберите человека", assign.GetCellError("Person"));

        assign["Person"] = "Неизвестный";
        Assert.NotNull(assign.GetInputError("Person"));
        assign["Person"] = string.Empty;
        string? emptyInputErr = assign.GetInputError("Person");
        Assert.NotNull(emptyInputErr);

        Assert.True(history.Undo()); // -> "Неизвестный"
        Assert.Equal("Неизвестный", assign.GetCellText("Person"));
        Assert.NotNull(assign.GetInputError("Person"));

        Assert.True(history.Redo()); // -> "" с сохранением ошибки ввода!
        Assert.Equal(string.Empty, assign.GetCellText("Person"));
        Assert.Equal(emptyInputErr, assign.GetInputError("Person"));
    }

    private sealed class ControlledGridEditor(GridColumnSet columns)
        : GridEditor<ControlledRow>(columns, () => new ControlledRow(string.Empty))
    {
        protected override ControlledRow PreviewRow(ControlledRow row) => new(row.Text);
    }

    private sealed class ControlledRow(string text) : IGridRow
    {
        private static long s_id;
        public long Id { get; } = Interlocked.Increment(ref s_id);
        public string Text { get; private set; } = text;
        public bool RejectLiveApply { get; set; }
        public bool IsDirty { get; set; }
        public bool HasErrors => false;
        public IGridEditSink? EditSink { get; set; }
        public string GetCellText(string columnKey) => Text;
        public string? GetCellError(string columnKey) => null;
        public decimal? GetNumber(string columnKey) => null;
        public DateTime? GetDate(string columnKey) => null;
        public bool GetFlag(string columnKey) => false;
        public IGridRow CloneRow() => new ControlledRow(Text);

        public bool TrySetCellText(string columnKey, string? value, out string? rejection)
        {
            if (RejectLiveApply)
            {
                rejection = "Живая строка отклонила запись при применении.";
                return false;
            }
            rejection = null;
            var before = ((IGridRow)this).CaptureCell(columnKey);
            Text = value ?? string.Empty;
            var after = ((IGridRow)this).CaptureCell(columnKey);
            if (before != after)
            {
                IsDirty = true;
                EditSink?.OnCellEdited(this, columnKey, before, after);
            }
            return true;
        }
    }
}
