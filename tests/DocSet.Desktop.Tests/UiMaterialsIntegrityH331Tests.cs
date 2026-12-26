using System.IO;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class UiMaterialsIntegrityH331Tests
{
    [Fact]
    public void H33_01_Desktop_cross_mode_structural_UndoRedo_save_and_reopen_sqlite()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h331-01-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var actsVm = new ActsViewModel { SuppressDialogs = true };
                ObjectLocation location;
                Guid mat1Id, mat2Id, doc1Id, doc2Id, doc3Id;

                using (var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm))
                {
                    location = shell.CreateObject("H33-01 Объект", "Адрес")!;
                    var data = actsVm.Data!;
                    var matVm = shell.Materials;

                    var mat1 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Арматура А500С" }).Item;
                    var mat2 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Бетон В25" }).Item;
                    matVm.ObjectMaterials!.SelectRow(matVm.ObjectMaterials.Table.RowOf(mat1), "DisplayName");
                    var doc1 = data.AddMaterialDocument(MaterialDocumentScope.Object, "Сертификат", new MaterialDocument { Kind = "Сертификат", Number = "А-001" }, null);
                    matVm.ObjectMaterials.SelectRow(matVm.ObjectMaterials.Table.RowOf(mat2), "DisplayName");
                    var doc2 = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", new MaterialDocument { Kind = "Паспорт", Number = "Б-002" }, null);

                    mat1Id = mat1.Id;
                    mat2Id = mat2.Id;
                    doc1Id = doc1.Id;
                    doc2Id = doc2.Id;

                    // Открываем Режим 3, правим doc1 и удаляем doc2
                    matVm.ShowAllDocumentsCommand.Execute(null);
                    var row1 = data.FindAllObjectDocumentRow(mat1Id, doc1Id)!;
                    var row2 = data.FindAllObjectDocumentRow(mat2Id, doc2Id)!;

                    Assert.True(row1.TrySetCellText("Number", "А-001-ИЗМ", out _));
                    Assert.Equal(1, data.AllObjectDocuments.DeleteRows([row2]));

                    // Переключаемся в другой раздел (Акты) и возвращаемся в Материалы (OnShown!)
                    shell.Section = ShellSection.Acts;
                    shell.Section = ShellSection.Materials;

                    // Переключаемся в Режим 1, добавляем doc3 в mat1
                    matVm.ShowObjectCommand.Execute(null);
                    matVm.ObjectMaterials.SelectRow(matVm.ObjectMaterials.Table.RowOf(mat1), "DisplayName");
                    var doc3 = data.AddMaterialDocument(MaterialDocumentScope.Object, "Протокол", new MaterialDocument { Kind = "Протокол", Number = "ПР-003" }, null);
                    doc3Id = doc3.Id;

                    // Возвращаемся в Режим 3 и выполняем Undo: откатываем doc3, откатываем удаление doc2, затем Redo doc2-delete + Redo? Нет — откатим только doc3 и проверим восстановление doc2!
                    matVm.ShowAllDocumentsCommand.Execute(null);
                    Assert.Equal(2, data.AllObjectDocuments.Rows.Count); // doc1 и doc3

                    actsVm.Undo(); // откатываем добавление doc3
                    Assert.Single(data.AllObjectDocuments.Rows); // только doc1

                    actsVm.Undo(); // откатываем удаление doc2
                    Assert.Equal(2, data.AllObjectDocuments.Rows.Count); // doc1 и doc2
                    Assert.NotNull(data.FindAllObjectDocumentRow(mat1Id, doc1Id));
                    Assert.NotNull(data.FindAllObjectDocumentRow(mat2Id, doc2Id));

                    actsVm.Redo(); // снова удаляем doc2
                    actsVm.Redo(); // снова добавляем doc3
                    Assert.Equal(2, data.AllObjectDocuments.Rows.Count);
                    Assert.NotNull(data.FindAllObjectDocumentRow(mat1Id, doc1Id));
                    Assert.NotNull(data.FindAllObjectDocumentRow(mat1Id, doc3Id));
                    Assert.Null(data.FindAllObjectDocumentRow(mat2Id, doc2Id));

                    Assert.True(actsVm.Save());
                }

                // Повторное открытие из SQLite
                var actsVm2 = new ActsViewModel { SuppressDialogs = true };
                using (var shell2 = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm2))
                {
                    shell2.OpenObjectCommand.Execute(location);
                    var cat2 = actsVm2.Data!.Catalog;
                    var savedMat1 = cat2.ObjectMaterials.Single(m => m.Id == mat1Id);
                    var savedMat2 = cat2.ObjectMaterials.Single(m => m.Id == mat2Id);
                    Assert.Equal(2, savedMat1.Documents.Count);
                    Assert.Equal("А-001-ИЗМ", savedMat1.Documents.Single(d => d.Id == doc1Id).Number);
                    Assert.Equal("ПР-003", savedMat1.Documents.Single(d => d.Id == doc3Id).Number);
                    Assert.Empty(savedMat2.Documents);
                }
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void H33_02_Desktop_unfinished_input_autosave_crash_and_WorkingDraft_recovery_from_AllObjectDocuments()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h331-02-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var actsVm = new ActsViewModel { SuppressDialogs = true };
                ObjectLocation location;
                Guid matId, docId;

                using (var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm))
                {
                    location = shell.CreateObject("H33-02 Черновик", "Адрес")!;
                    var data = actsVm.Data!;
                    var matVm = shell.Materials;

                    var mat = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Труба стальная" }).Item;
                    matVm.ObjectMaterials!.SelectRow(matVm.ObjectMaterials.Table.RowOf(mat), "DisplayName");
                    var doc = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", new MaterialDocument { Kind = "Паспорт", Number = "Т-1", SheetCount = 3 }, null);
                    Assert.True(actsVm.Save());

                    matId = mat.Id;
                    docId = doc.Id;

                    // Открываем Режим 3 и вводим невалидные ValidFrom и Sheets + имитируем активный незавершённый ввод в ячейке Number
                    matVm.ShowAllDocumentsCommand.Execute(null);
                    var row = data.FindAllObjectDocumentRow(matId, docId)!;
                    Assert.True(row.TrySetCellText("ValidFrom", "32.13.2026", out _));
                    Assert.True(row.TrySetCellText("Sheets", "-7", out _));

                    actsVm.CaptureActiveInput = () => actsVm.IdentifyDraftInput(row, "Number", "Т-1-ЧЕРНОВИК");
                    Assert.NotNull(actsVm.IdentifyDraftInput(row, "Number", "Т-1-ЧЕРНОВИК"));

                    // Штатное сохранение должно быть заблокировано ошибками ввода
                    Assert.False(actsVm.Save());

                    // Автосохранение черновика (без штатного Save — имитация сбоя)
                    actsVm.AutosaveDraft();
                    Assert.NotNull(actsVm.Session!.WrittenDraft);
                }

                // Аварийное переоткрытие и восстановление черновика
                var actsVm2 = new ActsViewModel { SuppressDialogs = true };
                using (var shell2 = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm2))
                {
                    shell2.OfferDraft = session =>
                    {
                        var drafts = session.ReadDrafts();
                        Assert.Single(drafts);
                        return session.RestoreDraft(drafts[0]);
                    };
                    shell2.OpenObjectCommand.Execute(location);

                    var data2 = actsVm2.Data!;
                    var matVm2 = shell2.Materials;
                    matVm2.ShowAllDocumentsCommand.Execute(null);

                    var restoredRow = data2.FindAllObjectDocumentRow(matId, docId)!;
                    Assert.Equal("32.13.2026", restoredRow.GetCellText("ValidFrom"));
                    Assert.Equal("-7", restoredRow.GetCellText("Sheets"));
                    Assert.Equal("Т-1-ЧЕРНОВИК", restoredRow.GetCellText("Number"));
                    Assert.NotNull(restoredRow.GetInputError("ValidFrom"));
                    Assert.NotNull(restoredRow.GetInputError("Sheets"));

                    // Сохранение всё ещё заблокировано до исправления ошибок ввода!
                    Assert.False(actsVm2.Save());

                    // После исправления ошибок сохранение проходит успешно
                    Assert.True(restoredRow.TrySetCellText("ValidFrom", "01.05.2026", out _));
                    Assert.True(restoredRow.TrySetCellText("Sheets", "4", out _));
                    Assert.True(actsVm2.Save());
                }
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void H33_04_Desktop_background_recognition_completion_refreshes_AllObjectDocuments_cache_and_Inspector()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h331-04-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var actsVm = new ActsViewModel { SuppressDialogs = true };
                using var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm);
                var location = shell.CreateObject("H33-04 Распознавание", "Адрес")!;
                var data = actsVm.Data!;
                var matVm = shell.Materials;

                var mat = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Кирпич М150" }).Item;
                matVm.ObjectMaterials!.SelectRow(matVm.ObjectMaterials.Table.RowOf(mat), "DisplayName");
                var doc = data.AddMaterialDocument(MaterialDocumentScope.Object, "Сертификат", new MaterialDocument { Kind = "Сертификат", Number = "К-1" }, null);

                string samplePdf = Path.Combine(root, "cert.txt");
                File.WriteAllText(samplePdf, "dummy");
                data.AttachFile(doc, samplePdf);
                Assert.True(actsVm.Save());

                // Открываем Режим 3 — статус распознавания кэшируется как «Не распознавался»
                matVm.ShowAllDocumentsCommand.Execute(null);
                var allRow = data.FindAllObjectDocumentRow(mat.Id, doc.Id)!;
                Assert.Equal("Не распознавался", allRow.GetCellText("RecognitionState"));
                Assert.Empty(matVm.Inspector.RecognitionItems);

                // Записываем завершённый результат распознавания в журнал и уведомляем о завершении (как после фонового распознавания)
                var original = data.CaptureRecognitionOriginal(doc)!;
                var recStore = new JsonRecognitionStore(Path.Combine(data.ObjectFolder!, ".docset", "recognition"));
                var entry = new AutomaticRecognitionEntry(
                    Guid.NewGuid(),
                    doc.Id,
                    mat.Id,
                    original.Version,
                    original.Baseline.FileHash!,
                    DateTimeOffset.UtcNow,
                    AutomaticRecognitionStatus.Recognized,
                    "Распознан автоматически",
                    [],
                    [1],
                    Applied: true);
                recStore.RecordAutomatic(entry);

                // Вызываем стандартное обновление после записи реквизитов (как делает ApplyAutomaticRequisites -> OnFileChanged)
                data.EditMaterialDocumentDates(doc, new MaterialDocumentDates(new MaterialDate(new(2026, 4, 15), DocumentDateMeaning.Issue), null, null));

                // Режим 3 и Инспектор должны показать актуальный статус «Распознан», а не закэшированный «Не распознавался»!
                Assert.Equal("Распознан", allRow.GetCellText("RecognitionState"));
                matVm.Inspector.Refresh();
                Assert.Single(matVm.Inspector.RecognitionItems);
                Assert.Equal("Распознан", matVm.Inspector.RecognitionItems[0].StatusText);
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
