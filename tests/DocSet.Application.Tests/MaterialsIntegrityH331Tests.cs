using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using Xunit;

namespace DocSet.Application.Tests;

public sealed class MaterialsIntegrityH331Tests
{
    [Fact]
    public void H33_01_EnsureAllObjectDocumentsLoaded_preserves_row_instances_and_UndoRedo_after_refresh_and_cross_mode_structural_edits()
    {
        var catalog = EmptyCatalog("H33-01 Целостность");
        var acts = new List<Act>();
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => acts, history: history);

        var mat1 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Кабель ВВГнг" }).Item;
        var doc1 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Сертификат", Number = "С-01", SheetCount = 2 };
        var doc2 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "П-02", SheetCount = 1 };
        mat1.Documents.Add(doc1);
        mat1.Documents.Add(doc2);

        var mat2 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Труба ПНД" }).Item;
        var doc3 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Декларация", Number = "Д-03", SheetCount = 3 };
        mat2.Documents.Add(doc3);

        var act = new Act { NumberBase = 10, WorkName = "Прокладка кабеля", Status = ActStatus.Draft };
        act.Materials.Add(new ActMaterial { ObjectMaterialId = mat1.Id, DocumentIds = [doc1.Id, doc2.Id] });
        acts.Add(act);

        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);
        var initialRow1 = data.FindAllObjectDocumentRow(mat1.Id, doc1.Id);
        var initialRow2 = data.FindAllObjectDocumentRow(mat1.Id, doc2.Id);
        var initialRow3 = data.FindAllObjectDocumentRow(mat2.Id, doc3.Id);
        Assert.NotNull(initialRow1);
        Assert.NotNull(initialRow2);
        Assert.NotNull(initialRow3);

        // 1. Массовое редактирование через AllObjectDocuments + принудительное обновление проекции -> Undo/Redo
        var editPlan = data.AllObjectDocuments.PlanCells([(initialRow1!, "Number", "С-01-ИЗМ")], "Правка номера");
        Assert.True(editPlan.Summary.CanApply);
        Assert.True(editPlan.Apply());
        Assert.Equal("С-01-ИЗМ", doc1.Number);

        // Имитация переключения разделов / обновления проекции
        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);

        // Экземпляры строк должны сохраняться по (MaterialId, DocumentId)
        Assert.Same(initialRow1, data.FindAllObjectDocumentRow(mat1.Id, doc1.Id));
        Assert.Same(initialRow2, data.FindAllObjectDocumentRow(mat1.Id, doc2.Id));
        Assert.Same(initialRow3, data.FindAllObjectDocumentRow(mat2.Id, doc3.Id));

        // Undo/Redo после обновления проекции не должен падать и должен обновлять живую строку
        Assert.True(history.Undo());
        Assert.Equal("С-01", doc1.Number);
        Assert.Equal("С-01", data.FindAllObjectDocumentRow(mat1.Id, doc1.Id)!.GetCellText("Number"));

        Assert.True(history.Redo());
        Assert.Equal("С-01-ИЗМ", doc1.Number);
        Assert.Equal("С-01-ИЗМ", data.FindAllObjectDocumentRow(mat1.Id, doc1.Id)!.GetCellText("Number"));

        // 2. Удаление doc1 через AllObjectDocuments, затем добавление doc4 в ДРУГОЙ материал (mat2) через ObjectDocuments
        Assert.Equal(1, data.AllObjectDocuments.DeleteRows([initialRow1!]));
        Assert.DoesNotContain(doc1, mat1.Documents);
        Assert.DoesNotContain(doc1.Id, act.Materials.Single().DocumentIds);

        data.SelectObjectMaterial(mat2);
        var doc4 = data.AddMaterialDocument(MaterialDocumentScope.Object, "Протокол", new MaterialDocument { Kind = "Протокол", Number = "ПР-04" }, null);
        Assert.Contains(doc4, mat2.Documents);
        Assert.Equal(2, mat2.Documents.Count);

        // Последовательные Undo: (а) откат добавления doc4 в mat2, (б) откат удаления doc1 в mat1
        Assert.True(history.Undo()); // откатили добавление doc4
        Assert.DoesNotContain(doc4, mat2.Documents);
        Assert.Single(mat2.Documents);

        Assert.True(history.Undo()); // откатили удаление doc1
        Assert.Contains(doc1, mat1.Documents);
        Assert.Equal(2, mat1.Documents.Count);
        Assert.Contains(doc1.Id, act.Materials.Single().DocumentIds);
        // Критическая проверка: mat2 не получил воскресший doc4 и не потерял doc3!
        Assert.Single(mat2.Documents);
        Assert.Same(doc3, mat2.Documents[0]);

        // Последовательные Redo: (а) повтор удаления doc1, (б) повтор добавления doc4
        Assert.True(history.Redo()); // снова удалили doc1
        Assert.DoesNotContain(doc1, mat1.Documents);
        Assert.DoesNotContain(doc1.Id, act.Materials.Single().DocumentIds);
        Assert.Single(mat2.Documents);

        Assert.True(history.Redo()); // снова добавили doc4
        Assert.Equal(2, mat2.Documents.Count);
        Assert.Contains(doc4, mat2.Documents);
        Assert.Single(mat1.Documents);
        Assert.Same(doc2, mat1.Documents[0]);

        // Проекция AllObjectDocuments согласована с каталогом (нет дублей, нет потерянных)
        Assert.Equal(3, data.AllObjectDocuments.Rows.Count);
        Assert.Null(data.FindAllObjectDocumentRow(mat1.Id, doc1.Id));
        Assert.NotNull(data.FindAllObjectDocumentRow(mat1.Id, doc2.Id));
        Assert.NotNull(data.FindAllObjectDocumentRow(mat2.Id, doc3.Id));
        Assert.NotNull(data.FindAllObjectDocumentRow(mat2.Id, doc4.Id));
    }

    [Fact]
    public void H33_02_Unfinished_invalid_input_errors_and_dirty_state_survive_refresh_mode_switch_snapshot_update_and_draft_restore()
    {
        var catalog = EmptyCatalog("H33-02 Незавершённый ввод");
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => [], history: history);

        var card = data.CreateCard("Цемент М500", "Завод-1");
        var sharedDoc = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "Ц-ОБЩ" };
        card.Documents.Add(sharedDoc);

        var mat1 = data.AddToObject(card, "Цемент М500 (на объекте)");
        var localDoc = new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object,
            Kind = "Паспорт партии",
            Number = "П-100",
            SheetCount = 2,
            Dates = new(new MaterialDate(new(2026, 3, 1), DocumentDateMeaning.Issue), null, null),
        };
        mat1.Documents.Add(localDoc);
        var mat2 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Песок" }).Item;

        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);
        var allRow = data.FindAllObjectDocumentRow(mat1.Id, localDoc.Id)!;

        // Вводим некорректные дату, начало срока и количество листов в Режиме 3
        Assert.True(allRow.TrySetCellText("Date", "32.13.2026", out _));
        Assert.True(allRow.TrySetCellText("ValidFrom", "99.99.2026", out _));
        Assert.True(allRow.TrySetCellText("Sheets", "-5", out _));

        Assert.True(allRow.HasErrors);
        Assert.Equal("32.13.2026", allRow.GetCellText("Date"));
        Assert.Equal("99.99.2026", allRow.GetCellText("ValidFrom"));
        Assert.Equal("-5", allRow.GetCellText("Sheets"));
        Assert.NotNull(allRow.GetInputError("Date"));
        Assert.NotNull(allRow.GetInputError("ValidFrom"));
        Assert.NotNull(allRow.GetInputError("Sheets"));
        Assert.True(allRow.IsDirty);
        Assert.NotEmpty(data.ValidateForSave());

        // 1. Обновление общего реестра НЕ должно стирать ошибочный ввод, ошибки и IsDirty
        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);
        var afterRefresh = data.FindAllObjectDocumentRow(mat1.Id, localDoc.Id)!;
        Assert.Same(allRow, afterRefresh);
        Assert.Equal("32.13.2026", afterRefresh.GetCellText("Date"));
        Assert.Equal("99.99.2026", afterRefresh.GetCellText("ValidFrom"));
        Assert.Equal("-5", afterRefresh.GetCellText("Sheets"));
        Assert.NotNull(afterRefresh.GetInputError("Date"));
        Assert.NotNull(afterRefresh.GetInputError("ValidFrom"));
        Assert.NotNull(afterRefresh.GetInputError("Sheets"));
        Assert.True(afterRefresh.IsDirty);
        Assert.NotEmpty(data.ValidateForSave());

        // 2. Смена материала и переключение в Режим 2 (ObjectDocuments) показывает те же ошибки и ввод
        data.SelectObjectMaterial(mat2);
        data.SelectObjectMaterial(mat1);
        var objRow = data.ObjectDocuments.RowOf(localDoc)!;
        Assert.Equal("-5", objRow.GetCellText("Sheets"));
        Assert.NotNull(objRow.GetInputError("Sheets"));
        Assert.Equal("32.13.2026", objRow.GetCellText("Date"));
        Assert.NotNull(objRow.GetInputError("Date"));

        // 3. Обновление снимка общей библиотеки НЕ должно терять ввод и ошибки
        card.Manufacturer = "Завод-1 (новый)";
        Assert.True(data.UpdateMaterialSnapshot(mat1));
        Assert.Equal("32.13.2026", allRow.GetCellText("Date"));
        Assert.Equal("99.99.2026", allRow.GetCellText("ValidFrom"));
        Assert.Equal("-5", allRow.GetCellText("Sheets"));
        Assert.NotEmpty(data.ValidateForSave());

        // 4. DraftRows включает AllObjectDocuments (в том числе ValidFrom!), и RestoreDraft восстанавливает ошибки и блокировку Save
        var draftInputs = new List<DraftInput>();
        foreach (var entry in data.DraftRows().Where(r => r.Row.HasErrors))
        {
            foreach (var col in entry.Columns.All.Where(c => c.IsEditable))
            {
                if (entry.Row.GetInputError(col.Key) is not null)
                    draftInputs.Add(new DraftInput(entry.Section, entry.Id, col.Key, entry.Row.GetCellText(col.Key)));
            }
        }
        Assert.Contains(draftInputs, i => i.Field == "ValidFrom" && i.Text == "99.99.2026");
        Assert.Contains(draftInputs, i => i.Field == "Date" && i.Text == "32.13.2026");
        Assert.Contains(draftInputs, i => i.Field == "Sheets" && i.Text == "-5");

        var restoredCatalog = CatalogState.From(catalog).ToCatalog();
        var restoredData = new ObjectData(restoredCatalog, () => [], history: new UndoRedoStack());
        restoredData.RestoreDraft(new DraftContent(
            CatalogState.From(restoredCatalog),
            [],
            data.CollectLibraryChanges(),
            [],
            null,
            draftInputs.ToArray()));

        Assert.NotEmpty(restoredData.ValidateForSave());
        restoredData.EnsureAllObjectDocumentsLoaded();
        var restoredAllRow = restoredData.FindAllObjectDocumentRow(mat1.Id, localDoc.Id)!;
        Assert.Equal("32.13.2026", restoredAllRow.GetCellText("Date"));
        Assert.Equal("99.99.2026", restoredAllRow.GetCellText("ValidFrom"));
        Assert.Equal("-5", restoredAllRow.GetCellText("Sheets"));
        Assert.NotNull(restoredAllRow.GetInputError("ValidFrom"));

        // 5. Undo/Redo ошибочного ввода сохраняет и возвращает исходный ввод
        Assert.True(history.Undo()); // откатываем UpdateMaterialSnapshot
        Assert.True(history.Undo()); // откатываем Sheets = "-5"
        Assert.Equal("2", allRow.GetCellText("Sheets"));
        Assert.Null(allRow.GetInputError("Sheets"));
        Assert.Equal("2", data.ObjectDocuments.RowOf(localDoc)!.GetCellText("Sheets"));
        Assert.Null(data.ObjectDocuments.RowOf(localDoc)!.GetInputError("Sheets"));

        Assert.True(history.Redo()); // возвращаем Sheets = "-5"
        Assert.Equal("-5", allRow.GetCellText("Sheets"));
        Assert.NotNull(allRow.GetInputError("Sheets"));
        Assert.Equal("-5", data.ObjectDocuments.RowOf(localDoc)!.GetCellText("Sheets"));
        Assert.NotNull(data.ObjectDocuments.RowOf(localDoc)!.GetInputError("Sheets"));
    }

    [Fact]
    public void H33_03_UsedOnObject_bulk_plan_checks_staleness_signed_act_change_confirmation_and_rolls_back_mid_failure()
    {
        var catalog = EmptyCatalog("H33-03 Атомарность массовых флагов");
        var acts = new List<Act>();
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => acts, history: history);

        var card1 = data.CreateCard("Арматура А500С", "Металлург");
        var sharedDoc1 = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "А-1" };
        card1.Documents.Add(sharedDoc1);
        var mat1 = data.AddToObject(card1);

        var card2 = data.CreateCard("Проволока Вр-1", "Метиз");
        var sharedDoc2 = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "П-2" };
        card2.Documents.Add(sharedDoc2);
        var mat2 = data.AddToObject(card2);

        var draftAct1 = new Act { NumberBase = 1, WorkName = "Армирование 1", Status = ActStatus.Draft };
        draftAct1.Materials.Add(new ActMaterial { ObjectMaterialId = mat1.Id, DocumentIds = [sharedDoc1.Id] });
        var draftAct2 = new Act { NumberBase = 2, WorkName = "Армирование 2", Status = ActStatus.Draft };
        draftAct2.Materials.Add(new ActMaterial { ObjectMaterialId = mat2.Id, DocumentIds = [sharedDoc2.Id] });
        acts.Add(draftAct1);
        acts.Add(draftAct2);

        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);
        var row1 = data.FindAllObjectDocumentRow(mat1.Id, sharedDoc1.Id)!;
        var row2 = data.FindAllObjectDocumentRow(mat2.Id, sharedDoc2.Id)!;

        // 1. Изменение защищённости акта МЕЖДУ предпросмотром (PlanFlags) и применением (Apply)
        var planBeforeSign = data.AllObjectDocuments.PlanFlags([(row1, "UsedOnObject", false), (row2, "UsedOnObject", false)], "Исключить");
        Assert.True(planBeforeSign.Summary.CanApply);

        draftAct2.Status = ActStatus.Signed; // акт подписали между предпросмотром и Apply!
        Assert.False(planBeforeSign.Apply());
        Assert.True(planBeforeSign.Summary.Protected > 0);
        Assert.True(mat1.Uses(row1.Item.Document));
        Assert.True(mat2.Uses(row2.Item.Document));
        Assert.Contains(sharedDoc1.Id, draftAct1.Materials[0].DocumentIds);
        Assert.Contains(sharedDoc2.Id, draftAct2.Materials[0].DocumentIds);
        draftAct2.Status = ActStatus.Draft;

        // 2. Устаревший план: документ уже исключён (или материал удалён) между Plan и Apply
        var stalePlan = data.AllObjectDocuments.PlanFlags([(row1, "UsedOnObject", false)], "Устаревший план");
        Assert.True(stalePlan.Summary.CanApply);
        data.ConfirmExclude = _ => true;
        Assert.True(data.SetUsedOnObject(mat1, row1.Item.Document, false));
        Assert.False(stalePlan.Apply()); // должен отклонить устаревший план!
        Assert.True(history.Undo()); // возвращаем mat1.Uses == true

        // 3. Отказ пользователя в подтверждении ConfirmExclude -> ничего не меняется
        bool confirmCalled = false;
        data.ConfirmExclude = _ => { confirmCalled = true; return false; };
        var declinedPlan = data.AllObjectDocuments.PlanFlags([(row1, "UsedOnObject", false), (row2, "UsedOnObject", false)], "Отказ");
        Assert.True(declinedPlan.Summary.CanApply);
        Assert.False(declinedPlan.Apply());
        Assert.True(confirmCalled);
        Assert.True(mat1.Uses(row1.Item.Document));
        Assert.True(mat2.Uses(row2.Item.Document));

        // 4. Компенсация при исключении в середине массовой операции (2 документа в 2 материалах)
        data.ConfirmExclude = _ => true;
        int undoCountBefore = history.UndoCount;
        var failingPlan = data.AllObjectDocuments.PlanFlags([(row1, "UsedOnObject", false), (row2, "UsedOnObject", false)], "Сбой в середине");
        Assert.True(failingPlan.Summary.CanApply);

        // Инжектируем сбой при обновлении второй строки во время применения
        int refreshCount = 0;
        void FailOnSecondRefresh(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Item[]" && ++refreshCount == 1)
                throw new InvalidOperationException("Синтетический сбой в середине массовой операции");
        }
        row2.PropertyChanged += FailOnSecondRefresh;
        try
        {
            Assert.Throws<InvalidOperationException>(() => failingPlan.Apply());
        }
        finally
        {
            row2.PropertyChanged -= FailOnSecondRefresh;
        }

        // Проверяем ПОЛНЫЙ откат 1-го и 2-го материалов и их связей с актами!
        Assert.True(mat1.Uses(row1.Item.Document));
        Assert.True(mat2.Uses(row2.Item.Document));
        Assert.Contains(sharedDoc1.Id, draftAct1.Materials[0].DocumentIds);
        Assert.Contains(sharedDoc2.Id, draftAct2.Materials[0].DocumentIds);
        Assert.Equal(undoCountBefore, history.UndoCount);

        // 5. После снятия сбоя массовое исключение с подтверждением проходит атомарно с Undo/Redo
        var okPlan = data.AllObjectDocuments.PlanFlags([(row1, "UsedOnObject", false), (row2, "UsedOnObject", false)], "Успешное исключение");
        Assert.True(okPlan.Apply());
        Assert.False(mat1.Uses(row1.Item.Document));
        Assert.False(mat2.Uses(row2.Item.Document));
        Assert.DoesNotContain(sharedDoc1.Id, draftAct1.Materials[0].DocumentIds);
        Assert.DoesNotContain(sharedDoc2.Id, draftAct2.Materials[0].DocumentIds);

        // Если акт стал подписан до Undo — Undo должен отклониться атомарно, не тронув mat1!
        draftAct2.Status = ActStatus.Signed;
        Assert.Throws<InvalidOperationException>(() => history.Undo());
        Assert.False(mat1.Uses(row1.Item.Document));
        Assert.False(mat2.Uses(row2.Item.Document));
        draftAct2.Status = ActStatus.Draft;

        Assert.True(history.Undo());
        Assert.True(mat1.Uses(row1.Item.Document));
        Assert.True(mat2.Uses(row2.Item.Document));
        Assert.Contains(sharedDoc1.Id, draftAct1.Materials[0].DocumentIds);
        Assert.Contains(sharedDoc2.Id, draftAct2.Materials[0].DocumentIds);

        Assert.True(history.Redo());
        Assert.False(mat1.Uses(row1.Item.Document));
        Assert.False(mat2.Uses(row2.Item.Document));
    }

    [Fact]
    public void H33_03_ObjectDocuments_Mode2_uses_same_unified_atomic_UsedOnObject_planner_with_stale_and_cancelled_act_checks()
    {
        var catalog = EmptyCatalog("H33-03 Mode 2");
        var acts = new List<Act>();
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => acts, history: history);

        var card = data.CreateCard("Швеллер 16П", "СтальЗавод");
        var sharedDoc = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "Ш-1" };
        card.Documents.Add(sharedDoc);
        var mat = data.AddToObject(card);
        data.SelectObjectMaterial(mat);

        var act = new Act { NumberBase = 7, WorkName = "Монтаж балки", Status = ActStatus.Draft };
        act.Materials.Add(new ActMaterial { ObjectMaterialId = mat.Id, DocumentIds = [sharedDoc.Id] });
        acts.Add(act);

        var objDocRow = data.ObjectDocuments.Rows.Single();

        // 1. Акт аннулирован (Cancelled) между PlanFlags и Apply -> отклоняется без мутации
        var plan = data.ObjectDocuments.PlanFlags([(objDocRow, "UsedOnObject", false)], "Исключить");
        Assert.True(plan.Summary.CanApply);
        act.Status = ActStatus.Cancelled;
        Assert.False(plan.Apply());
        Assert.True(plan.Summary.Protected > 0);
        Assert.True(mat.Uses(objDocRow.Item));
        Assert.Contains(sharedDoc.Id, act.Materials[0].DocumentIds);
        act.Status = ActStatus.Draft;

        // 2. Снимок обновлён (экземпляр документа заменён) между PlanFlags и Apply -> устаревший план отклоняется
        var staleAfterSnapshot = data.ObjectDocuments.PlanFlags([(objDocRow, "UsedOnObject", false)], "Исключить после снимка");
        Assert.True(staleAfterSnapshot.Summary.CanApply);
        card.Documents[0].Number = "Ш-1-ОБН";
        Assert.True(data.UpdateMaterialSnapshot(mat));
        Assert.False(staleAfterSnapshot.Apply());
        Assert.True(mat.Uses(data.Catalog.AllDocumentsOf(mat).Single()));
    }

    [Fact]
    public void H331_R01_UsedOnObject_rejects_when_linked_acts_change_during_confirmation_and_requires_new_confirmation()
    {
        var catalog = EmptyCatalog("H331-R01 Изменение связанных актов");
        var acts = new List<Act>();
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => acts, history: history);

        var card = data.CreateCard("Кабель КВВГнг", "КабельЗавод");
        var sharedDoc = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "К-100" };
        card.Documents.Add(sharedDoc);
        var mat = data.AddToObject(card);
        data.SelectObjectMaterial(mat);

        var act1 = new Act { NumberBase = 1, WorkName = "Работа 1", Status = ActStatus.Draft };
        act1.Materials.Add(new ActMaterial { ObjectMaterialId = mat.Id, DocumentIds = [sharedDoc.Id] });
        var act2 = new Act { NumberBase = 2, WorkName = "Работа 2", Status = ActStatus.Draft };
        act2.Materials.Add(new ActMaterial { ObjectMaterialId = mat.Id, DocumentIds = [] });
        acts.Add(act1);
        acts.Add(act2);

        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);
        var allRow = data.FindAllObjectDocumentRow(mat.Id, sharedDoc.Id)!;
        var objRow = data.ObjectDocuments.Rows.Single();

        // 1. Режим 3 (AllObjectDocuments.PlanFlags): во время диалога ConfirmExclude добавляется связь с act2 -> операция должна отклониться!
        int undoBefore = history.UndoCount;
        string? seenPrompt = null;
        data.ConfirmExclude = msg =>
        {
            seenPrompt = msg;
            act2.Materials[0].DocumentIds.Add(sharedDoc.Id); // состав связанных актов изменился во время подтверждения!
            return true;
        };

        var planMode3 = data.AllObjectDocuments.PlanFlags([(allRow, "UsedOnObject", false)], "Исключить");
        Assert.True(planMode3.Summary.CanApply);
        Assert.False(planMode3.Apply());
        Assert.NotNull(seenPrompt);
        Assert.True(planMode3.Summary.Conflicts > 0);
        Assert.True(mat.Uses(allRow.Item.Document));
        Assert.Contains(sharedDoc.Id, act1.Materials[0].DocumentIds);
        Assert.Contains(sharedDoc.Id, act2.Materials[0].DocumentIds);
        Assert.Equal(undoBefore, history.UndoCount);

        // 2. Режим 2 (ObjectDocuments.PlanFlags): во время диалога ConfirmExclude снимается связь с act2 -> операция также должна отклониться!
        data.ConfirmExclude = _ =>
        {
            act2.Materials[0].DocumentIds.Remove(sharedDoc.Id);
            return true;
        };
        var planMode2 = data.ObjectDocuments.PlanFlags([(objRow, "UsedOnObject", false)], "Исключить в Режиме 2");
        Assert.True(planMode2.Summary.CanApply);
        Assert.False(planMode2.Apply());
        Assert.True(planMode2.Summary.Conflicts > 0);
        Assert.True(mat.Uses(objRow.Item));
        Assert.Contains(sharedDoc.Id, act1.Materials[0].DocumentIds);
        Assert.Equal(undoBefore, history.UndoCount);

        // 3. Одиночный SetUsedOnObject: во время ConfirmExclude снова добавляется act2 -> отказ без мутации!
        data.ConfirmExclude = _ =>
        {
            act2.Materials[0].DocumentIds.Add(sharedDoc.Id);
            return true;
        };
        Assert.False(data.SetUsedOnObject(mat, allRow.Item.Document, false));
        Assert.True(mat.Uses(allRow.Item.Document));
        Assert.Contains(sharedDoc.Id, act1.Materials[0].DocumentIds);
        Assert.Contains(sharedDoc.Id, act2.Materials[0].DocumentIds);
        Assert.Equal(undoBefore, history.UndoCount);

        // 4. Повторная операция с новым подтверждением (уже видит оба акта 1 и 2 и состав не меняется) -> успешно применяется!
        string? secondPrompt = null;
        data.ConfirmExclude = msg => { secondPrompt = msg; return true; };
        var freshPlan = data.AllObjectDocuments.PlanFlags([(allRow, "UsedOnObject", false)], "Повторное исключение");
        Assert.True(freshPlan.Summary.CanApply);
        Assert.True(freshPlan.Apply());
        Assert.NotNull(secondPrompt);
        Assert.Contains("1", secondPrompt);
        Assert.Contains("2", secondPrompt);
        Assert.False(mat.Uses(allRow.Item.Document));
        Assert.DoesNotContain(sharedDoc.Id, act1.Materials[0].DocumentIds);
        Assert.DoesNotContain(sharedDoc.Id, act2.Materials[0].DocumentIds);
    }

    [Fact]
    public void H33_04_AllObjectDocuments_updates_live_across_mutations_and_rejects_stale_projection_operations()
    {
        var catalog = EmptyCatalog("H33-04 Актуальность проекции");
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => [], history: history);

        var card = data.CreateCard("Гидроизоляция", "ТехноЗавод");
        var sharedDoc = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат", Number = "Г-1" };
        card.Documents.Add(sharedDoc);
        var mat = data.AddToObject(card);
        data.SelectObjectMaterial(mat);

        // Ленивая загрузка: до первого открытия не загружена
        Assert.False(data.IsAllObjectDocumentsLoaded);

        // Открываем проекцию
        data.EnsureAllObjectDocumentsLoaded();
        Assert.True(data.IsAllObjectDocumentsLoaded);
        Assert.Single(data.AllObjectDocuments.Rows);

        // 1. Добавление документа через ObjectDocuments / AddMaterialDocument СРАЗУ видно в AllObjectDocuments
        var addedDoc = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", new MaterialDocument { Kind = "Паспорт", Number = "П-10" }, null);
        Assert.Equal(2, data.AllObjectDocuments.Rows.Count);
        var addedRow = data.FindAllObjectDocumentRow(mat.Id, addedDoc.Id);
        Assert.NotNull(addedRow);
        Assert.Equal("П-10", addedRow!.GetCellText("Number"));

        // 2. Редактирование реквизита в ObjectDocuments СРАЗУ видно в AllObjectDocuments
        var objDocRow = data.ObjectDocuments.RowOf(addedDoc)!;
        Assert.True(objDocRow.TrySetCellText("Number", "П-10-НОВОЕ", out _));
        Assert.Equal("П-10-НОВОЕ", addedRow.GetCellText("Number"));

        // 3. Обновление снимка общей библиотеки (добавление нового общего документа в карточку) СРАЗУ видно в AllObjectDocuments
        var sharedDoc2 = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Декларация", Number = "Г-2" };
        card.Documents.Add(sharedDoc2);
        Assert.True(data.UpdateMaterialSnapshot(mat));
        Assert.Equal(3, data.AllObjectDocuments.Rows.Count);
        Assert.NotNull(data.FindAllObjectDocumentRow(mat.Id, sharedDoc2.Id));

        // 4. Undo обновления снимка СРАЗУ убирает sharedDoc2 из AllObjectDocuments
        Assert.True(history.Undo());
        Assert.Equal(2, data.AllObjectDocuments.Rows.Count);
        Assert.Null(data.FindAllObjectDocumentRow(mat.Id, sharedDoc2.Id));

        // 5. Устаревшая проекция (явно помечена InvalidateAllObjectDocuments) НЕ должна допускать структурные и массовые операции
        data.InvalidateAllObjectDocuments();
        Assert.Throws<InvalidOperationException>(() => data.AllObjectDocuments.DeleteRows([addedRow]));
        var staleBulk = data.AllObjectDocuments.PlanCells([(addedRow, "Number", "НЕЛЬЗЯ")], "Правка устаревшей проекции");
        Assert.False(staleBulk.Summary.CanApply);
        Assert.False(staleBulk.Apply());
        Assert.Equal("П-10-НОВОЕ", addedDoc.Number);
    }

    private static ObjectCatalog EmptyCatalog(string name) =>
        new(new ObjectSite { Name = name }, [], [], [], [], [], [], [], []);
}
