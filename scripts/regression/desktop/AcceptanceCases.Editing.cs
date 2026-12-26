using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public void GridClipboardAndBulkHistory()
    {
        var location = Seed("Grid range");
        var act = SeedAct(location, "Исходная работа");
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        var anchor = SelectCell(main, grid, 0, 5);
        Paste(main, anchor, "Монтаж труб\tУчасток Б", () =>
            Text(grid).Contains("Монтаж труб") && Text(grid).Contains("Участок Б"), selectAll: false);
        Keys(main, anchor, Key.LeftCtrl, Key.Z);
        Until("both cells reverted", () => Text(grid).Contains("Исходная работа") && !Text(grid).Contains("Участок Б"));
        Keys(main, anchor, Key.LeftCtrl, Key.LeftShift, Key.Z);
        Until("both cells reapplied", () => Text(grid).Contains("Монтаж труб") && Text(grid).Contains("Участок Б"));
        Require(CopyText(main, anchor) == "Монтаж труб\r\n", "Grid copy did not return the Unicode TSV value to the clipboard.");
        Save(main, location);
        Keys(main, anchor, Key.LeftCtrl, Key.Z);
        Require(Text(grid).Contains("Монтаж труб") && Text(grid).Contains("Участок Б"), "Undo crossed the save boundary.");
        Close(desktop.Process, main);
        using var saved = Read(_workspace, location);
        var persisted = saved.Repository.LoadAct(act.Id)!;
        Require(persisted.WorkName == "Монтаж труб" && persisted.Level1 == "Участок Б", "Pasted range differs after reopen.");
    }

    public void WorkspaceCrossTabHistory()
    {
        var location = Seed("Cross-tab range");
        var act = SeedAct(location, "Синтетический акт");
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        SelectCell(main, grid, 0, 5);
        OpenActEditor(main);
        Invoke(main, "OutlinePoint6");
        Value(main, "ActNormativeSearch", "Синтетическая норма E-101");
        Invoke(main, "Добавить текст поиска как есть", byName: true);
        Until("normative link added", () => Text(main).Contains("Синтетическая норма E-101"));
        CloseActEditorIfCompact(main);
        Invoke(main, "Object");
        var address = Find(main, "ObjectAddress");
        ((ValuePattern)address.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Другой адрес");
        var save = Find(main, "SaveObject");
        Keys(main, save, Key.LeftCtrl, Key.Z);
        Until("object card reverted", () => Value(address) != "Другой адрес");
        Keys(main, save, Key.LeftCtrl, Key.Z);
        Keys(main, save, Key.LeftCtrl, Key.Y);
        Save(main, location);
        Close(desktop.Process, main);
        using var saved = Read(_workspace, location);
        Require(saved.Catalog.Site.Address != "Другой адрес", "An undone card edit reached SQLite.");
        Require(saved.Repository.LoadAct(act.Id)?.NormativeRefs.Single().Text == "Синтетическая норма E-101",
            "Redo from another tab did not restore the act relation.");
    }

    public void FindReplacePreview()
    {
        var location = Seed("Search and replace");
        var act = SeedAct(location, "Монтаж трубы и трубы");
        long originalRevision = Revision(location);
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        var cell = SelectCell(main, grid, 0, 5);
        Keys(main, cell, Key.LeftCtrl, Key.H);
        Value(main, "GridFindText", "трубы");
        Value(main, "GridReplaceText", "муфты");
        Until("one matching cell", () => Find(main, "GridFindStatus").Current.Name.Contains("Совпадений: 1"));
        Invoke(main, "Просмотр всех замен", byName: true);
        var preview = Notice(desktop.Process, "Монтаж муфты и муфты", "Применить замену?");
        Require(Revision(location) == originalRevision && Text(preview).Contains("Ячеек: 1"), "Preview did not report the original batch.");
        Invoke(preview, "1");
        Invoke(main, "CloseFindBarButton");
        Until("inline find bar closed", () => Locate(main, "GridFindText") is null);
        Until("confirmed replacement applied", () => Text(grid).Contains("Монтаж муфты и муфты"));
        Keys(main, cell, Key.LeftCtrl, Key.Z);
        Until("replacement undone as a group", () => Text(grid).Contains("Монтаж трубы и трубы"));
        Keys(main, cell, Key.LeftCtrl, Key.Y);
        Save(main, location);
        Close(desktop.Process, main);
        using var saved = Read(_workspace, location);
        Require(saved.Repository.LoadAct(act.Id)?.WorkName == "Монтаж муфты и муфты", "Replacement did not persist.");
    }

    public void MaterialsAllDocumentsIntegrity()
    {
        var location = Seed("All docs integrity");
        Guid mat1Id, mat2Id, doc1Id, doc2Id, doc3Id, actId;
        using (var session = Read(_workspace, location))
        {
            var mat1 = new DocSet.Domain.Library.ObjectMaterial
            {
                ObjectId = session.Catalog.Site.Id,
                LegacyId = 1,
                DisplayName = "Кабель ВВГнг-LS",
            };
            var doc1 = new DocSet.Domain.Library.MaterialDocument
            {
                Scope = DocSet.Domain.Library.MaterialDocumentScope.Object,
                Kind = "Сертификат",
                Number = "С-101",
                SheetCount = 2,
            };
            var doc2 = new DocSet.Domain.Library.MaterialDocument
            {
                Scope = DocSet.Domain.Library.MaterialDocumentScope.Object,
                Kind = "Паспорт",
                Number = "П-102",
                SheetCount = 1,
            };
            mat1.Documents.Add(doc1);
            mat1.Documents.Add(doc2);
            session.Catalog.AddObjectMaterial(mat1);

            var mat2 = new DocSet.Domain.Library.ObjectMaterial
            {
                ObjectId = session.Catalog.Site.Id,
                LegacyId = 2,
                DisplayName = "Труба ПНД 32",
            };
            var doc3 = new DocSet.Domain.Library.MaterialDocument
            {
                Scope = DocSet.Domain.Library.MaterialDocumentScope.Object,
                Kind = "Декларация",
                Number = "Д-201",
                SheetCount = 3,
            };
            mat2.Documents.Add(doc3);
            session.Catalog.AddObjectMaterial(mat2);

            var act = new Act
            {
                ObjectId = session.Catalog.Site.Id,
                NumberBase = 11,
                WorkName = "Прокладка кабеля и труб",
            };
            act.Materials.Add(new ActMaterial { ObjectMaterialId = mat1.Id, DocumentIds = [doc1.Id, doc2.Id] });
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));

            mat1Id = mat1.Id;
            mat2Id = mat2.Id;
            doc1Id = doc1.Id;
            doc2Id = doc2.Id;
            doc3Id = doc3.Id;
            actId = act.Id;
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        Invoke(main, "Materials");

        // 1. Открыть Режим 3 («Все документы объекта») и проверить все 3 документа
        Invoke(main, "MaterialsAllDocumentsButton");
        var allHost = Find(main, "AllObjectDocumentsGrid");
        var allGrid = Find(allHost, "Grid");
        Until("all 3 documents visible in mode 3", () =>
            Text(allGrid).Contains("С-101") && Text(allGrid).Contains("П-102") && Text(allGrid).Contains("Д-201"));

        // 2. Прямое редактирование документа в Режиме 3 (колонка 3 = Номер документа; колонка 0 = ☑)
        EditCell(main, allGrid, 0, 3, "С-101-Е2Е");

        // 3. Структурное удаление документа другого материала (row 2 = Д-201) из Режима 3
        var doc3Cell = SelectCell(main, allGrid, 2, 3);
        if (doc3Cell.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selPattern))
            ((SelectionItemPattern)selPattern).Select();
        Invoke(allHost, "Удалить выделенные строки", byName: true);
        Until("doc3 deleted in mode 3", () => !Text(allGrid).Contains("Д-201") && Text(allGrid).Contains("С-101-Е2Е"));

        // 4. Переключение режимов: Режим 1 -> Режим 2 (проверка синхронизации) -> Режим 1 -> Акты -> Материалы -> Режим 3
        Invoke(main, "MaterialsObjectModeButton");
        var objGrid = Find(Find(main, "ObjectRows"), "Grid");
        SelectCell(main, objGrid, 0, 1);
        var docModeToggle = Find(main, "DocumentMode");
        ((TogglePattern)docModeToggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        var mode2Grid = Find(Find(main, "ObjectDocuments"), "Grid");
        Until("mode 2 reflects edit from mode 3", () => Text(mode2Grid).Contains("С-101-Е2Е"));
        ((TogglePattern)docModeToggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();

        ShowActs(main);
        Invoke(main, "Materials");
        Invoke(main, "MaterialsAllDocumentsButton");
        allHost = Find(main, "AllObjectDocumentsGrid");
        allGrid = Find(allHost, "Grid");
        Until("mode 3 intact after section switch", () => Text(allGrid).Contains("С-101-Е2Е") && !Text(allGrid).Contains("Д-201"));

        // 5. Структурный Undo/Redo после переключений режимов и разделов
        Invoke(allHost, "Отменить", byName: true); // Undo удаления Д-201
        Until("structural undo restored doc3", () => Text(allGrid).Contains("Д-201") && Text(allGrid).Contains("С-101-Е2Е"));

        Invoke(allHost, "Отменить", byName: true); // Undo правки С-101-Е2Е -> С-101
        Until("cell undo reverted doc1", () => Text(allGrid).Contains("С-101") && !Text(allGrid).Contains("С-101-Е2Е") && Text(allGrid).Contains("Д-201"));

        Invoke(allHost, "Повторить", byName: true); // Redo правки С-101-Е2Е
        Until("cell redo reapplied doc1", () => Text(allGrid).Contains("С-101-Е2Е") && Text(allGrid).Contains("Д-201"));

        Invoke(allHost, "Повторить", byName: true); // Redo удаления Д-201
        Until("structural redo removed doc3 again", () => Text(allGrid).Contains("С-101-Е2Е") && !Text(allGrid).Contains("Д-201"));

        // 6. Сохранение и закрытие
        Save(main, location);
        Close(desktop.Process, main);

        // 7. Проверка в SQLite
        using (var saved = Read(_workspace, location))
        {
            var savedMat1 = saved.Catalog.ObjectMaterials.Single(m => m.Id == mat1Id);
            var savedMat2 = saved.Catalog.ObjectMaterials.Single(m => m.Id == mat2Id);
            Require(savedMat1.Documents.Count == 2, "Material 1 lost or duplicated documents.");
            Require(savedMat1.Documents.Single(d => d.Id == doc1Id).Number == "С-101-Е2Е", "Edited doc1 number did not persist.");
            Require(savedMat1.Documents.Single(d => d.Id == doc2Id).Number == "П-102", "Untouched doc2 changed unexpectedly.");
            Require(savedMat2.Documents.Count == 0, "Deleted doc3 persisted unexpectedly.");
            var savedAct = saved.Repository.LoadAct(actId)!;
            var actMat = savedAct.Materials.Single(m => m.ObjectMaterialId == mat1Id);
            Require(actMat.DocumentIds.Contains(doc1Id) && actMat.DocumentIds.Contains(doc2Id), "Act links to material 1 were corrupted.");
        }

        // 8. Повторное открытие приложения и проверка UI Режима 3
        var reopened = Start();
        var reopenedMain = reopened.Main;
        Open(reopenedMain, location.Name);
        Invoke(reopenedMain, "Materials");
        Invoke(reopenedMain, "MaterialsAllDocumentsButton");
        var reopenedGrid = Find(Find(reopenedMain, "AllObjectDocumentsGrid"), "Grid");
        Until("reopened mode 3 matches saved state", () =>
            Text(reopenedGrid).Contains("С-101-Е2Е") && Text(reopenedGrid).Contains("П-102") && !Text(reopenedGrid).Contains("Д-201"));
        Close(reopened.Process, reopenedMain);
    }

    public void DraftAfterUndoRecovery()
    {
        var location = Seed("Draft after undo");
        var act = SeedAct(location, "Сохранённая работа");
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        EditCell(main, grid, 0, 5, "Рабочая редакция");
        EditCell(main, grid, 0, 5, "Значение для отмены");
        WaitForDraft(location, draft => draft.Content.Acts.Single().WorkName == "Значение для отмены");
        Keys(main, SelectCell(main, grid, 0, 5), Key.LeftCtrl, Key.Z);
        WaitForDraft(location, draft => draft.Content.Acts.Single().WorkName == "Рабочая редакция");
        driver.Kill(desktop.Process);

        var recovered = Start();
        Invoke(Working(recovered.Main, location.Name));
        Invoke(DraftDialog(recovered.Process), "RestoreDraft");
        ShowActs(recovered.Main);
        Until("restored autosave after undo", () => Text(Find(recovered.Main, "ActsGrid")).Contains("Рабочая редакция"));
        Save(recovered.Main, location);
        Close(recovered.Process, recovered.Main);
        using var saved = Read(_workspace, location);
        Require(saved.Repository.LoadAct(act.Id)?.WorkName == "Рабочая редакция", "Recovery reverted to the pre-undo autosave.");
    }
}
