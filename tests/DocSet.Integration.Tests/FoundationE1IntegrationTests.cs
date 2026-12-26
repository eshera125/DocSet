using DocSet.Application.Acts;
using DocSet.Application.Commands;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class FoundationE1IntegrationTests : IDisposable
{
    private static readonly LibraryChanges NoLibraryChanges = new([], [], [], [], [], [], []);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-fe1-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
        }
    }

    private FileSystemObjectWorkspace Workspace(string sub = "ws") => new(Path.Combine(_root, sub));

    private static ObjectLocation CreateObject(FileSystemObjectWorkspace workspace, string name)
        => ObjectSetup.Create(workspace, name, "ул. Проверки Foundation E, 1", GoldenCaseFiles.Locate().TemplatesDirectory);

    private static ObjectSession Open(FileSystemObjectWorkspace workspace, ObjectLocation location)
        => ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());

    private string SourceFile(string name, string content)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + "-" + name);
        File.WriteAllText(path, content);
        return path;
    }

    private static Act SeedSignedAct(ObjectSession session, int number, string workName)
    {
        var site = session.Catalog.Site;
        var org = session.Catalog.Organizations.FirstOrDefault() ?? new Organization { Name = "ООО «СтройКонтроль»", Requisites = "ИНН 7700000001" };
        if (session.Catalog.Organization(org.Id) is null) session.Catalog.AddOrganization(org);
        site.CustomerId = site.GeneralContractorId = site.DesignerId = org.Id;

        var person = session.Catalog.Persons.FirstOrDefault() ?? new Person { FullName = "Проверяющий И.И.", NrsNumber = "С-77-000001" };
        if (session.Catalog.Person(person.Id) is null) session.Catalog.AddPerson(person);

        var assignment = session.Catalog.Assignments.FirstOrDefault() ?? new PersonAssignment
        {
            PersonId = person.Id,
            OrganizationId = org.Id,
            ObjectId = site.Id,
            Position = "Главный инженер",
            AuthorityDocument = "Приказ №1 от 01.01.2026",
        };
        if (session.Catalog.Assignment(assignment.Id) is null) session.Catalog.AddAssignment(assignment);

        var design = session.Catalog.DesignDocuments.FirstOrDefault() ?? new DesignDocument
        {
            ObjectId = site.Id,
            Code = "КЖ-1",
            Section = "Конструкции железобетонные",
            Sheets = "1-5",
            OrganizationText = org.Name,
        };
        if (session.Catalog.DesignDocument(design.Id) is null) session.Catalog.AddDesignDocument(design);

        var act = session.Commands.CreateAct(session.Catalog).Value!;
        act.NumberBase = number;
        act.WorkName = workName;
        act.StartDate = new DateOnly(2026, 9, 1);
        act.EndDate = new DateOnly(2026, 9, 2);
        act.ActDate = new DateOnly(2026, 9, 3);
        act.NextWorks = "Последующие работы";
        act.Copies = "3";
        act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.Designer, assignment.Id);
        act.AddDesign(design.Id, inPoint2: true, inPoint6: true);

        var lib = new LibraryChanges(session.Catalog.Materials, [], session.Catalog.Organizations, session.Catalog.Persons, [], [], []);
        Assert.True(session.Commands.SaveWorkingSet(lib, session.Catalog, [act], [act], []).IsSuccess);
        Assert.True(session.Commands.ReleaseFinal(act.Id).IsSuccess);
        var released = session.Repository.LoadAct(act.Id)!;
        Assert.True(session.Commands.RegisterActSigning(released, [released], "Подписано").IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [released], [released], []).IsSuccess);
        return session.Repository.LoadAct(act.Id)!;
    }

    [Fact]
    public void E01_Failed_composite_Redo_EditAct_exception_and_deleted_corrected_act_leave_no_stale_ConfirmedDraftOperation()
    {
        var workspace = Workspace("e01-stale-ops");
        var location = CreateObject(workspace, "Объект E-01");
        Guid actId;
        using (var seed = Open(workspace, location))
        {
            actId = SeedSignedAct(seed, 10, "Исходная подписанная работа").Id;
        }

        // 1. EditAct: исключение внутри mutate после BeginSignedCorrection должно откатить статус акта и удалить ConfirmedDraftOperation.
        using (var s1 = Open(workspace, location))
        {
            var act = s1.Repository.LoadAct(actId)!;
            var prompt = s1.Commands.EditAct(act, _ => { }, "Правка");
            Assert.Equal(CommandStatus.ConfirmationRequired, prompt.Status);

            Assert.Throws<InvalidOperationException>(() =>
                s1.Commands.EditAct(act, a =>
                {
                    a.WorkName = "Частичная мутация";
                    throw new InvalidOperationException("Сбой при мутации акта.");
                }, "Правка", prompt.Confirmation!.Fingerprint));

            Assert.Equal(ActStatus.Signed, act.Status);
            Assert.Equal(1, act.Lifecycle.RevisionNumber);
            Assert.Equal("Исходная подписанная работа", act.WorkName);
            var draft = s1.WriteDraft(new(CatalogState.From(s1.Catalog), [act], NoLibraryChanges, [], null, []));
            Assert.Empty(draft!.Draft!.Content.ConfirmedOperations);
            s1.RemoveDraft(draft);
        }

        // 2. Составной Redo (начало корректировки + вторая часть, которая падает) откатывает корректировку и не оставляет ConfirmedDraftOperation.
        using (var s2 = Open(workspace, location))
        {
            var act = s2.Repository.LoadAct(actId)!;
            Guid opId = Guid.Empty;
            string workingFp = string.Empty;
            bool failSecondPart = false;

            var p = s2.Commands.BeginSignedCorrection(act);
            var confirmed = s2.Commands.BeginSignedCorrection(act, p.Confirmation!.Fingerprint);
            Assert.True(confirmed.IsSuccess);
            opId = confirmed.Operation!.OperationId;
            workingFp = ActLifecycleRules.StateFingerprint(act);
            act.WorkName = "Корректировка";

            var corrAction = new DelegateAction(
                "Начало корректировки",
                () => Assert.True(s2.Commands.UndoSignedCorrection(act, opId, workingFp)),
                () =>
                {
                    var req = s2.Commands.BeginSignedCorrection(act).Confirmation!;
                    var rep = s2.Commands.BeginSignedCorrection(act, req.Fingerprint);
                    Assert.True(rep.IsSuccess);
                    opId = rep.Operation!.OperationId;
                    workingFp = ActLifecycleRules.StateFingerprint(act);
                });
            var editAction = new DelegateAction(
                "Правка поля",
                () => act.WorkName = "Исходная подписанная работа",
                () =>
                {
                    if (failSecondPart) throw new InvalidOperationException("Конфликт во второй части составного Redo.");
                    act.WorkName = "Корректировка";
                });

            var group = new CompositeAction("Групповая корректировка", [corrAction, editAction]);
            s2.EditingHistory.Push(group);
            Assert.True(s2.EditingHistory.Undo());
            Assert.Equal(ActStatus.Signed, act.Status);

            failSecondPart = true;
            Assert.Throws<InvalidOperationException>(() => s2.EditingHistory.Redo());
            Assert.Equal(ActStatus.Signed, act.Status);
            Assert.Equal((0, 1), (s2.EditingHistory.UndoCount, s2.EditingHistory.RedoCount));
            var draft = s2.WriteDraft(new(CatalogState.From(s2.Catalog), [act], NoLibraryChanges, [], null, []));
            Assert.Empty(draft!.Draft!.Content.ConfirmedOperations);
            s2.RemoveDraft(draft);
        }

        // 3. Акт переведён в корректировку (SignedEditConfirmationCode), а затем удалён (DeleteReleasedOrSignedConfirmationCode):
        // автосохранённый черновик не должен содержать устаревшее подтверждение корректировки и должен штатно восстанавливаться!
        using (var s3 = Open(workspace, location))
        {
            var act = s3.Repository.LoadAct(actId)!;
            var pEdit = s3.Commands.BeginSignedCorrection(act);
            Assert.True(s3.Commands.BeginSignedCorrection(act, pEdit.Confirmation!.Fingerprint).IsSuccess);

            var pDel = s3.Commands.PrepareDeleteActs([act]);
            Assert.Equal(CommandStatus.ConfirmationRequired, pDel.Status);
            Assert.True(s3.Commands.PrepareDeleteActs([act], pDel.Confirmation!.Fingerprint).IsSuccess);

            var written = s3.WriteDraft(new(CatalogState.From(s3.Catalog), [], NoLibraryChanges, [], null, []));
            Assert.NotNull(written);
            var singleOp = Assert.Single(written!.Draft!.Content.ConfirmedOperations);
            Assert.Equal(ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode, singleOp.ActionCode);
        }

        using (var r3 = Open(workspace, location))
        {
            var entry = Assert.Single(r3.ReadDrafts());
            var restored = r3.RestoreDraft(entry);
            Assert.Empty(restored.Acts);
            var save = r3.Commands.SaveWorkingSet(NoLibraryChanges, r3.Catalog, [], [], [actId], draft: entry);
            Assert.True(save.IsSuccess);
        }
    }

    [Fact]
    public void E05_Cross_tab_material_document_history_preserves_ids_data_file_bindings_and_row_instances_across_save_and_reopen()
    {
        var workspace = Workspace("e05-cross-tab");
        var location = CreateObject(workspace, "Объект E-05");
        string fileAPath = SourceFile("cert-a.pdf", "%PDF-1.4 synthetic A");
        string fileBPath = SourceFile("cert-b.pdf", "%PDF-1.4 synthetic B");
        byte[] fileABytes = File.ReadAllBytes(fileAPath);
        byte[] fileBBytes = File.ReadAllBytes(fileBPath);

        Guid matAId, matBId, docAId, docBId, cardAId, cardDocAId;
        using (var seed = Open(workspace, location))
        {
            var data = new ObjectData(seed.Catalog, () => [], seed.Files, location.Folder, seed.Library.Folder, history: seed.EditingHistory);
            var cardA = data.CreateCard("Материал библиотеки А", "Завод А");
            cardAId = cardA.Id;
            data.SelectCard(cardA);
            var cardDocA = data.CardDocuments.AddRow().Item;
            cardDocA.Kind = "Сертификат соответствия";
            cardDocA.Number = "К-001";
            cardDocAId = cardDocA.Id;

            var matA = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = seed.Catalog.Site.Id, DisplayName = "Материал объекта А" }).Item;
            var matB = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = seed.Catalog.Site.Id, DisplayName = "Материал объекта Б" }).Item;
            matAId = matA.Id;
            matBId = matB.Id;

            data.SelectObjectMaterial(matA);
            var docA = data.ObjectDocuments.AddRow().Item;
            docA.Kind = "Паспорт качества";
            docA.Number = "А-исх";
            docAId = docA.Id;

            data.SelectObjectMaterial(matB);
            var docB = data.ObjectDocuments.AddRow().Item;
            docB.Kind = "Сертификат";
            docB.Number = "Б-исх";
            docBId = docB.Id;

            seed.Save(data.CollectLibraryChanges(), new ObjectChanges([], [], seed.Catalog) { MaterialVersions = data.ObjectMaterialVersionEdits });
            data.AcceptChanges();
        }

        using (var session = Open(workspace, location))
        {
            var acts = new ActGridEditor();
            acts.UseSessionHistory(session.EditingHistory);
            var data = new ObjectData(session.Catalog, () => acts.Rows.Select(r => r.Act), session.Files, location.Folder, session.Library.Folder,
                history: session.EditingHistory);

            var matA = session.Catalog.ObjectMaterial(matAId)!;
            var matB = session.Catalog.ObjectMaterial(matBId)!;

            // 1. Правка документа материала А (реквизиты + привязка файла).
            data.SelectObjectMaterial(matA);
            var rowAInitial = Assert.Single(data.ObjectDocuments.Rows);
            Assert.Equal(docAId, rowAInitial.Item.Id);
            rowAInitial["Number"] = "А-2026";
            data.AttachFile(rowAInitial.Item, fileAPath);
            string expectedHashA = rowAInitial.Item.FileHash!;

            // 2. Переключение на материал Б.
            data.SelectObjectMaterial(matB);
            var rowBInitial = Assert.Single(data.ObjectDocuments.Rows);
            Assert.Equal(docBId, rowBInitial.Item.Id);

            // Проверяем, что вычисляемые поля неактивного rowAInitial используют имя материала А, а не текущего материала Б!
            Assert.Contains("Материал объекта А", rowAInitial.GetCellText("File"));
            Assert.DoesNotContain("Материал объекта Б", rowAInitial.GetCellText("File"));

            // 3. Правка документа материала Б (реквизиты + привязка файла).
            rowBInitial["Number"] = "Б-2026";
            data.AttachFile(rowBInitial.Item, fileBPath);
            string expectedHashB = rowBInitial.Item.FileHash!;

            // 4. Переход на другую вкладку (работаем через стек вкладок Актов/Схем).
            // 5. Undo обеих пар операций (4 шага: файл Б, номер Б, файл А, номер А).
            Assert.True(acts.Undo()); // файл Б
            Assert.True(acts.Undo()); // номер Б
            Assert.True(acts.Undo()); // файл А
            Assert.True(acts.Undo()); // номер А

            Assert.Equal("А-исх", session.Catalog.ObjectMaterial(matAId)!.Documents.Single().Number);
            Assert.Null(session.Catalog.ObjectMaterial(matAId)!.Documents.Single().FilePath);
            Assert.Equal("Б-исх", session.Catalog.ObjectMaterial(matBId)!.Documents.Single().Number);
            Assert.Null(session.Catalog.ObjectMaterial(matBId)!.Documents.Single().FilePath);

            // 6. Redo обеих пар операций.
            Assert.True(acts.Redo()); // номер А
            Assert.True(acts.Redo()); // файл А
            Assert.True(acts.Redo()); // номер Б
            Assert.True(acts.Redo()); // файл Б

            // 7. Повторный выбор каждого материала: те же экземпляры строк и ID, без устаревших строк, актуальные FileState/File.
            data.SelectObjectMaterial(matA);
            var rowAAfter = Assert.Single(data.ObjectDocuments.Rows);
            Assert.Same(rowAInitial, rowAAfter);
            Assert.Equal(docAId, rowAAfter.Item.Id);
            Assert.Equal("А-2026", rowAAfter["Number"]);
            Assert.Equal(expectedHashA, rowAAfter.Item.FileHash);
            Assert.Equal("есть", rowAAfter.GetCellText("FileState"));

            data.SelectObjectMaterial(matB);
            var rowBAfter = Assert.Single(data.ObjectDocuments.Rows);
            Assert.Same(rowBInitial, rowBAfter);
            Assert.Equal(docBId, rowBAfter.Item.Id);
            Assert.Equal("Б-2026", rowBAfter["Number"]);
            Assert.Equal(expectedHashB, rowBAfter.Item.FileHash);
            Assert.Equal("есть", rowBAfter.GetCellText("FileState"));

            // Дополнительно: обновление справочной карточки и пересборка представления (UpdateMaterialSnapshot + Undo/Redo),
            // а также удаление карточки с невалидным вводом в неактивном контексте (не должно блокировать ValidateForSave()).
            var cardA = session.Catalog.Material(cardAId)!;
            var linkedOm = data.AddToObject(cardA);
            data.SelectCard(cardA);
            var addedCardDoc = data.CardDocuments.AddRow().Item;
            addedCardDoc.Kind = "Паспорт";
            addedCardDoc.Number = "К-002";
            Assert.True(data.UpdateMaterialSnapshot(linkedOm));
            data.SelectObjectMaterial(linkedOm);
            Assert.Equal(2, data.ObjectDocuments.Rows.Count);
            Assert.True(acts.Undo()); // откат UpdateMaterialSnapshot -> представление документов перестроено обратно к 1 документу!
            Assert.Single(data.ObjectDocuments.Rows);
            Assert.True(acts.Redo()); // повтор UpdateMaterialSnapshot -> снова 2 документа
            Assert.Equal(2, data.ObjectDocuments.Rows.Count);
            Assert.True(acts.Undo()); // откат UpdateMaterialSnapshot
            Assert.True(acts.Undo()); // откат Number = "К-002"? Нет, прямое присвоение свойства Item не идёт в стек — откат AddRow!
            Assert.Equal(1, data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(linkedOm)!]));

            data.SelectCard(cardA);
            var cardDocRow = Assert.Single(data.CardDocuments.Rows);
            Assert.Equal(cardDocAId, cardDocRow.Item.Id);
            cardDocRow["Sheets"] = "ошибка_в_удаляемой_карточке";
            data.SelectCard(null);
            Assert.NotEmpty(data.ValidateForSave());

            Assert.Equal(1, data.LibraryMaterials.DeleteRows([data.LibraryMaterials.RowOf(cardA)!]));
            Assert.Empty(data.ValidateForSave()); // Карточка удалена -> её неактивный контекст не блокирует сохранение!

            // 8. Сохранение и повторное открытие объекта.
            session.Save(data.CollectLibraryChanges(), new ObjectChanges([], [], session.Catalog)
            {
                MaterialVersions = data.ObjectMaterialVersionEdits,
            });
            data.AcceptChanges();
        }

        using (var reopened = Open(workspace, location))
        {
            var reopenedData = new ObjectData(reopened.Catalog, () => [], reopened.Files, location.Folder, reopened.Library.Folder);
            Assert.Null(reopened.Catalog.Material(cardAId));
            var reopenedMatA = reopened.Catalog.ObjectMaterial(matAId)!;
            var reopenedMatB = reopened.Catalog.ObjectMaterial(matBId)!;
            var persistedDocA = Assert.Single(reopenedMatA.Documents);
            var persistedDocB = Assert.Single(reopenedMatB.Documents);
            Assert.Equal(docAId, persistedDocA.Id);
            Assert.Equal(docBId, persistedDocB.Id);
            Assert.Equal("А-2026", persistedDocA.Number);
            Assert.Equal("Б-2026", persistedDocB.Number);
            Assert.Equal(fileABytes, File.ReadAllBytes(reopenedData.FullPath(persistedDocA)!));
            Assert.Equal(fileBBytes, File.ReadAllBytes(reopenedData.FullPath(persistedDocB)!));
        }
    }
}
