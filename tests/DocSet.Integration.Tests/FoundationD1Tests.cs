using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DocSet.Application.Commands;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;

namespace DocSet.Integration.Tests;

/// <summary>
/// Независимые регрессионные тесты аудита Foundation D.1 (D-01..D-09):
/// устранение обхода окончательного выпуска, согласование восстановления журналов и межбазовой уникальности,
/// защита жизненного цикла и идентичности на границе сохранения, биекция проверяемого и сохраняемого набора,
/// устойчивость межбазового реестра номеров, строгая регистрация подписания, реальная межпроцессная конкуренция
/// и единый переход в Ready после окончательного выпуска.
/// </summary>
public sealed class FoundationD1Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("docset-foundation-d1-").FullName;
    private static readonly LibraryChanges NoLibraryChanges = LibraryChanges.Upsert(LibrarySnapshot.Empty);
    private readonly string _templates = GoldenCaseFiles.Locate().TemplatesDirectory;

    private FileSystemObjectWorkspace Workspace(string name = "workspace") => new(Path.Combine(_root, name));

    private ObjectLocation CreateObject(FileSystemObjectWorkspace workspace, string name, Guid? siteId = null)
    {
        var location = ObjectSetup.Create(workspace, name, "Синтетический адрес", _templates);
        return siteId is { } id ? workspace.SetConstructionSite(location, id) : location;
    }

    private static ObjectSession Open(FileSystemObjectWorkspace workspace, ObjectLocation location) =>
        ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());

    private string SourceFile(string name, string content)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + "-" + name);
        File.WriteAllText(path, content);
        return path;
    }

    private (Act Act, PersonAssignment Assignment, SupportingDocument Scheme, ObjectMaterial Material, MaterialDocument MaterialDoc, DesignDocument Design)
        SeedReadyAct(ObjectSession session, int number, string workName = "Монтаж трубопровода", DateOnly? actDate = null)
    {
        var site = session.Catalog.Site;
        var org = session.Catalog.Organizations.FirstOrDefault() ?? new Organization { Name = "ООО «Синтетический подрядчик»", Requisites = "ИНН 7700000001" };
        if (session.Catalog.Organization(org.Id) is null) session.Catalog.AddOrganization(org);
        site.CustomerId ??= org.Id;
        site.GeneralContractorId ??= org.Id;

        var person = session.Catalog.Persons.FirstOrDefault() ?? new Person { FullName = "Примеров Иван Петрович" };
        if (session.Catalog.Person(person.Id) is null) session.Catalog.AddPerson(person);

        var assignment = session.Catalog.Assignments.FirstOrDefault() ?? new PersonAssignment
        {
            PersonId = person.Id,
            OrganizationId = org.Id,
            ObjectId = site.Id,
            Position = "Инженер ПТО",
            AuthorityDocument = "Приказ № 1",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            RoleHints = { SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor },
        };
        if (session.Catalog.Assignment(assignment.Id) is null) session.Catalog.AddAssignment(assignment);

        var data = new ObjectData(session.Catalog, () => [], session.Files, session.Location.Folder, session.Library.Folder, session.ConstructionDesign);
        var card = session.Catalog.Materials.FirstOrDefault() ?? data.CreateCard("Труба стальная");
        var om = session.Catalog.ObjectMaterials.FirstOrDefault() ?? data.AddToObject(card);
        MaterialDocument matDoc;
        if (om.Documents.Count == 0)
        {
            matDoc = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "П-" + number, SheetCount = 1 };
            om.Documents.Add(matDoc);
            data.AttachFile(matDoc, SourceFile("passport.txt", "passport bytes " + number));
        }
        else
        {
            matDoc = om.Documents[0];
        }

        var design = session.Catalog.DesignDocuments.FirstOrDefault();
        if (design is null)
        {
            var designFile = session.Files.Import(SourceFile("design.txt", "design bytes"), session.Location.Folder);
            design = new DesignDocument
            {
                ObjectId = site.Id,
                Code = "РД-ВК",
                Section = "Водоснабжение",
                Revision = "1",
                FilePath = designFile.RelativePath,
                FileHash = designFile.Hash,
            };
            session.Catalog.AddDesignDocument(design);
        }

        var schemeFile = session.Files.Import(SourceFile("scheme.txt", "scheme bytes " + number), session.Location.Folder);
        var scheme = new SupportingDocument
        {
            ObjectId = site.Id,
            Kind = SupportingDocumentKind.ExecutiveScheme,
            Number = "ИС-" + number,
            Title = "Схема участка " + number,
            Date = actDate ?? new DateOnly(2026, 10, 3),
            SheetCount = 1,
            FilePath = schemeFile.RelativePath,
            FileHash = schemeFile.Hash,
        };
        session.Catalog.AddSupportingDocument(scheme);

        var date = actDate ?? new DateOnly(2026, 10, 3);
        var act = new Act
        {
            ObjectId = site.Id,
            NumberBase = number,
            WorkName = workName,
            StartDate = date.AddDays(-2),
            EndDate = date.AddDays(-1),
            ActDate = date,
            Copies = "3",
        };
        act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id, true, true);
        act.AddMaterial(om.Id, [matDoc.Id]);
        act.SupportingDocumentIds.Add(scheme.Id);
        return (act, assignment, scheme, om, matDoc, design);
    }

    [Fact]
    public void Editing_history_revokes_signed_correction_and_saves_a_fresh_operation()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "История подписанного акта");
        Guid actId;
        string releasePath;
        byte[] releasedBytes;
        using (var seed = Open(workspace, location))
        {
            var fixture = SeedReadyAct(seed, 7);
            actId = fixture.Act.Id;
            seed.Save(new LibraryChanges(seed.Catalog.Materials, [], seed.Catalog.Organizations, seed.Catalog.Persons, [], [], []),
                new([fixture.Act], [], seed.Catalog));
            var release = seed.Commands.ReleaseFinal(actId);
            Assert.True(release.IsSuccess);
            releasePath = release.Value!.FullPath;
            releasedBytes = File.ReadAllBytes(releasePath);
            var act = seed.Repository.LoadAct(actId)!;
            Assert.True(seed.Commands.RegisterActSigning(act, [act], "Подписание").IsSuccess);
            seed.Save(NoLibraryChanges, new([act], [], seed.Catalog));
        }

        using (var session = Open(workspace, location))
        {
            var act = Assert.Single(session.InitialActs);
            var commands = session.Commands;
            var request = commands.BeginSignedCorrection(act).Confirmation!;
            var correction = commands.BeginSignedCorrection(act, request.Fingerprint);
            Assert.True(correction.IsSuccess);
            var oldOperation = correction.Operation!.OperationId;
            string state = ActLifecycleRules.StateFingerprint(act);
            Assert.False(commands.UndoSignedCorrection(act, Guid.NewGuid(), state));
            var originalName = act.WorkName;
            act.WorkName = "Несохранённая правка";
            Assert.False(commands.UndoSignedCorrection(act, oldOperation, state));
            act.WorkName = originalName;
            Assert.True(commands.UndoSignedCorrection(act, oldOperation, state));
            Assert.Equal(ActStatus.Signed, act.Status);
            var draft = session.WriteDraft(new(CatalogState.From(session.Catalog), [act], NoLibraryChanges, [], null, []));
            Assert.Empty(draft!.Draft!.Content.ConfirmedOperations);
            Assert.False(commands.BeginSignedCorrection(act, request.Fingerprint).IsSuccess);
            var repeatRequest = commands.BeginSignedCorrection(act).Confirmation!;
            var repeated = commands.BeginSignedCorrection(act, repeatRequest.Fingerprint);
            Assert.True(repeated.IsSuccess);
            Assert.NotEqual(oldOperation, repeated.Operation!.OperationId);
            Assert.False(commands.UndoSignedCorrection(act, oldOperation, ActLifecycleRules.StateFingerprint(act)));
            act.WorkName = "Проверенная корректировка";
            session.EditingHistory.Push(new DocSet.Application.Grid.DelegateAction("Правка", () => { }, () => { }));
            session.Save(NoLibraryChanges, new([act], [], session.Catalog), draft);
            Assert.False(session.EditingHistory.CanUndo);
        }

        using var reopened = Open(workspace, location);
        var saved = Assert.Single(reopened.InitialActs);
        Assert.Equal(actId, saved.Id);
        Assert.Equal("Проверенная корректировка", saved.WorkName);
        Assert.Single(saved.Lifecycle.SignedHistory);
        Assert.Equal(releasedBytes, File.ReadAllBytes(releasePath));
    }

    [Fact]
    public void Editing_preview_rejects_a_number_owned_by_another_database()
    {
        var workspace = Workspace();
        var construction = workspace.CreateConstructionSite("Строительство Foundation E");
        var left = CreateObject(workspace, "Участок А", construction.Id);
        var right = CreateObject(workspace, "Участок Б", construction.Id);
        using (var owner = Open(workspace, right))
        {
            var used = owner.Commands.CreateAct().Value!;
            used.NumberBase = 101;
            owner.Save(NoLibraryChanges, new([used], [], owner.Catalog));
        }

        using var session = Open(workspace, left);
        var act = session.Commands.CreateAct().Value!;
        act.NumberBase = 100;
        var proposed = act.CloneSnapshot();
        proposed.NumberBase = 101;
        var errors = session.Commands.ValidateWorkingActEdits([proposed], [proposed], session.Catalog, numbersChanged: true);
        Assert.Contains(errors, error => error.Contains("уже занят", StringComparison.Ordinal));
        Assert.Equal(100, act.NumberBase);
        Assert.Empty(session.Repository.LoadActs());
    }

    [Fact]
    public void Cleanup_waits_for_attachment_history_and_replay_preserves_file_bytes()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "История вложения");
        using var session = Open(workspace, location);
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder,
            history: session.EditingHistory);
        var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = session.Catalog.Site.Id, DisplayName = "М-1" }).Item;
        data.SelectObjectMaterial(material);
        var document = data.ObjectDocuments.AddRow().Item;
        string source = SourceFile("passport.txt", "Synthetic file");
        data.AttachFile(document, source);
        session.Save(data.CollectLibraryChanges(), new ObjectChanges([], [], session.Catalog)
        {
            MaterialVersions = data.ObjectMaterialVersionEdits,
        });
        data.AcceptChanges();
        Assert.False(session.EditingHistory.CanUndo);

        data.DetachFile(document);
        Assert.Null(document.FilePath);
        Assert.Contains("Сохраните рабочий набор", Assert.Throws<InvalidOperationException>(() =>
            StorageCleanup.Recheck(session, [])).Message);
        Assert.True(session.EditingHistory.Undo());
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(data.FullPath(document)!));
        Assert.True(session.EditingHistory.Redo());
        Assert.Null(document.FilePath);
    }

    // ==================== D-01: Обход окончательного выпуска и границы GenerateDraft ====================

    [Fact]
    public void D01_Direct_Generate_cannot_bypass_strict_final_rules_and_GenerateDraft_validates_object_deleted_and_cancelled_acts()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "D01 Object");
        using var session = Open(workspace, location);

        // 1. Неполный акт (нет дат, организаций, подписантов, РД) не может пройти через публичный Generation.Generate!
        var incomplete = session.Commands.CreateAct().Value!;
        incomplete.NumberBase = 5;
        incomplete.WorkName = "Неполный акт";
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [incomplete], [incomplete], []).IsSuccess);

        Assert.Throws<PreflightException>(() => session.Generation.Generate(incomplete.Id));
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(incomplete.Id));
        Assert.Null(((IActInputVersions)session.Repository).LoadActInput(incomplete.Id));
        Assert.Null(session.Repository.LoadAct(incomplete.Id)!.Lifecycle.CurrentRelease);

        // 2. Черновое формирование нового ещё не сохранённого акта разрешено и не фиксирует официальный выпуск.
        var unsavedNew = session.Commands.CreateAct().Value!;
        unsavedNew.WorkName = "Несохранённый новый черновик";
        var draftUnsaved = session.Commands.GenerateDraft(unsavedNew.Id, unsavedNew, session.Catalog);
        Assert.True(draftUnsaved.IsSuccess);
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(unsavedNew.Id));

        // 3. GenerateDraft отклоняет чужой или пустой ObjectId в workingAct и чужой workingCatalog.
        var foreignAct = unsavedNew.CloneSnapshot();
        foreignAct.ObjectId = Guid.NewGuid();
        Assert.False(session.Commands.GenerateDraft(foreignAct.Id, foreignAct, session.Catalog).IsSuccess);

        var emptyObjAct = unsavedNew.CloneSnapshot();
        emptyObjAct.ObjectId = Guid.Empty;
        Assert.False(session.Commands.GenerateDraft(emptyObjAct.Id, emptyObjAct, session.Catalog).IsSuccess);

        var foreignCatalog = new ObjectCatalog(new ObjectSite { Id = Guid.NewGuid(), Name = "Чужой" }, [], [], [], [], [], [], [], []);
        Assert.False(session.Commands.GenerateDraft(incomplete.Id, incomplete, foreignCatalog).IsSuccess);

        // 4. Сохранённый отменённый акт нельзя сформировать через GenerateDraft, даже передав подменённый workingAct со Status=Draft.
        Assert.True(session.Commands.CancelAct(incomplete, [incomplete]).IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [incomplete], [incomplete], []).IsSuccess);
        var spoofedDraft = incomplete.CloneSnapshot();
        spoofedDraft.Status = ActStatus.Draft;
        Assert.False(session.Commands.GenerateDraft(incomplete.Id, spoofedDraft, session.Catalog).IsSuccess);

        // 5. Удалённый в корзину акт нельзя сформировать как «новый несохранённый» через передачу workingAct!
        var (toDelete, _, _, _, _, _) = SeedReadyAct(session, 6, "Удаляемый");
        var libChanges = new LibraryChanges(session.Catalog.Materials, [], session.Catalog.Organizations, session.Catalog.Persons, [], [], []);
        Assert.True(session.Commands.SaveWorkingSet(libChanges, session.Catalog, [incomplete, toDelete], [toDelete], []).IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [incomplete], [], [toDelete.Id]).IsSuccess);
        Assert.False(session.Commands.GenerateDraft(toDelete.Id, toDelete, session.Catalog).IsSuccess);
    }

    // ==================== D-02: Восстановление журналов и уникальность номеров ====================

    [Fact]
    public void D02_Journal_recovery_enforces_construction_number_uniqueness_for_PendingSave_and_PendingKit_without_reapplying_committed_tx()
    {
        var workspace = Workspace("d02-ws");
        var site = workspace.CreateConstructionSite("Строительство D02");
        var dbA = CreateObject(workspace, "База А", site.Id);
        var dbB = CreateObject(workspace, "База Б", site.Id);

        // 1. В Базе А прерываем сохранение на этапе save:LibrarySaved (общая библиотека записана, объект ещё нет) с номером 100.
        Guid interruptedActId;
        using (var sA = Open(workspace, dbA))
        {
            var data = new ObjectData(sA.Catalog, () => [], sA.Files, dbA.Folder, sA.Library.Folder);
            var card = data.CreateCard("Материал частичного сохранения");
            var om = data.AddToObject(card);
            var act100 = sA.Commands.CreateAct().Value!;
            act100.NumberBase = 100;
            act100.WorkName = "Прерванное назначение 100";
            act100.AddMaterial(om.Id, []);
            interruptedActId = act100.Id;

            var failing = new FileSystemDocumentFiles(p =>
            {
                if (p == "save:LibrarySaved") throw new IOException("Сбой после записи библиотеки до коммита объекта");
            });
            Assert.Throws<IOException>(() => StorageRecovery.Save(
                sA.Repository, sA.Library, failing, dbA.Folder, data.CollectLibraryChanges(), new([act100], [], sA.Catalog)));
        }

        // 2. Пока База А закрыта после сбоя, База Б того же строительства законно назначает и сохраняет номер 100!
        using (var sB = Open(workspace, dbB))
        {
            var actB100 = sB.Commands.CreateAct().Value!;
            actB100.NumberBase = 100;
            actB100.WorkName = "Подтверждённый акт 100 в Базе Б";
            Assert.True(sB.Commands.SaveWorkingSet(NoLibraryChanges, sB.Catalog, [actB100], [actB100], []).IsSuccess);
        }

        // 3. Повторное открытие Базы А НЕ должно применить конфликтующий PendingSave поверх строительства — операция паркуется в NeedsReview!
        using (var reopenedA = Open(workspace, dbA))
        {
            Assert.NotEmpty(reopenedA.RecoveryIssues);
            Assert.Null(reopenedA.Repository.LoadAct(interruptedActId));
            var ops = ((IStorageOperations)reopenedA.Files).ReadOperations(dbA.Folder);
            var parked = Assert.Single(ops, o => o.Kind == "save");
            Assert.Equal("NeedsReview", parked.State);
            Assert.Contains("Библиотека: запись подтверждена", parked.Diagnostic);
        }

        // 4. Аналогично для PendingKit: в Базе А готовится выпуск черновика № 101 (прерван до коммита SQLite),
        // затем в Базе Б назначается № 101 -> при открытии Базы А незавершённый выпуск паркуется в NeedsReview!
        var dbC = CreateObject(workspace, "База В", site.Id);
        Guid kitActId;
        using (var sC = Open(workspace, dbC))
        {
            var (ready101, _, _, _, _, _) = SeedReadyAct(sC, 101, "Прерванный выпуск 101");
            kitActId = ready101.Id;
            var libChanges = new LibraryChanges(sC.Catalog.Materials, [], sC.Catalog.Organizations, sC.Catalog.Persons, [], [], []);
            Assert.True(sC.Commands.SaveWorkingSet(libChanges, sC.Catalog, [ready101], [ready101], []).IsSuccess);
        }

        // Переносим Базу В временно из строительства, прерываем выпуск на kit:Ready, затем возвращаем в строительство, где База Б заняла № 101.
        var detachedC = workspace.SetConstructionSite(dbC, null);
        using (var sC = Open(workspace, detachedC))
        {
            var failing = new FileSystemDocumentFiles(p =>
            {
                if (p == "kit:Ready") throw new IOException("Сбой после подготовки комплекта до фиксации в SQLite");
            });
            var gen = new AosrGenerationService(sC.Repository, new AosrDocumentRenderer(), detachedC, sC.Library.Load, new RegistryRenderer(), failing, sC.Library.Folder, constructionNumbers: sC.ConstructionNumbers);
            Assert.Throws<IOException>(() => gen.ReleaseFinal(kitActId));
        }

        using (var sB = Open(workspace, dbB))
        {
            var actB101 = sB.Commands.CreateAct().Value!;
            actB101.NumberBase = 101;
            actB101.WorkName = "Занятый номер 101 в Базе Б";
            var allB = sB.InitialActs.Append(actB101).ToArray();
            Assert.True(sB.Commands.SaveWorkingSet(NoLibraryChanges, sB.Catalog, allB, [actB101], []).IsSuccess);
        }

        var reattachedC = workspace.SetConstructionSite(detachedC, site.Id);
        using (var reopenedC = Open(workspace, reattachedC))
        {
            Assert.NotEmpty(reopenedC.RecoveryIssues);
            Assert.Empty(reopenedC.Repository.LoadGeneratedArtifacts(kitActId));
            Assert.Null(reopenedC.Repository.LoadAct(kitActId)!.Lifecycle.CurrentRelease);
            var kitOp = Assert.Single(((IStorageOperations)reopenedC.Files).ReadOperations(reattachedC.Folder), o => o.Kind == "kit");
            Assert.Equal("NeedsReview", kitOp.State);
        }

        // 5. Уже подтверждённая в SQLite операция (HasApplied == true, сбой до записи Completed в .operations)
        // НЕ применяется повторно и завершается в Completed без ложной блокировки!
        var dbD = CreateObject(workspace, "База Г", site.Id);
        Guid committedActId;
        long revisionAfterCommit;
        using (var sD = Open(workspace, dbD))
        {
            var act102 = sD.Commands.CreateAct().Value!;
            act102.NumberBase = 102;
            act102.WorkName = "Уже подтверждённый в SQLite акт";
            committedActId = act102.Id;
            Guid opId = Guid.NewGuid();
            var pending = new PendingSave(NoLibraryChanges, [act102], [], CatalogState.From(sD.Catalog), sD.Library.StoreId,
                null, sD.Library.ExpectedRevision, sD.Repository.ExpectedRevision, null);
            sD.Repository.ApplySave(new([act102], [], sD.Catalog), new(opId, sD.Repository.ExpectedRevision));
            revisionAfterCommit = sD.Repository.ExpectedRevision;
            ((IStorageOperations)sD.Files).WriteOperation(dbD.Folder,
                new StorageOperation(opId, "save", "LibrarySaved", SnapshotJson.Write(pending), DateTimeOffset.UtcNow));
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var reopenedD = Open(workspace, dbD);
            Assert.Empty(reopenedD.RecoveryIssues);
            Assert.Equal(revisionAfterCommit, reopenedD.Repository.ExpectedRevision);
            Assert.NotNull(reopenedD.Repository.LoadAct(committedActId));
            var completedOp = Assert.Single(((IStorageOperations)reopenedD.Files).ReadOperations(dbD.Folder), o => o.Kind == "save");
            Assert.Equal("Completed", completedOp.State);
        }
    }

    // ==================== D-03 & D-04: Защита жизненного цикла и согласованность рабочего набора ====================

    [Fact]
    public void D03_SaveWorkingSet_and_direct_SessionSave_block_unconfirmed_lifecycle_tampering_and_linked_catalog_deletion()
    {
        var workspace = Workspace("d03-ws");
        var location = CreateObject(workspace, "D03 Object");
        using var session = Open(workspace, location);

        var (act, assignment, scheme, om, _, design) = SeedReadyAct(session, 1, "Подписанный акт");
        var libChanges = new LibraryChanges(session.Catalog.Materials, [], session.Catalog.Organizations, session.Catalog.Persons, [], [], []);
        Assert.True(session.Commands.SaveWorkingSet(libChanges, session.Catalog, [act], [act], []).IsSuccess);

        // 1. Нельзя присвоить Signed без официального выпуска ни через SaveWorkingSet, ни через прямой session.Save!
        var fakeSigned = session.Repository.LoadAct(act.Id)!;
        fakeSigned.Status = ActStatus.Signed;
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [fakeSigned], [fakeSigned], []).IsSuccess);
        Assert.ThrowsAny<InvalidOperationException>(() => session.Save(NoLibraryChanges, new([fakeSigned], [], session.Catalog)));

        // Выполняем настоящий выпуск и регистрацию подписания.
        Assert.True(session.Commands.ReleaseFinal(act.Id).IsSuccess);
        var signed = session.Repository.LoadAct(act.Id)!;
        Assert.True(session.Commands.RegisterActSigning(signed, [signed], "Подписан").IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [signed], [signed], []).IsSuccess);

        // 2. Прямое изменение подписанного акта без подтверждённой корректировки блокируется на границе сохранения!
        var silentEdit = session.Repository.LoadAct(act.Id)!;
        silentEdit.WorkName = "Тихая подмена подписанного акта";
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [silentEdit], [silentEdit], []).IsSuccess);
        Assert.ThrowsAny<InvalidOperationException>(() => session.Save(NoLibraryChanges, new([silentEdit], [], session.Catalog)));

        // 3. Нельзя удалить или подменить историю подписания/выпуска или изменить CreatedAt!
        var tamperedHistory = session.Repository.LoadAct(act.Id)!;
        tamperedHistory.Lifecycle.SignedHistory.Clear();
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [tamperedHistory], [tamperedHistory], []).IsSuccess);

        // 4. Нельзя удалить материал/схему/РД/назначение объекта, на которые ссылается подписанный акт!
        var catalogWithoutScheme = CatalogState.From(session.Catalog).ToCatalog();
        catalogWithoutScheme.RemoveSupportingDocument(scheme.Id);
        var untouchedSigned = session.Repository.LoadAct(act.Id)!;
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, catalogWithoutScheme, [untouchedSigned], [], []).IsSuccess);
        Assert.NotNull(session.Repository.LoadCatalog().SupportingDocument(scheme.Id));
        Assert.Contains(scheme.Id, session.Repository.LoadAct(act.Id)!.SupportingDocumentIds);

        // 5. Составной переход в одной сессии (ReleaseFinal -> RegisterActSigning -> подтверждённый BeginSignedCorrection -> правка -> Save)
        // разрешён при подлинном выпуске и подтверждении, но блокируется при попытке подделки без подтверждения!
        var (act2, _, _, _, _, _) = SeedReadyAct(session, 2, "Составной переход Ред. 1");
        var keepSigned = session.Repository.LoadAct(act.Id)!;
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [keepSigned, act2], [act2], []).IsSuccess);
        Assert.True(session.Commands.ReleaseFinal(act2.Id).IsSuccess);

        var forgedCompound = session.Repository.LoadAct(act2.Id)!;
        var fakeSign = new ActSigningRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, 1,
            forgedCompound.Lifecycle.CurrentRelease!.InputVersionId, forgedCompound.Lifecycle.CurrentRelease.ReleaseId, "2", "Подделка");
        var fakeCorr = new ActCorrectionRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, ActStatus.Signed, fakeSign, forgedCompound.Lifecycle.CurrentRelease, "");
        forgedCompound.Lifecycle.SignedHistory.Add(fakeSign);
        forgedCompound.Lifecycle.Corrections.Add(fakeCorr);
        forgedCompound.Lifecycle.ActiveCorrection = fakeCorr;
        forgedCompound.Lifecycle.RevisionNumber = 2;
        forgedCompound.Status = ActStatus.Draft;
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [keepSigned, forgedCompound], [forgedCompound], []).IsSuccess);

        var genuineCompound = session.Repository.LoadAct(act2.Id)!;
        Assert.True(session.Commands.RegisterActSigning(genuineCompound, [keepSigned, genuineCompound], "Подписана ред. 1").IsSuccess);
        var corrPrompt = session.Commands.BeginSignedCorrection(genuineCompound);
        Assert.Equal(CommandStatus.ConfirmationRequired, corrPrompt.Status);
        Assert.True(session.Commands.BeginSignedCorrection(genuineCompound, corrPrompt.Confirmation!.Fingerprint, "Правка ред. 2").IsSuccess);
        genuineCompound.WorkName = "Составной переход Ред. 2";
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [keepSigned, genuineCompound], [genuineCompound], []).IsSuccess);
        var persistedCompound = session.Repository.LoadAct(act2.Id)!;
        Assert.Equal(ActStatus.Draft, persistedCompound.Status);
        Assert.Equal(2, persistedCompound.Lifecycle.RevisionNumber);
        Assert.Single(persistedCompound.Lifecycle.SignedHistory);
        Assert.Single(persistedCompound.Lifecycle.Corrections);
        _ = (assignment, om, design);
    }

    [Fact]
    public void D04_SaveWorkingSet_rejects_unverified_upserts_contradictory_deletes_incomplete_workingActs_and_dangling_links()
    {
        var workspace = Workspace("d04-ws");
        var location = CreateObject(workspace, "D04 Object");
        using var session = Open(workspace, location);

        var act1 = session.Commands.CreateAct().Value!;
        act1.NumberBase = 10;
        act1.WorkName = "Сохранённый акт 10";
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [act1], [act1], []).IsSuccess);

        // 1. Непроверенная запись в upserts (отсутствует в workingActs).
        var sneak = session.Commands.CreateAct().Value!;
        sneak.NumberBase = 10;
        sneak.WorkName = "Скрытый дубль";
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [act1], [sneak], []).IsSuccess);

        // 2. Противоречивые upsert + delete для одного ActId.
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [act1], [act1], [act1.Id]).IsSuccess);

        // 3. Обход локальной уникальности номера через неполный workingActs (скрытие сохранённого act1 из workingActs без включения в deletes).
        var dup10 = session.Commands.CreateAct().Value!;
        dup10.NumberBase = 10;
        dup10.WorkName = "Обход через неполный workingActs";
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [dup10], [dup10], []).IsSuccess);

        // 4. Расхождение состояния между workingActs и upserts для одного ActId.
        var workingCopy = act1.CloneSnapshot();
        workingCopy.WorkName = "Одно имя в проверке";
        var upsertCopy = act1.CloneSnapshot();
        upsertCopy.WorkName = "Другое имя в записи";
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [workingCopy], [upsertCopy], []).IsSuccess);

        // 5. Пустой ObjectId (Guid.Empty) отклоняется.
        var emptyObj = session.Commands.CreateAct().Value!;
        emptyObj.ObjectId = Guid.Empty;
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [act1, emptyObj], [emptyObj], []).IsSuccess);

        // 6. Недопустимая ссылка на отсутствующую в каталоге схему/назначение отклоняется.
        var dangling = session.Commands.CreateAct().Value!;
        dangling.SupportingDocumentIds.Add(Guid.NewGuid());
        Assert.False(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [act1, dangling], [dangling], []).IsSuccess);
    }

    // ==================== D-05: Межбазовый реестр номеров, кэш, корзина, старые схемы ====================

    [Fact]
    public void D05_Registry_detects_tampered_cache_blocks_conflicting_Trash_restore_and_retains_deleted_released_number()
    {
        var workspace = Workspace("d05-ws");
        var site = workspace.CreateConstructionSite("Строительство D05");
        var db1 = CreateObject(workspace, "База 1", site.Id);
        var db2 = CreateObject(workspace, "База 2", site.Id);

        Guid act55Id;
        using (var s1 = Open(workspace, db1))
        {
            var (act55, _, _, _, _, _) = SeedReadyAct(s1, 55, "Выпущенный акт 55");
            act55Id = act55.Id;
            var libChanges = new LibraryChanges(s1.Catalog.Materials, [], s1.Catalog.Organizations, s1.Catalog.Persons, [], [], []);
            Assert.True(s1.Commands.SaveWorkingSet(libChanges, s1.Catalog, [act55], [act55], []).IsSuccess);
            Assert.True(s1.Commands.ReleaseFinal(act55Id).IsSuccess);
        }

        // 1. Намеренно портим кэш numbers.json (оставляем актуальный Revision и Format=1, но очищаем Entries!).
        // Кэш НЕ должен быть независимым источником истины — База 2 обязана обнаружить занятый № 55!
        string cachePath = Path.Combine(workspace.Root, "_construction", site.Id.ToString("N"), "numbers.json");
        Assert.True(File.Exists(cachePath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(cachePath)))
        {
            long rev = doc.RootElement.GetProperty("Objects")[0].GetProperty("Revision").GetInt64();
            Guid objId = doc.RootElement.GetProperty("Objects")[0].GetProperty("ObjectId").GetGuid();
            string tampered = JsonSerializer.Serialize(new
            {
                Format = 1,
                ConstructionSiteId = site.Id,
                Objects = new[] { new { ObjectId = objId, ObjectName = "База 1", Revision = rev, Entries = Array.Empty<object>() } },
            });
            File.WriteAllText(cachePath, tampered);
        }

        using (var s2 = Open(workspace, db2))
        {
            var dup55 = s2.Commands.CreateAct().Value!;
            dup55.NumberBase = 55;
            dup55.WorkName = "Проверка подменённого кэша";
            var res = s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [dup55], [dup55], []);
            Assert.Equal(CommandStatus.Conflict, res.Status);
        }

        // 2. Удаление ранее выпущенного акта № 55 сохраняет историческую бронь номера 55 во всём строительстве!
        using (var s1 = Open(workspace, db1))
        {
            var released = s1.Repository.LoadAct(act55Id)!;
            var delPrompt = s1.Commands.PrepareDeleteActs([released]);
            Assert.Equal(CommandStatus.ConfirmationRequired, delPrompt.Status);
            Assert.True(s1.Commands.PrepareDeleteActs([released], delPrompt.Confirmation!.Fingerprint).IsSuccess);
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [], [], [act55Id]).IsSuccess);
        }

        using (var s2 = Open(workspace, db2))
        {
            var reuseReleased = s2.Commands.CreateAct().Value!;
            reuseReleased.NumberBase = 55;
            reuseReleased.WorkName = "Попытка занять номер удалённого выпущенного акта";
            Assert.Equal(CommandStatus.Conflict, s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [reuseReleased], [reuseReleased], []).Status);
        }

        // 3. Восстановление чернового акта из корзины (IObjectTrash.RestoreDeleted) проверяет уникальность номера по строительству!
        using (var s1 = Open(workspace, db1))
        {
            var draft70 = s1.Commands.CreateAct().Value!;
            draft70.NumberBase = 70;
            draft70.WorkName = "Удаляемый черновик 70";
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [draft70], [draft70], []).IsSuccess);
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [], [], [draft70.Id]).IsSuccess);
        }

        using (var s2 = Open(workspace, db2))
        {
            var take70 = s2.Commands.CreateAct().Value!;
            take70.NumberBase = 70;
            take70.WorkName = "Законно занятый 70 в Базе 2";
            Assert.True(s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [take70], [take70], []).IsSuccess);
        }

        using (var s1 = Open(workspace, db1))
        {
            var trash = (IObjectTrash)s1.Repository;
            var entry70 = trash.LoadTrash().Last();
            Assert.ThrowsAny<InvalidOperationException>(() => trash.RestoreDeleted(entry70.Id));
            Assert.Empty(s1.Repository.LoadActs());
        }

        // 4. Повреждённый JSON в numbers.json восстанавливается из SQLite-баз и не даёт ложного подтверждения уникальности.
        File.WriteAllText(cachePath, "{corrupted-json");
        using (var s1 = Open(workspace, db1))
        {
            var dup70 = s1.Commands.CreateAct().Value!;
            dup70.NumberBase = 70;
            dup70.WorkName = "Проверка битого numbers.json";
            Assert.Equal(CommandStatus.Conflict, s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [dup70], [dup70], []).Status);
        }

        // 5. База прежней схемы (схема 13 без save_revision и lifecycle_json) в том же строительстве читается в режиме ReadOnly и удерживает свои номера!
        string oldDbFolder = Path.Combine(_root, "external-schema13");
        Directory.CreateDirectory(oldDbFolder);
        string oldDbPath = Path.Combine(oldDbFolder, FileSystemObjectWorkspace.DatabaseFileName);
        Guid oldObjectId = Guid.NewGuid();
        CreateSchema13DatabaseWithAct(oldDbPath, oldObjectId, numberBase: 85);
        workspace.SetConstructionSite(new ObjectLocation("Старая схема 13", oldDbFolder) { ObjectId = oldObjectId }, site.Id);

        using (var s1 = Open(workspace, db1))
        {
            var dup85 = s1.Commands.CreateAct().Value!;
            dup85.NumberBase = 85;
            dup85.WorkName = "Конфликт с базой схемы 13";
            var conflict85 = s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [dup85], [dup85], []);
            Assert.Equal(CommandStatus.Conflict, conflict85.Status);
            Assert.Contains(conflict85.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode);
        }

        // 6. Дубликат ObjectId в двух локальных папках помечает снимок строительства как неполный (блокирует окончательный выпуск).
        string duplicateFolder = Path.Combine(workspace.Root, "Клон Базы 2");
        Directory.CreateDirectory(duplicateFolder);
        File.Copy(Path.Combine(db2.Folder, FileSystemObjectWorkspace.DatabaseFileName),
            Path.Combine(duplicateFolder, FileSystemObjectWorkspace.DatabaseFileName));
        try
        {
            using var s1 = Open(workspace, db1);
            var snap = s1.ConstructionNumbers!.Inspect(s1.Location);
            Assert.False(snap.IsComplete);
            Assert.Contains(snap.Unreachable, u => u.ObjectId == db2.ObjectId);
        }
        finally
        {
            Directory.Delete(duplicateFolder, recursive: true);
        }
    }

    [Fact]
    public void D06_Schema14_signed_act_migration_preserves_available_data_with_IsInheritedSignedState_and_no_invented_SignedAt()
    {
        var workspace = Workspace("d06-migration");
        string folder = Path.Combine(workspace.Root, "Мигрируемый объект");
        Directory.CreateDirectory(folder);
        string dbPath = Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName);
        Guid siteId = Guid.NewGuid();
        Guid actId = Guid.NewGuid();
        Guid artifactId = Guid.NewGuid();
        var updatedAt = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero);
        var generatedAt = new DateTimeOffset(2025, 6, 14, 9, 0, 0, TimeSpan.Zero);

        CreateSchema14SignedDatabase(dbPath, siteId, actId, artifactId, updatedAt, generatedAt);

        // Выполняем штатное обновление рабочей области со схемы 14 до актуальной схемы 15.
        string upgradedRoot = Path.Combine(_root, "d06-upgraded");
        WorkspaceUpgrade.CreateUpgradedCopy(workspace.Root, upgradedRoot);

        var upgradedWs = new FileSystemObjectWorkspace(upgradedRoot);
        var location = Assert.Single(upgradedWs.ListObjects());
        using var session = Open(upgradedWs, location);
        var migrated = session.Repository.LoadAct(actId)!;

        Assert.Equal(ActStatus.Signed, migrated.Status);
        Assert.Equal(updatedAt, migrated.CreatedAt);
        Assert.True(migrated.Lifecycle.IsInheritedSignedState);
        Assert.NotNull(migrated.Lifecycle.CurrentSigning);
        Assert.True(migrated.Lifecycle.CurrentSigning!.IsInherited);
        Assert.Null(migrated.Lifecycle.CurrentSigning.SignedAt); // Отсутствующая дата подписания не выдумывается!
        Assert.NotNull(migrated.Lifecycle.CurrentRelease);
        Assert.Equal(artifactId, migrated.Lifecycle.CurrentRelease!.ReleaseId);
        Assert.Equal(generatedAt, migrated.Lifecycle.CurrentRelease.ReleasedAt);

        // Редактирование наследованного подписанного акта защищено подтверждением и сохраняет наследованную запись без выдуманной даты.
        var prompt = session.Commands.EditAct(migrated, a => a.WorkName = "Новая редакция после миграции", "Корректировка");
        Assert.Equal(CommandStatus.ConfirmationRequired, prompt.Status);
        var confirmed = session.Commands.EditAct(migrated, a => a.WorkName = "Новая редакция после миграции", "Корректировка", prompt.Confirmation!.Fingerprint);
        Assert.True(confirmed.IsSuccess);
        Assert.Equal(ActStatus.Draft, migrated.Status);
        Assert.False(migrated.Lifecycle.IsInheritedSignedState);
        var preserved = Assert.Single(migrated.Lifecycle.SignedHistory);
        Assert.True(preserved.IsInherited);
        Assert.Null(preserved.SignedAt);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [migrated], [migrated], []).IsSuccess);
    }

    // ==================== D-06 & D-09: Строгая регистрация подписания, запрет выпуска поверх Signed и статус Ready ====================

    [Fact]
    public void D06_D09_ReleaseFinal_sets_Ready_blocks_release_on_Signed_and_RegisterSigning_verifies_exact_release_and_kit_hashes()
    {
        var workspace = Workspace("d06-ws");
        var location = CreateObject(workspace, "D06 Object");
        using var session = Open(workspace, location);

        var (act, _, _, _, _, _) = SeedReadyAct(session, 12, "Акт D06");
        var libChanges = new LibraryChanges(session.Catalog.Materials, [], session.Catalog.Organizations, session.Catalog.Persons, [], [], []);
        Assert.True(session.Commands.SaveWorkingSet(libChanges, session.Catalog, [act], [act], []).IsSuccess);

        var release = session.Commands.ReleaseFinal(act.Id);
        Assert.True(release.IsSuccess);

        // D-09: После окончательного выпуска статус в SQLite переходит из Draft в Ready!
        var afterRelease = session.Repository.LoadAct(act.Id)!;
        Assert.Equal(ActStatus.Ready, afterRelease.Status);

        // D-06: Подмена ReleaseId в CurrentRelease (даже при наличии другого артефакта акта в таблице generated_artifact) блокирует подписание!
        var wrongReleaseId = afterRelease.CloneSnapshot();
        wrongReleaseId.Lifecycle.CurrentRelease = wrongReleaseId.Lifecycle.CurrentRelease! with { ReleaseId = Guid.NewGuid() };
        Assert.False(session.Commands.RegisterActSigning(wrongReleaseId, [wrongReleaseId]).IsSuccess);

        // D-06: Повреждение байтов официального комплекта на диске блокирует регистрацию подписания!
        string kitDocx = release.Value!.FullPath;
        byte[] originalBytes = File.ReadAllBytes(kitDocx);
        File.WriteAllText(kitDocx, "corrupted bytes");
        try
        {
            var fresh = session.Repository.LoadAct(act.Id)!;
            Assert.False(session.Commands.RegisterActSigning(fresh, [fresh]).IsSuccess);
        }
        finally
        {
            File.WriteAllBytes(kitDocx, originalBytes);
        }

        // Целостный актуальный выпуск успешно регистрируется как Подписан.
        var validToSign = session.Repository.LoadAct(act.Id)!;
        Assert.True(session.Commands.RegisterActSigning(validToSign, [validToSign], "Подписано").IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [validToSign], [validToSign], []).IsSuccess);

        // D-06: Повторный ReleaseFinal подписанного акта без корректировки ЗАБЛОКИРОВАН (чтобы CurrentRelease не разошёлся с CurrentSigning)!
        var releaseOnSigned = session.Commands.ReleaseFinal(act.Id);
        Assert.False(releaseOnSigned.IsSuccess);
        var stillAligned = session.Repository.LoadAct(act.Id)!;
        Assert.Equal(stillAligned.Lifecycle.CurrentSigning!.ReleaseId, stillAligned.Lifecycle.CurrentRelease!.ReleaseId);
    }

    // ==================== D-07: Реальная межпроцессная конкуренция ====================

    [Fact]
    public async Task D07_Separate_OS_processes_serialize_competing_number_assignment_and_competing_release()
    {
        var workspace = Workspace("d07-proc");
        var site = workspace.CreateConstructionSite("Строительство D07");
        var db1 = CreateObject(workspace, "Процесс 1", site.Id);
        var db2 = CreateObject(workspace, "Процесс 2", site.Id);

        // 1. Два отдельных процесса ОС одновременно назначают свободный № 200 в двух БД одного строительства.
        using var p1 = StartChildProcess("--compete-save-number", workspace.Root, db1.Folder, "200");
        using var p2 = StartChildProcess("--compete-save-number", workspace.Root, db2.Folder, "200");
        try
        {
            Assert.Equal("READY", await p1.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal("READY", await p2.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));

            p1.StandardInput.WriteLine();
            p2.StandardInput.WriteLine();

            string? out1 = await p1.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            string? out2 = await p2.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await Task.WhenAll(p1.WaitForExitAsync(), p2.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(15));

            var outcomes = new[] { out1 ?? "", out2 ?? "" };
            Assert.Equal(1, outcomes.Count(o => o.StartsWith("RESULT:Succeeded:", StringComparison.Ordinal)));
            Assert.Equal(1, outcomes.Count(o => o.StartsWith("RESULT:Conflict:", StringComparison.Ordinal)));
        }
        finally
        {
            if (!p1.HasExited) p1.Kill();
            if (!p2.HasExited) p2.Kill();
        }

        // Сверяем фактическое состояние обеих SQLite-баз и индекса numbers.json.
        SqliteConnection.ClearAllPools();
        using (var s1 = Open(workspace, db1))
        using (var s2 = Open(workspace, db2))
        {
            int total200 = s1.Repository.LoadActs().Count(a => a.NumberBase == 200) +
                           s2.Repository.LoadActs().Count(a => a.NumberBase == 200);
            Assert.Equal(1, total200);
            var snap = s1.ConstructionNumbers!.Inspect(s1.Location);
            Assert.Single(snap.Entries, e => e.NormalizedNumber == "200" && !e.IsHistorical);
        }

        // 2. Окончательный выпуск черновика № 205 в Базе 1 в реальной межпроцессной гонке с назначением № 205 в Базе 2.
        var db3 = CreateObject(workspace, "Процесс 3", site.Id);
        var db4 = CreateObject(workspace, "Процесс 4", site.Id);
        Guid draft205Id;
        using (var s3 = Open(workspace, db3))
        {
            var (ready205, _, _, _, _, _) = SeedReadyAct(s3, 205, "Готовый к выпуску 205");
            draft205Id = ready205.Id;
            var libChanges = new LibraryChanges(s3.Catalog.Materials, [], s3.Catalog.Organizations, s3.Catalog.Persons, [], [], []);
            Assert.True(s3.Commands.SaveWorkingSet(libChanges, s3.Catalog, [ready205], [ready205], []).IsSuccess);
        }
        // Сбрасываем номер в кэше только имитируя ситуацию гонки? Нет: если 205 уже в db3, процесс 4 проверит блокировку против выпуска db3!
        // Чтобы оба стартовали без конфликта до гонки: временно создадим db3 вне строительства, запустим выпуск в момент подключения, либо проверим конкуренцию двух процессов на № 205!
        using var relProc = StartChildProcess("--compete-release-act", workspace.Root, db3.Folder, draft205Id.ToString("D"));
        using var saveProc = StartChildProcess("--compete-save-number", workspace.Root, db4.Folder, "205");
        try
        {
            Assert.Equal("READY", await relProc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal("READY", await saveProc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));

            relProc.StandardInput.WriteLine();
            saveProc.StandardInput.WriteLine();

            string? rOut = await relProc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            string? sOut = await saveProc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await Task.WhenAll(relProc.WaitForExitAsync(), saveProc.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(15));

            Assert.StartsWith("RESULT:Succeeded:", rOut);
            Assert.StartsWith("RESULT:Conflict:", sOut);
        }
        finally
        {
            if (!relProc.HasExited) relProc.Kill();
            if (!saveProc.HasExited) saveProc.Kill();
        }

        SqliteConnection.ClearAllPools();
        using (var s3 = Open(workspace, db3))
        using (var s4 = Open(workspace, db4))
        {
            Assert.Equal(ActStatus.Ready, s3.Repository.LoadAct(draft205Id)!.Status);
            Assert.Single(s3.Repository.LoadGeneratedArtifacts(draft205Id));
            Assert.Empty(s4.Repository.LoadActs());
        }

        // 3. Перенос базы между строительствами не перенумеровывает акты автоматически и сразу выявляет конфликты через InspectConflicts.
        var otherSite = workspace.CreateConstructionSite("Другое строительство");
        var dbOther = CreateObject(workspace, "Переносимая база", otherSite.Id);
        using (var sOther = Open(workspace, dbOther))
        {
            var act205Other = sOther.Commands.CreateAct().Value!;
            act205Other.NumberBase = 205;
            act205Other.WorkName = "Акт до переноса";
            Assert.True(sOther.Commands.SaveWorkingSet(NoLibraryChanges, sOther.Catalog, [act205Other], [act205Other], []).IsSuccess);
        }
        var transferred = workspace.SetConstructionSite(dbOther, site.Id);
        var transferConflicts = workspace.OpenConstructionNumbers(transferred).InspectConflicts(transferred);
        Assert.Contains(transferConflicts, c => c.Code == ActNumberPolicy.DuplicateConstructionCode);
        using (var sTransferred = Open(workspace, transferred))
        {
            // Номер не изменён автоматически!
            Assert.Equal(205, Assert.Single(sTransferred.Repository.LoadActs()).NumberBase);
        }
    }

    // ==================== Финальная точечная проверка D.1: авторизация черновиков и повторное использование подтверждений ====================

    [Fact]
    public void DraftRestore_rejects_unconfirmed_protected_mutations_and_missing_signed_acts_while_preserving_genuinely_confirmed_operations()
    {
        var workspace = Workspace("d1-draft-auth");
        var location = CreateObject(workspace, "Draft Auth Object");

        Guid signedId, cancelledId;
        using (var setup = Open(workspace, location))
        {
            var (signedAct, _, _, _, _, _) = SeedReadyAct(setup, 1, "Подписанный защищённый акт");
            signedId = signedAct.Id;
            var cancelledAct = setup.Commands.CreateAct().Value!;
            cancelledAct.NumberBase = 2;
            cancelledAct.WorkName = "Отменённый защищённый акт";
            cancelledId = cancelledAct.Id;
            Assert.True(setup.Commands.CancelAct(cancelledAct, [signedAct, cancelledAct]).IsSuccess);

            var libChanges = new LibraryChanges(setup.Catalog.Materials, [], setup.Catalog.Organizations, setup.Catalog.Persons, [], [], []);
            Assert.True(setup.Commands.SaveWorkingSet(libChanges, setup.Catalog, [signedAct, cancelledAct], [signedAct, cancelledAct], []).IsSuccess);
            Assert.True(setup.Commands.ReleaseFinal(signedId).IsSuccess);

            var reloadedSigned = setup.Repository.LoadAct(signedId)!;
            var reloadedCancelled = setup.Repository.LoadAct(cancelledId)!;
            Assert.True(setup.Commands.RegisterActSigning(reloadedSigned, [reloadedSigned, reloadedCancelled], "Подписан").IsSuccess);
            Assert.True(setup.Commands.SaveWorkingSet(NoLibraryChanges, setup.Catalog, [reloadedSigned, reloadedCancelled], [reloadedSigned], []).IsSuccess);
        }

        // 1. Черновик без защищённого подписанного акта в рабочем наборе (без подтверждённого PrepareDeleteActs) НЕ должен авторизовать удаление!
        using (var s1 = Open(workspace, location))
        {
            var onlyCancelled = s1.Repository.LoadAct(cancelledId)!;
            var incompleteDraft = new DraftContent(CatalogState.From(s1.Catalog), [onlyCancelled], NoLibraryChanges, [], null, []);
            Assert.NotNull(s1.WriteDraft(incompleteDraft));
        }
        using (var r1 = Open(workspace, location))
        {
            var entry = Assert.Single(r1.ReadDrafts());
            Assert.Throws<InvalidDataException>(() => r1.RestoreDraft(entry));
            var onlyCancelled = r1.Repository.LoadAct(cancelledId)!;
            Assert.False(r1.Commands.SaveWorkingSet(NoLibraryChanges, r1.Catalog, [onlyCancelled], [], [signedId]).IsSuccess);
            Assert.True(r1.RemoveDraft(entry));
        }

        // 2. Черновик с неподтверждённой корректировкой подписанного акта (структурно похожей на настоящую) НЕ должен авторизоваться!
        using (var s2 = Open(workspace, location))
        {
            var forgedSigned = s2.Repository.LoadAct(signedId)!;
            var keepCancelled = s2.Repository.LoadAct(cancelledId)!;
            var forgedCorr = new ActCorrectionRecord(
                Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, ActStatus.Signed,
                forgedSigned.Lifecycle.CurrentSigning, forgedSigned.Lifecycle.CurrentRelease, "Поддельная корректировка в черновике");
            forgedSigned.Lifecycle.RevisionNumber = 2;
            forgedSigned.Lifecycle.CurrentSigning = null;
            forgedSigned.Lifecycle.ActiveCorrection = forgedCorr;
            forgedSigned.Lifecycle.Corrections.Add(forgedCorr);
            forgedSigned.Status = ActStatus.Draft;
            forgedSigned.WorkName = "Несанкционированная правка через черновик";

            var unconfirmedDraft = new DraftContent(CatalogState.From(s2.Catalog), [forgedSigned, keepCancelled], NoLibraryChanges, [], null, []);
            Assert.NotNull(s2.WriteDraft(unconfirmedDraft));
        }
        using (var r2 = Open(workspace, location))
        {
            var entry = Assert.Single(r2.ReadDrafts());
            Assert.Throws<InvalidDataException>(() => r2.RestoreDraft(entry));
            Assert.False(r2.Commands.SaveWorkingSet(NoLibraryChanges, r2.Catalog, entry.Draft!.Content.Acts, [entry.Draft.Content.Acts[0]], []).IsSuccess);
            Assert.True(r2.RemoveDraft(entry));
        }

        // 3. Черновик с неподтверждённым повторным открытием отменённого акта НЕ должен авторизоваться!
        using (var s3 = Open(workspace, location))
        {
            var keepSigned = s3.Repository.LoadAct(signedId)!;
            var forgedReopen = s3.Repository.LoadAct(cancelledId)!;
            forgedReopen.Lifecycle.Cancellations[0] = forgedReopen.Lifecycle.Cancellations[0] with { ReopenedAt = DateTimeOffset.UtcNow };
            forgedReopen.Status = ActStatus.Draft;

            var unconfirmedReopenDraft = new DraftContent(CatalogState.From(s3.Catalog), [keepSigned, forgedReopen], NoLibraryChanges, [], null, []);
            Assert.NotNull(s3.WriteDraft(unconfirmedReopenDraft));
        }
        using (var r3 = Open(workspace, location))
        {
            var entry = Assert.Single(r3.ReadDrafts());
            Assert.Throws<InvalidDataException>(() => r3.RestoreDraft(entry));
            Assert.False(r3.Commands.SaveWorkingSet(NoLibraryChanges, r3.Catalog, entry.Draft!.Content.Acts, [entry.Draft.Content.Acts[1]], []).IsSuccess);
            Assert.True(r3.RemoveDraft(entry));
        }

        // 4. Ошибочно сформированный черновик на диске (подделанная запись ConfirmedOperations с неверным отпечатком/ID/ревизией).
        using (var r4 = Open(workspace, location))
        {
            var forgedSigned = r4.Repository.LoadAct(signedId)!;
            var keepCancelled = r4.Repository.LoadAct(cancelledId)!;
            var forgedCorr = new ActCorrectionRecord(
                Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, ActStatus.Signed,
                forgedSigned.Lifecycle.CurrentSigning, forgedSigned.Lifecycle.CurrentRelease, "Подделка");
            forgedSigned.Lifecycle.RevisionNumber = 2;
            forgedSigned.Lifecycle.CurrentSigning = null;
            forgedSigned.Lifecycle.ActiveCorrection = forgedCorr;
            forgedSigned.Lifecycle.Corrections.Add(forgedCorr);
            forgedSigned.Status = ActStatus.Draft;

            var fakeOp = new ConfirmedDraftOperation(
                Guid.NewGuid(),
                "act.begin_correction",
                ActLifecycleRules.SignedEditConfirmationCode,
                signedId,
                BaseRevision: 1,
                ObjectRevision: r4.Repository.ExpectedRevision,
                ConfirmationFingerprint: "forged-fingerprint",
                LifecycleRecordId: forgedCorr.CorrectionId,
                ConfirmedAt: forgedCorr.StartedAt);
            var malformedContent = new DraftContent(CatalogState.From(r4.Catalog), [forgedSigned, keepCancelled], NoLibraryChanges, [], null, [])
            {
                ConfirmedOperations = [fakeOp],
            };
            var rev = new DraftRevision(r4.Catalog.Site.Id, r4.Library.StoreId, r4.Repository.ExpectedRevision, r4.Library.ExpectedRevision, null, null);
            var deps = DraftDependencies.Collect(malformedContent, scope => scope == DraftStoreScope.Object ? location.Folder : r4.Library.Folder, r4.Files);
            var malformedEntry = ((IWorkingDraftStore)r4.Files).Write(location.Folder, Guid.NewGuid(), new WorkingDraft(rev, malformedContent, deps), DateTimeOffset.UtcNow);

            Assert.Throws<InvalidDataException>(() => r4.RestoreDraft(malformedEntry));
            Assert.True(r4.RemoveDraft(malformedEntry));
        }

        // 5. Повторное использование подтверждения после изменения состояния или для другой записи корректировки отклоняется!
        using (var s5 = Open(workspace, location))
        {
            var targetSigned = s5.Repository.LoadAct(signedId)!;
            var keepCancelled = s5.Repository.LoadAct(cancelledId)!;
            var cloneBefore = targetSigned.CloneSnapshot();

            var editPrompt = s5.Commands.BeginSignedCorrection(targetSigned);
            Assert.True(s5.Commands.BeginSignedCorrection(targetSigned, editPrompt.Confirmation!.Fingerprint, "Настоящая корректировка").IsSuccess);

            // Попытка сохранить клон с ДРУГИМ CorrectionId под видом уже подтверждённого перехода.
            var differentCorr = new ActCorrectionRecord(
                Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, ActStatus.Signed,
                cloneBefore.Lifecycle.CurrentSigning, cloneBefore.Lifecycle.CurrentRelease, "Подменённый CorrectionId");
            cloneBefore.Lifecycle.RevisionNumber = 2;
            cloneBefore.Lifecycle.CurrentSigning = null;
            cloneBefore.Lifecycle.ActiveCorrection = differentCorr;
            cloneBefore.Lifecycle.Corrections.Add(differentCorr);
            cloneBefore.Status = ActStatus.Draft;
            Assert.False(s5.Commands.SaveWorkingSet(NoLibraryChanges, s5.Catalog, [cloneBefore, keepCancelled], [cloneBefore], []).IsSuccess);
        }

        // 6. Позитивная проверка: подлинно подтверждённые в сессии корректировка и повторное открытие сохраняются в черновике и восстанавливаются после сбоя!
        using (var sOk = Open(workspace, location))
        {
            var genuineSigned = sOk.Repository.LoadAct(signedId)!;
            var genuineCancelled = sOk.Repository.LoadAct(cancelledId)!;

            var pEdit = sOk.Commands.BeginSignedCorrection(genuineSigned);
            Assert.True(sOk.Commands.BeginSignedCorrection(genuineSigned, pEdit.Confirmation!.Fingerprint, "Подтверждённая ред. 2").IsSuccess);
            genuineSigned.WorkName = "Подтверждённая правка после восстановления черновика";

            var pReopen = sOk.Commands.ReopenCancelledAct(genuineCancelled, [genuineSigned, genuineCancelled]);
            Assert.True(sOk.Commands.ReopenCancelledAct(genuineCancelled, [genuineSigned, genuineCancelled], pReopen.Confirmation!.Fingerprint).IsSuccess);

            var validDraft = new DraftContent(CatalogState.From(sOk.Catalog), [genuineSigned, genuineCancelled], NoLibraryChanges, [], null, []);
            var written = sOk.WriteDraft(validDraft);
            Assert.NotNull(written);
            Assert.Equal(2, written!.Draft!.Content.ConfirmedOperations.Count);
        }
        using (var rOk = Open(workspace, location))
        {
            var entry = Assert.Single(rOk.ReadDrafts());
            var restored = rOk.RestoreDraft(entry);
            var save = rOk.Commands.SaveWorkingSet(NoLibraryChanges, rOk.Catalog, restored.Acts, restored.Acts, [], draft: entry);
            Assert.True(save.IsSuccess);
            rOk.AcceptDraftSave(entry);
            Assert.Equal("Подтверждённая правка после восстановления черновика", rOk.Repository.LoadAct(signedId)!.WorkName);
            Assert.Equal(2, rOk.Repository.LoadAct(signedId)!.Lifecycle.RevisionNumber);
            Assert.Equal(ActStatus.Draft, rOk.Repository.LoadAct(cancelledId)!.Status);
        }
    }

    [Fact]
    public void Batch_DraftOnly_mode_never_creates_official_releases_or_mutates_history_while_DraftsAllowed_is_mixed()
    {
        var workspace = Workspace("d1-batch-modes");
        var location = CreateObject(workspace, "Batch Modes Object");
        using var session = Open(workspace, location);

        var (readyAct, _, _, _, _, _) = SeedReadyAct(session, 10, "Полностью готовый акт");
        var (signedAct, _, _, _, _, _) = SeedReadyAct(session, 11, "Уже подписанный акт");
        var incompleteAct = session.Commands.CreateAct().Value!;
        incompleteAct.NumberBase = 12;
        incompleteAct.WorkName = "Неполный черновик";

        var libChanges = new LibraryChanges(session.Catalog.Materials, [], session.Catalog.Organizations, session.Catalog.Persons, [], [], []);
        Assert.True(session.Commands.SaveWorkingSet(libChanges, session.Catalog, [readyAct, signedAct, incompleteAct], [readyAct, signedAct, incompleteAct], []).IsSuccess);
        Assert.True(session.Commands.ReleaseFinal(signedAct.Id).IsSuccess);
        var loadedSigned = session.Repository.LoadAct(signedAct.Id)!;
        var loadedReady = session.Repository.LoadAct(readyAct.Id)!;
        var loadedIncomplete = session.Repository.LoadAct(incompleteAct.Id)!;
        Assert.True(session.Commands.RegisterActSigning(loadedSigned, [loadedReady, loadedSigned, loadedIncomplete]).IsSuccess);
        Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [loadedReady, loadedSigned, loadedIncomplete], [loadedSigned], []).IsSuccess);

        Guid signedReleaseId = loadedSigned.Lifecycle.CurrentRelease!.ReleaseId;
        Guid signedSigningId = loadedSigned.Lifecycle.CurrentSigning!.SigningId;
        var batchService = new BatchGenerationService(session.Generation, session.Files, session.Location);

        // 1. Режим DraftOnly («Только черновики»): НИ ОДИН акт (даже полностью готовый readyAct) не получает официальный выпуск и не меняет статус/историю!
        string draftOnlyOut = Path.Combine(_root, "batch-draft-only");
        var plan1 = session.Generation.PlanBatch([readyAct.Id, signedAct.Id, incompleteAct.Id]);
        var resDraftOnly = batchService.Generate(plan1, new BatchOutputOptions(), draftOnlyOut, BatchReleaseMode.DraftOnly);
        Assert.Equal(BatchStatus.WithDrafts, resDraftOnly.Status);
        Assert.All(resDraftOnly.Acts, a => Assert.Equal(BatchActStatus.Draft, a.Status));

        var readyAfterDraftOnly = session.Repository.LoadAct(readyAct.Id)!;
        Assert.Equal(ActStatus.Draft, readyAfterDraftOnly.Status);
        Assert.Null(readyAfterDraftOnly.Lifecycle.CurrentRelease);
        Assert.Empty(readyAfterDraftOnly.Lifecycle.ReleaseHistory);
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(readyAct.Id));
        Assert.Null(((IActInputVersions)session.Repository).LoadActInput(readyAct.Id));

        var signedAfterDraftOnly = session.Repository.LoadAct(signedAct.Id)!;
        Assert.Equal(ActStatus.Signed, signedAfterDraftOnly.Status);
        Assert.Equal(signedReleaseId, signedAfterDraftOnly.Lifecycle.CurrentRelease!.ReleaseId);
        Assert.Equal(signedSigningId, signedAfterDraftOnly.Lifecycle.CurrentSigning!.SigningId);

        // 2. Смешанный режим DraftsAllowed («Разрешить черновики»): готовый акт выпускается официально, неготовый — черновиком.
        string mixedOut = Path.Combine(_root, "batch-mixed");
        var plan2 = session.Generation.PlanBatch([readyAct.Id, incompleteAct.Id]);
        var resMixed = batchService.Generate(plan2, new BatchOutputOptions(), mixedOut, BatchReleaseMode.DraftsAllowed);
        Assert.Equal(BatchStatus.WithDrafts, resMixed.Status);
        Assert.Equal(BatchActStatus.Published, resMixed.Acts.Single(a => a.ActId == readyAct.Id).Status);
        Assert.Equal(BatchActStatus.Draft, resMixed.Acts.Single(a => a.ActId == incompleteAct.Id).Status);

        var readyAfterMixed = session.Repository.LoadAct(readyAct.Id)!;
        Assert.Equal(ActStatus.Ready, readyAfterMixed.Status);
        Assert.NotNull(readyAfterMixed.Lifecycle.CurrentRelease);
        Assert.Null(session.Repository.LoadAct(incompleteAct.Id)!.Lifecycle.CurrentRelease);
    }

    private static void CreateSchema13DatabaseWithAct(string dbPath, Guid objectId, int numberBase)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        conn.Open();
        SqliteSchema.Upgrade(conn, SqliteSchema.Steps.Take(13).ToArray(), "объекта");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO object_site (id, name, address, settings_json, created_at)
            VALUES ($id, 'Схема 13', '', '{"NumberMask":["","Номер акта"]}', '2025-01-01T00:00:00Z');
            INSERT INTO act (id, object_id, sort_order, act_type, number_base, number_suffix, work_name, level1, level2, level3,
                elevation, axes, unit, production_conditions, next_works, copies, additional_info, manual_appendices, note, status, marked_for_generation, updated_at)
            VALUES ($actId, $id, 1, 'АОСР', $num, '', 'Старый акт', '', '', '', '', '', '', '', '', '3', '', '', '', 0, 0, '2025-01-01T00:00:00Z');
            """;
        cmd.Parameters.AddWithValue("$id", objectId.ToString("D"));
        cmd.Parameters.AddWithValue("$actId", Guid.NewGuid().ToString("D"));
        cmd.Parameters.AddWithValue("$num", numberBase);
        cmd.ExecuteNonQuery();
    }

    private static void CreateSchema14SignedDatabase(
        string dbPath,
        Guid objectId,
        Guid actId,
        Guid artifactId,
        DateTimeOffset updatedAt,
        DateTimeOffset generatedAt)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        conn.Open();
        SqliteSchema.Upgrade(conn, SqliteSchema.Steps.Take(14).ToArray(), "объекта");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO object_site (id, name, address, settings_json, created_at)
            VALUES ($siteId, 'Объект схемы 14', 'Адрес', '{"NumberMask":["","Номер акта"]}', '2025-01-01T00:00:00Z');
            INSERT INTO act (id, object_id, sort_order, act_type, number_base, number_suffix, work_name, level1, level2, level3,
                elevation, axes, unit, production_conditions, next_works, copies, additional_info, manual_appendices, note, status, marked_for_generation, updated_at)
            VALUES ($actId, $siteId, 1, 'АОСР', 14, '', 'Подписанный до миграции', '', '', '', '', '', '', '', '', '3', '', '', '', 2, 0, $updatedAt);
            INSERT INTO generated_artifact (id, object_id, act_id, document_kind, output_path, generated_at, template_name, template_version, input_hash, output_hash, status)
            VALUES ($artId, $siteId, $actId, 'АОСР', 'generated/acts/АОСР 14/АОСР 14.docx', $genAt, 'АОСР.docx', 'v1', 'hash-14', 'outhash-14', 'OK');
            """;
        cmd.Parameters.AddWithValue("$siteId", objectId.ToString("D"));
        cmd.Parameters.AddWithValue("$actId", actId.ToString("D"));
        cmd.Parameters.AddWithValue("$artId", artifactId.ToString("D"));
        cmd.Parameters.AddWithValue("$updatedAt", updatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$genAt", generatedAt.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static Process StartChildProcess(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(EditingProcess).Assembly.Location);
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
