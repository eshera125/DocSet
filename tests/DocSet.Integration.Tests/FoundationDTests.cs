using System.IO.Compression;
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
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

/// <summary>
/// Интеграционные тесты Foundation D (D.1–D.9): безопасное копирование, уникальность номеров
/// по строительству (включая конкурентные операции, внешние и недоступные базы, перенос, бэкап),
/// жизненный цикл, корректировка подписанных актов, трёхуровневая валидация, черновик vs выпуск,
/// исторические редакции и пакетный выпуск.
/// </summary>
public sealed class FoundationDTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("docset-foundation-d-").FullName;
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

    /// <summary>Подготовить полностью валидный для уровня 3 (окончательный выпуск) акт со всеми связями и файлами.</summary>
    private (Act Act, PersonAssignment Assignment, SupportingDocument Scheme, SupportingDocument Protocol, ObjectMaterial Material, MaterialDocument MaterialDoc, DesignDocument Design)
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

        var protoFile = session.Files.Import(SourceFile("protocol.txt", "protocol bytes " + number), session.Location.Folder);
        var protocol = new SupportingDocument
        {
            ObjectId = site.Id,
            Kind = SupportingDocumentKind.TestReport,
            Number = "ПТ-" + number,
            Title = "Протокол испытаний " + number,
            Date = actDate ?? new DateOnly(2026, 10, 3),
            SheetCount = 1,
            FilePath = protoFile.RelativePath,
            FileHash = protoFile.Hash,
        };
        session.Catalog.AddSupportingDocument(protocol);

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
        act.SupportingDocumentIds.AddRange([scheme.Id, protocol.Id]);
        return (act, assignment, scheme, protocol, om, matDoc, design);
    }

    // ==================== D.2: Копирование актов ====================

    [Fact]
    public void Copy_act_persists_through_save_reopen_crash_draft_and_does_not_duplicate_file_bytes()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "Copy Object");
        Guid sourceId, copyId;
        DateTimeOffset sourceCreated;
        int filesBefore;

        using (var session = Open(workspace, location))
        {
            var (source, _, _, _, _, _, _) = SeedReadyAct(session, 10, "Исходная работа");
            sourceId = source.Id;
            sourceCreated = source.CreatedAt;
            session.Save(NoLibraryChanges, new([source], [], session.Catalog));
            Assert.True(session.Commands.ReleaseFinal(sourceId).IsSuccess);
            source = session.Repository.LoadAct(sourceId)!;
            Assert.True(session.Commands.RegisterActSigning(source, [source]).IsSuccess);
            session.Save(NoLibraryChanges, new([source], [], session.Catalog));
            session.AcceptDraftSave(null);

            filesBefore = Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).Length;

            // Копирование подписанного акта.
            var copyResult = session.Commands.CopyActs([source], ActCopyOptions.Full, session.Catalog);
            Assert.True(copyResult.IsSuccess);
            var copy = Assert.Single(copyResult.Value!);
            copyId = copy.Id;

            Assert.NotEqual(source.Id, copy.Id);
            Assert.Null(copy.NumberBase);
            Assert.Equal(string.Empty, ActNumbering.FinalNumber(copy, session.Catalog.Site.Settings.NumberMask));
            Assert.Equal(ActStatus.Draft, copy.Status);
            Assert.Equal(source.StartDate, copy.StartDate);
            Assert.Equal(source.EndDate, copy.EndDate);
            Assert.Equal(source.ActDate, copy.ActDate);
            Assert.True(copy.CreatedAt >= sourceCreated);
            Assert.Empty(copy.Lifecycle.ReleaseHistory);
            Assert.Empty(copy.Lifecycle.SignedHistory);
            Assert.Null(copy.Lifecycle.CurrentSigning);
            Assert.Empty(session.Repository.LoadGeneratedArtifacts(copy.Id));
            Assert.Null(((IActInputVersions)session.Repository).LoadActInput(copy.Id));

            // Нет лишних файловых копий байтов.
            Assert.Equal(filesBefore, Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).Length);

            // Проверка восстановления скопированного акта через черновик Foundation C после аварийного завершения.
            var draftContent = new DraftContent(CatalogState.From(session.Catalog), [source, copy], NoLibraryChanges, [], null, []);
            Assert.NotNull(session.WriteDraft(draftContent));
        }

        // Аварийное восстановление из черновика Foundation C.
        using (var recovered = Open(workspace, location))
        {
            var entry = Assert.Single(recovered.ReadDrafts());
            var restored = recovered.RestoreDraft(entry);
            Assert.Equal(2, restored.Acts.Length);
            var restoredCopy = restored.Acts.Single(a => a.Id == copyId);
            Assert.Null(restoredCopy.NumberBase);
            Assert.Equal(ActStatus.Draft, restoredCopy.Status);

            var save = recovered.Commands.SaveWorkingSet(NoLibraryChanges, recovered.Catalog, restored.Acts, restored.Acts, [], draft: entry);
            Assert.True(save.IsSuccess);
            recovered.AcceptDraftSave(entry);
        }

        // Повторное открытие после штатного сохранения.
        using (var reopened = Open(workspace, location))
        {
            var savedCopy = reopened.Repository.LoadAct(copyId)!;
            var savedSource = reopened.Repository.LoadAct(sourceId)!;
            Assert.Null(savedCopy.NumberBase);
            Assert.Equal(ActStatus.Draft, savedCopy.Status);
            Assert.Equal(savedSource.ActDate, savedCopy.ActDate);
            Assert.Equal(ActStatus.Signed, savedSource.Status);
            Assert.Equal(filesBefore, Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).Length);
        }
    }

    // ==================== D.3: Уникальность номера в пределах строительства ====================

    [Fact]
    public void Number_uniqueness_controls_same_db_cross_db_external_db_different_constructions_and_empty_drafts()
    {
        var workspace = Workspace();
        var siteA = workspace.CreateConstructionSite("Строительство Альфа");
        var siteB = workspace.CreateConstructionSite("Строительство Бета");
        var dbA1 = CreateObject(workspace, "Подрядчик А1", siteA.Id);
        var dbA2 = CreateObject(workspace, "Подрядчик А2", siteA.Id);
        var dbB1 = CreateObject(workspace, "Подрядчик Б1", siteB.Id);

        // Внешняя рабочая база, подключённая к строительству Альфа.
        var externalWorkspace = Workspace("external");
        var externalRaw = ObjectSetup.Create(externalWorkspace, "Внешний подрядчик А3", "Адрес", _templates);
        var dbA3 = workspace.SetConstructionSite(externalRaw, siteA.Id);

        // 1. В базе А1 создаём акт № 25 и два черновика без номеров.
        Guid actA1Id;
        using (var sA1 = Open(workspace, dbA1))
        {
            var (act25, _, _, _, _, _, _) = SeedReadyAct(sA1, 25, "Работа А1");
            actA1Id = act25.Id;
            var draftEmpty1 = sA1.Commands.CreateAct().Value!;
            var draftEmpty2 = sA1.Commands.CreateAct().Value!;
            var save = sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, [act25, draftEmpty1, draftEmpty2], [act25, draftEmpty1, draftEmpty2], []);
            Assert.True(save.IsSuccess);

            // Попытка окончательного выпуска черновика без номера запрещена.
            var releaseNoNum = sA1.Commands.ReleaseFinal(draftEmpty1.Id);
            Assert.Equal(CommandStatus.Blocked, releaseNoNum.Status);
            Assert.Contains(releaseNoNum.Errors, e => e.Code == "act.number.missing");

            // Попытка добавить второй акт с тем же № 25 в той же базе А1 блокируется.
            var dupLocal = new Act { ObjectId = sA1.Catalog.Site.Id, NumberBase = 25, WorkName = "Дубль локальный" };
            var dupLocalSave = sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, [act25, draftEmpty1, draftEmpty2, dupLocal], [dupLocal], []);
            Assert.Equal(CommandStatus.Conflict, dupLocalSave.Status);
            Assert.Contains(dupLocalSave.Errors, e => e.Code == ActNumberPolicy.DuplicateLocalCode);

            // Смена номера самого акта 25 -> 26 (исключает сам себя по ActId).
            act25.NumberBase = 26;
            var renameSelf = sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, [act25, draftEmpty1, draftEmpty2], [act25], []);
            Assert.True(renameSelf.IsSuccess);
            act25.NumberBase = 25;
            Assert.True(sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, [act25, draftEmpty1, draftEmpty2], [act25], []).IsSuccess);
        }

        // 2. Две одновременно открытые сессии А1 и А2 одного строительства: А2 не может занять № 25.
        using (var sA1 = Open(workspace, dbA1))
        using (var sA2 = Open(workspace, dbA2))
        {
            var (conflictA2, _, _, _, _, _, _) = SeedReadyAct(sA2, 25, "Конфликт в А2");
            var saveConflict = sA2.Commands.SaveWorkingSet(NoLibraryChanges, sA2.Catalog, [conflictA2], [conflictA2], []);
            Assert.Equal(CommandStatus.Conflict, saveConflict.Status);
            Assert.Contains(saveConflict.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode && e.Message.Contains("Подрядчик А1"));

            // Назначаем свободный № 27 в А2 -> успешно.
            conflictA2.NumberBase = 27;
            Assert.True(sA2.Commands.SaveWorkingSet(NoLibraryChanges, sA2.Catalog, [conflictA2], [conflictA2], []).IsSuccess);
            Assert.True(sA2.Commands.ReleaseFinal(conflictA2.Id).IsSuccess);
            _ = sA1;
        }

        // 3. Внешняя база А3 того же строительства видит № 25 и № 27 и не может занять их.
        using (var sA3 = Open(workspace, dbA3))
        {
            var (conflictExt, _, _, _, _, _, _) = SeedReadyAct(sA3, 27, "Конфликт внешней базы");
            var saveExt = sA3.Commands.SaveWorkingSet(NoLibraryChanges, sA3.Catalog, [conflictExt], [conflictExt], []);
            Assert.Equal(CommandStatus.Conflict, saveExt.Status);
            Assert.Contains(saveExt.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode);

            conflictExt.NumberBase = 28;
            Assert.True(sA3.Commands.SaveWorkingSet(NoLibraryChanges, sA3.Catalog, [conflictExt], [conflictExt], []).IsSuccess);
        }

        // 4. В другом строительстве Бета номер 25 РАЗРЕШЁН.
        using (var sB1 = Open(workspace, dbB1))
        {
            var (sameInOtherSite, _, _, _, _, _, _) = SeedReadyAct(sB1, 25, "Работа в другом строительстве");
            Assert.True(sB1.Commands.SaveWorkingSet(NoLibraryChanges, sB1.Catalog, [sameInOtherSite], [sameInOtherSite], []).IsSuccess);
            Assert.True(sB1.Commands.ReleaseFinal(sameInOtherSite.Id).IsSuccess);
        }

        // 5. Недоступная внешняя база А3: черновик в А1 сохраняется с предупреждением, окончательный выпуск блокируется!
        string offlineExternal = Path.Combine(_root, "external-offline");
        Directory.Move(externalRaw.Folder, offlineExternal);
        try
        {
            using var sA1 = Open(workspace, dbA1);
            var (draft30, _, _, _, _, _, _) = SeedReadyAct(sA1, 30, "При недоступной внешней базе");
            var acts = sA1.InitialActs.Append(draft30).ToArray();
            var saveDraft = sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, acts, [draft30], []);
            Assert.True(saveDraft.IsSuccess);
            Assert.Contains(saveDraft.Warnings, w => w.Code == ActNumberPolicy.VerificationIncompleteCode);

            var releaseBlocked = sA1.Commands.ReleaseFinal(draft30.Id);
            Assert.Equal(CommandStatus.Blocked, releaseBlocked.Status);
            Assert.Contains(releaseBlocked.Errors, e => e.Code == ActNumberPolicy.VerificationIncompleteCode);
        }
        finally
        {
            Directory.Move(offlineExternal, externalRaw.Folder);
        }

        // 6. Перенос базы Б1 в строительство Альфа: существующий дубликат № 25 диагностируется и блокирует выпуск.
        var movedB1 = workspace.SetConstructionSite(dbB1, siteA.Id);
        using (var sMoved = Open(workspace, movedB1))
        {
            var act25B = sMoved.InitialActs.Single();
            var check = sMoved.Commands.Validate(act25B, ValidationLevel.FinalRelease);
            Assert.False(check.IsValid);
            Assert.Contains(check.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode);
            Assert.Equal(CommandStatus.Blocked, sMoved.Commands.ReleaseFinal(act25B.Id).Status);
        }

        // 7. Исторический и отменённый номер не освобождается автоматически для другого ActId.
        using (var sA1 = Open(workspace, dbA1))
        {
            var act25 = sA1.Repository.LoadAct(actA1Id)!;
            Assert.True(sA1.Commands.CancelAct(act25, sA1.InitialActs).IsSuccess);
            Assert.True(sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, sA1.InitialActs.Select(a => a.Id == act25.Id ? act25 : a).ToArray(), [act25], []).IsSuccess);

            var otherAct = new Act { ObjectId = sA1.Catalog.Site.Id, NumberBase = 25, WorkName = "Повтор отменённого номера" };
            var all = sA1.Repository.LoadActs().Append(otherAct).ToArray();
            var reuseCancelled = sA1.Commands.SaveWorkingSet(NoLibraryChanges, sA1.Catalog, all, [otherAct], []);
            Assert.Equal(CommandStatus.Conflict, reuseCancelled.Status);
            Assert.Contains(reuseCancelled.Errors, e => e.Code == ActNumberPolicy.CancelledConflictCode);
        }
    }

    [Fact]
    public async Task Concurrent_number_assignment_and_concurrent_final_release_allow_only_one_winner()
    {
        var workspace = Workspace();
        var site = workspace.CreateConstructionSite("Конкурентное строительство");
        var db1 = CreateObject(workspace, "Подрядчик 1", site.Id);
        var db2 = CreateObject(workspace, "Подрядчик 2", site.Id);

        // Конкурентное назначение одного номера № 50 из двух одновременно открытых сессий.
        using (var s1 = Open(workspace, db1))
        using (var s2 = Open(workspace, db2))
        {
            var (a1, _, _, _, _, _, _) = SeedReadyAct(s1, 50, "Гонка 1");
            var (a2, _, _, _, _, _, _) = SeedReadyAct(s2, 50, "Гонка 2");
            using var barrier = new Barrier(2);
            var t1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [a1], [a1], []);
            });
            var t2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [a2], [a2], []);
            });
            var results = await Task.WhenAll(t1, t2);
            Assert.Equal(1, results.Count(r => r.IsSuccess));
            Assert.Equal(1, results.Count(r => r.Status == CommandStatus.Conflict));
        }

        // Конкурентный окончательный выпуск предустановленного в старых базах дубля № 60 — блокирует обе стороны.
        Guid r1Id, r2Id;
        using (var s1 = Open(workspace, db1))
        {
            var (r1, _, _, _, _, _, _) = SeedReadyAct(s1, 60, "Выпуск 1");
            r1Id = r1.Id;
            s1.Repository.SaveChanges(new([r1], [], s1.Catalog));
        }
        using (var s2 = Open(workspace, db2))
        {
            var (r2, _, _, _, _, _, _) = SeedReadyAct(s2, 60, "Выпуск 2");
            r2Id = r2.Id;
            s2.Repository.SaveChanges(new([r2], [], s2.Catalog));
        }
        using (var s1 = Open(workspace, db1))
        using (var s2 = Open(workspace, db2))
        {
            using var barrier = new Barrier(2);
            var t1 = Task.Run(() => { barrier.SignalAndWait(); return s1.Commands.ReleaseFinal(r1Id); });
            var t2 = Task.Run(() => { barrier.SignalAndWait(); return s2.Commands.ReleaseFinal(r2Id); });
            var releases = await Task.WhenAll(t1, t2);
            Assert.All(releases, r => Assert.Equal(CommandStatus.Blocked, r.Status));
        }
    }

    [Fact]
    public void Number_uniqueness_survives_foundation_c_backup_and_restore()
    {
        var workspace = Workspace("source-ws");
        var site = workspace.CreateConstructionSite("Строительство для копии");
        var db1 = CreateObject(workspace, "База 1", site.Id);
        var db2 = CreateObject(workspace, "База 2", site.Id);
        using (var s1 = Open(workspace, db1))
        {
            var (act, _, _, _, _, _, _) = SeedReadyAct(s1, 77, "В архиве");
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [act], [act], []).IsSuccess);
            Assert.True(s1.Commands.ReleaseFinal(act.Id).IsSuccess);
        }

        string backupDir = Path.Combine(_root, "backup-d3");
        string restoredDir = Path.Combine(_root, "restored-d3");
        var backup = new WorkspaceBackup("foundation-d-test");
        backup.Create(workspace.Root, backupDir, ExternalDatabaseBackup.Include);
        backup.Restore(backupDir, restoredDir);

        var restoredWs = new FileSystemObjectWorkspace(restoredDir);
        var restoredDb2 = restoredWs.ListObjects().Single(o => o.Name == "База 2");
        using var s2 = Open(restoredWs, restoredDb2);
        var (conflict, _, _, _, _, _, _) = SeedReadyAct(s2, 77, "Конфликт после восстановления");
        var result = s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [conflict], [conflict], []);
        Assert.Equal(CommandStatus.Conflict, result.Status);
        Assert.Contains(result.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode);
    }

    // ==================== D.4, D.5, D.6, D.7, D.8, D.9: Выпуск, валидация, корректировка, история, пакет ====================

    [Fact]
    public void Draft_generation_final_release_validation_signed_correction_and_historical_reproduction()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "Lifecycle Object");
        Guid actId;
        Guid firstInputId;
        string firstDocxPath;
        string firstDocxHash;

        using (var session = Open(workspace, location))
        {
            // 1. Черновое формирование при неполных реквизитах (без номера, без дат, без подписантов).
            var incomplete = session.Commands.CreateAct().Value!;
            incomplete.WorkName = "";
            Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [incomplete], [incomplete], []).IsSuccess);

            var draftResult = session.Commands.GenerateDraft(incomplete.Id, incomplete, session.Catalog);
            Assert.True(draftResult.IsSuccess);
            var draftOutcome = draftResult.Value!;
            Assert.Equal(ReleaseIntent.Draft, draftOutcome.Intent);
            Assert.StartsWith(location.GeneratedDraftsFolder, draftOutcome.KitFolder, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Draft", draftOutcome.Manifest!.ReleaseKind);
            Assert.NotEmpty(draftOutcome.Preflight.Warnings);
            Assert.Equal(ActStatus.Draft, session.Repository.LoadAct(incomplete.Id)!.Status);
            Assert.Empty(session.Repository.LoadGeneratedArtifacts(incomplete.Id));
            Assert.Null(((IActInputVersions)session.Repository).LoadActInput(incomplete.Id));

            // Окончательный выпуск этого же неполного акта заблокирован (уровень 3).
            var blockedFinal = session.Commands.ReleaseFinal(incomplete.Id);
            Assert.Equal(CommandStatus.Blocked, blockedFinal.Status);
            Assert.Contains(blockedFinal.Errors, e => e.Code == "act.number.missing");
            Assert.Contains(blockedFinal.Errors, e => e.Code == "act.work_name.missing");

            // 2. Создаём готовый акт с просроченным назначением и плохой хронологией -> блокируется и в одиночном, и в пакетном ReadyOnly!
            var (act, assignment, _, _, _, _, _) = SeedReadyAct(session, 1, "Редакция 1 работ", new DateOnly(2026, 10, 10));
            actId = act.Id;
            assignment.ValidTo = new DateOnly(2026, 9, 30); // просрочено на дату акта 10.10.2026!
            act.EndDate = new DateOnly(2026, 10, 12); // дата акта 10.10 раньше окончания работ 12.10!
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));

            var singleBad = session.Commands.ReleaseFinal(actId);
            Assert.Equal(CommandStatus.Blocked, singleBad.Status);
            Assert.Contains(singleBad.Errors, e => e.Code == "signatory.assignment_expired");
            Assert.Contains(singleBad.Errors, e => e.Code == "act.dates.act_before_end");

            var batchPlanBad = session.Generation.PlanBatch([actId]);
            var badItem = Assert.Single(batchPlanBad.Acts);
            Assert.False(badItem.IsReady);
            Assert.False(badItem.CanRelease(BatchReleaseMode.ReadyOnly));
            Assert.Contains(badItem.ValidationDiagnostics, d => d.Code == "signatory.assignment_expired");
            Assert.Contains(badItem.ValidationDiagnostics, d => d.Code == "act.dates.act_before_end");

            // Исправляем назначение и хронологию -> окончательный выпуск проходит!
            assignment.ValidTo = new DateOnly(2026, 12, 31);
            act.EndDate = new DateOnly(2026, 10, 9);
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));

            var release1 = session.Commands.ReleaseFinal(actId);
            Assert.True(release1.IsSuccess, string.Join("; ", release1.Errors.Select(e => e.Message)));
            firstInputId = release1.Value!.InputVersionId!.Value;
            firstDocxPath = release1.Value.FullPath;
            firstDocxHash = session.Files.Hash(firstDocxPath);
            Assert.Equal("Final", release1.Value.Manifest!.ReleaseKind);
            Assert.StartsWith(location.GeneratedActsFolder, release1.Value.KitFolder, StringComparison.OrdinalIgnoreCase);

            // Регистрация подписания редакции 1.
            act = session.Repository.LoadAct(actId)!;
            Assert.NotNull(act.Lifecycle.CurrentRelease);
            Assert.True(session.Commands.RegisterActSigning(act, [act], "Подписан комиссией").IsSuccess);
            Assert.Equal(ActStatus.Signed, act.Status);
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));

            // 3. Корректировка подписанного акта: отказ оставляет без изменений, подтверждение создаёт редакцию 2 (Черновик).
            var prompt = session.Commands.EditAct(act, a => a.WorkName = "Не должно примениться", "Правка");
            Assert.Equal(CommandStatus.ConfirmationRequired, prompt.Status);
            Assert.Equal("Редакция 1 работ", act.WorkName);
            Assert.Equal(ActStatus.Signed, act.Status);

            var edited = session.Commands.EditAct(act, a => a.WorkName = "Редакция 2 работ после корректировки", "Корректировка", prompt.Confirmation!.Fingerprint, "Исправление наименования");
            Assert.True(edited.IsSuccess);
            Assert.Equal(ActStatus.Draft, act.Status);
            Assert.Equal(2, act.Lifecycle.RevisionNumber);
            Assert.Null(act.Lifecycle.CurrentSigning);
            Assert.Single(act.Lifecycle.SignedHistory);

            // Повторное редактирование в той же подтверждённой рабочей редакции НЕ запрашивает подтверждение!
            var secondEdit = session.Commands.EditAct(act, a => a.Note = "Доп. правка в ред. 2", "Вторая правка");
            Assert.True(secondEdit.IsSuccess);
            var savedIncomplete = session.Repository.LoadAct(incomplete.Id)!;
            Assert.True(session.Commands.SaveWorkingSet(NoLibraryChanges, session.Catalog, [savedIncomplete, act], [act], []).IsSuccess);

            // 4. Новый обычный выпуск использует актуальную редакцию 2 (закрывает FA-05!), исходный файл ред. 1 не меняется!
            var release2 = session.Commands.ReleaseFinal(actId);
            Assert.True(release2.IsSuccess);
            Assert.NotEqual(firstInputId, release2.Value!.InputVersionId);
            Assert.Contains("Редакция 2 работ", ReadDocxText(release2.Value.FullPath));
            Assert.Equal(firstDocxHash, session.Files.Hash(firstDocxPath));

            // 5. Явное воспроизведение исторической редакции 1 пишет в generated/historical/ и не трогает оригинал!
            var revisions = session.Commands.ListHistoricalRevisions(actId);
            Assert.Equal(2, revisions.Count);
            var reproduced = session.Commands.ReproduceHistoricalRevision(actId, firstInputId);
            Assert.True(reproduced.IsSuccess);
            Assert.StartsWith(location.GeneratedHistoricalFolder, reproduced.Value!.KitFolder, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Редакция 1 работ", ReadDocxText(reproduced.Value.FullPath));
            Assert.Equal(firstDocxHash, session.Files.Hash(firstDocxPath));

            // 6. Отмена акта: новый выпуск запрещён, но воспроизведение исторической редакции 1 разрешено!
            act = session.Repository.LoadAct(actId)!;
            Assert.True(session.Commands.CancelAct(act, [act]).IsSuccess);
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));
            Assert.Equal(CommandStatus.Conflict, session.Commands.ReleaseFinal(actId).Status);
            Assert.Equal(CommandStatus.Conflict, session.Commands.GenerateDraft(actId).Status);
            var historicAfterCancel = session.Commands.ReproduceHistoricalRevision(actId, firstInputId);
            Assert.True(historicAfterCancel.IsSuccess);
            Assert.Contains("Редакция 1 работ", ReadDocxText(historicAfterCancel.Value!.FullPath));
            Assert.Equal(firstDocxHash, session.Files.Hash(firstDocxPath));
        }
    }

    [Fact]
    public void Batch_release_rejects_act_edited_or_cancelled_after_planning()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "Batch Guard Object");
        using var session = Open(workspace, location);
        var (act1, _, _, _, _, _, _) = SeedReadyAct(session, 1, "Акт 1");
        var (act2, _, _, _, _, _, _) = SeedReadyAct(session, 2, "Акт 2");
        session.Save(NoLibraryChanges, new([act1, act2], [], session.Catalog));

        var plan = session.Generation.PlanBatch([act1.Id, act2.Id]);
        Assert.All(plan.Acts, a => Assert.True(a.IsReady));

        // После планирования акт 2 отменяем и сохраняем!
        Assert.True(session.Commands.CancelAct(act2, [act1, act2]).IsSuccess);
        session.Save(NoLibraryChanges, new([act2], [], session.Catalog));

        var service = new BatchGenerationService(session.Generation, session.Files, location);
        var result = service.Generate(plan, new(), Path.Combine(_root, "batch-out"), BatchReleaseMode.ReadyOnly);
        Assert.Equal(BatchActStatus.Failed, result.Acts[1].Status);
        Assert.Equal(BatchActStatus.Failed, result.Acts[0].Status); // Общая ревизия рабочей базы изменилась -> требуется перепроверка плана!
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(act2.Id));
    }

    [Fact]
    public void Deleted_act_restoration_detects_construction_number_conflict()
    {
        var workspace = Workspace();
        var site = workspace.CreateConstructionSite("Строительство для восстановления");
        var db1 = CreateObject(workspace, "База 1", site.Id);
        var db2 = CreateObject(workspace, "База 2", site.Id);
        Act deletedSnapshot;

        using (var s1 = Open(workspace, db1))
        {
            var (act, _, _, _, _, _, _) = SeedReadyAct(s1, 88, "Удаляемый акт");
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [act], [act], []).IsSuccess);
            deletedSnapshot = act.CloneSnapshot();

            // Удаляем акт из Базы 1.
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [], [], [act.Id]).IsSuccess);
        }

        // Пока акт удалён, База 2 в том же строительстве законно занимает № 88.
        using (var s2 = Open(workspace, db2))
        {
            var (other, _, _, _, _, _, _) = SeedReadyAct(s2, 88, "Акт второй базы");
            Assert.True(s2.Commands.SaveWorkingSet(NoLibraryChanges, s2.Catalog, [other], [other], []).IsSuccess);
        }

        // Попытка вернуть/восстановить ранее удалённый акт с № 88 в Базу 1 обнаруживает конфликт номера по строительству.
        using (var s1 = Open(workspace, db1))
        {
            var restoreConflict = s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [deletedSnapshot], [deletedSnapshot], []);
            Assert.Equal(CommandStatus.Conflict, restoreConflict.Status);
            Assert.Contains(restoreConflict.Errors, e => e.Code == ActNumberPolicy.DuplicateConstructionCode);

            // После назначения свободного номера восстановленный акт сохраняется.
            deletedSnapshot.NumberBase = 89;
            Assert.True(s1.Commands.SaveWorkingSet(NoLibraryChanges, s1.Catalog, [deletedSnapshot], [deletedSnapshot], []).IsSuccess);
        }
    }

    [Fact]
    public void Interrupted_release_recovery_commits_updated_lifecycle_atomically()
    {
        var workspace = Workspace();
        var location = CreateObject(workspace, "Recovery Lifecycle Object");
        Guid actId;
        Guid opId = Guid.NewGuid();
        string stageFolder;
        string finalFolder;
        ActLifecycleState expectedLifecycle;

        using (var session = Open(workspace, location))
        {
            var (act, _, _, _, _, _, _) = SeedReadyAct(session, 91, "Акт для восстановления выпуска");
            actId = act.Id;
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));

            var versions = (IActInputVersions)session.Repository;
            var expected = versions.RequireRelease(actId);
            stageFolder = Directory.CreateDirectory(Path.Combine(location.GeneratedActsFolder, ".incomplete-" + opId.ToString("N"))).FullName;
            string stagedFile = Path.Combine(stageFolder, "act.docx");
            File.WriteAllText(stagedFile, "synthetic staged bytes");
            string fileHash = session.Files.Hash(stagedFile);
            finalFolder = Path.Combine(location.GeneratedActsFolder, "АОСР_91_recovered");

            var artifact = new GeneratedArtifact
            {
                ObjectId = session.Catalog.Site.Id,
                ActId = actId,
                DocumentKind = ActTypes.Aosr,
                OutputPath = Path.GetRelativePath(location.Folder, Path.Combine(finalFolder, "act.docx")),
                GeneratedAt = DateTimeOffset.UtcNow,
                OutputHash = fileHash,
                Status = GeneratedArtifact.StatusOk,
            };
            expectedLifecycle = new ActLifecycleState
            {
                RevisionNumber = 1,
                CurrentRelease = new ActReleaseRecord(
                    Guid.NewGuid(), null, DateTimeOffset.UtcNow, "91", "synthetic-input-hash",
                    Path.GetRelativePath(location.Folder, finalFolder), 1),
            };
            expectedLifecycle.ReleaseHistory.Add(expectedLifecycle.CurrentRelease);

            var payload = SnapshotJson.Write(new PendingKit(
                Path.GetRelativePath(location.Folder, stageFolder),
                Path.GetRelativePath(location.Folder, finalFolder),
                [artifact],
                Input: null,
                new Dictionary<string, string> { ["act.docx"] = fileHash },
                InputVersionId: null,
                ExpectedRelease: expected,
                UpdatedLifecycle: expectedLifecycle));
            var op = new StorageOperation(opId, "kit", "Ready", payload, DateTimeOffset.UtcNow);
            ((IStorageOperations)session.Files).WriteOperation(location.Folder, op);
        }

        // При повторном открытии Foundation B recovery обязан завершить выпуск и записать UpdatedLifecycle в SQLite.
        using (var reopened = Open(workspace, location))
        {
            Assert.Empty(reopened.RecoveryIssues);
            Assert.True(Directory.Exists(finalFolder));
            Assert.False(Directory.Exists(stageFolder));
            var recoveredAct = reopened.Repository.LoadAct(actId)!;
            Assert.NotNull(recoveredAct.Lifecycle.CurrentRelease);
            Assert.Equal(expectedLifecycle.CurrentRelease!.ReleaseId, recoveredAct.Lifecycle.CurrentRelease!.ReleaseId);
            Assert.Single(reopened.Repository.LoadGeneratedArtifacts(actId));
        }
    }

    private static string ReadDocxText(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = archive.GetEntry("word/document.xml")!.Open();
        return string.Concat(XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}
