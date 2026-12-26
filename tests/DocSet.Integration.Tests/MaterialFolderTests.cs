using System.Diagnostics;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class MaterialFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-folders-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LibraryAndObject_GroupDocumentsInIndependentFoldersAndRetainOriginalNames()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        Guid first, second;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var card = data.CreateCard("Светильник", "Завод Север", "F840");
            data.SelectCard(card);
            var certificate = data.AddMaterialDocument(MaterialDocumentScope.Shared, "Сертификат", null, Source("Сертификат.pdf", "документ"));
            var passport = data.AddMaterialDocument(MaterialDocumentScope.Shared, "Паспорт", null, Source("Паспорт изделия.pdf", "документ"));
            data.AddMaterialDocument(MaterialDocumentScope.Shared, "Инструкция", null, Source("Руководство.pdf", "инструкция"));
            data.AddMaterialDocument(MaterialDocumentScope.Shared, "Декларация", null, Source("Декларация.pdf", "декларация"));
            var material = data.AddToObject(card);
            material.ExcludedDocumentIds.Add(certificate.Id);
            data.SelectObjectMaterial(material);
            data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт партии.pdf", "партия"));
            Assert.Equal(MaterialFolderAccessState.SaveRequired, session.LocateMaterialFolder(false, material.Id, data).State);
            Assert.Equal(MaterialFolderAccessState.SaveRequired, session.LocateMaterialFolder(true, card.Id, data, passport.Id).State);
            Save(session, data);
            Assert.Empty(session.MaterialFolderIssues);
            Assert.Equal("Завод Север — Светильник F840", Path.GetFileName(Folder(session, true, card.Id)));
            Assert.Equal(new[] { "Декларация.pdf", "Паспорт изделия.pdf", "Руководство.pdf", "Сертификат.pdf" }, Names(Folder(session, true, card.Id)));
            Assert.Equal(new[] { "Декларация.pdf", "Паспорт изделия.pdf", "Паспорт партии.pdf", "Руководство.pdf" }, Names(Folder(session, false, material.Id)));
            var libraryPassport = Path.Combine(Folder(session, true, card.Id), "Паспорт изделия.pdf");
            var objectPassport = Path.Combine(Folder(session, false, material.Id), "Паспорт изделия.pdf");
            Assert.Equal(new(MaterialFolderAccessState.Ready, libraryPassport), session.LocateMaterialFolder(true, card.Id, data, passport.Id));
            Assert.Equal(new(MaterialFolderAccessState.Ready, objectPassport), session.LocateMaterialFolder(false, material.Id, data, passport.Id));
            Assert.Equal(MaterialFolderAccessState.Excluded, session.LocateMaterialFolder(false, material.Id, data, certificate.Id).State);
            File.WriteAllText(libraryPassport, "сторонняя правка");
            Assert.Equal("документ", File.ReadAllText(objectPassport));
            Assert.Equal("документ", File.ReadAllText(data.FullPath(card.Documents.Single(doc => doc.Kind == "Паспорт"))!));
            (first, second) = (card.Id, material.Id);
        }
        var movedWorkspace = Workspace("перенос");
        Directory.CreateDirectory(movedWorkspace.Root);
        string target = Path.Combine(movedWorkspace.Root, "Автономный");
        Directory.Move(location.Folder, target);
        using var moved = Open(movedWorkspace, movedWorkspace.TryLocate(target)!);
        Assert.Empty(moved.Library.Load().Materials);
        Assert.NotNull(moved.Catalog.ObjectMaterial(second)?.CardSnapshot);
        Assert.Contains("Паспорт изделия.pdf", Names(Folder(moved, false, second)));
        Assert.Null(moved.LocateMaterialFolder(true, first, null).Path);
    }

    [Fact]
    public void SaveReplaceUndoRedoAndTrash_ChangeViewWithoutChangingPreviousVersions()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var local = Local(session, data, "Труба");
        var document = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "первая версия"));
        Save(session, data);
        string original = data.FullPath(document)!;
        var store = session.MaterialStore(false);
        string copy = Path.Combine(Folder(session, false, local.Id), "Паспорт.pdf");
        var before = session.MaterialFolders!.Inspect(store).Rows.Single(row => row.DocumentId == document.Id).VersionId;
        data.AttachFile(document, Source("Новый паспорт.pdf", "вторая версия"));
        Assert.Equal("первая версия", File.ReadAllText(copy));
        Save(session, data);
        Assert.Equal("вторая версия", File.ReadAllText(copy));
        Assert.Equal("первая версия", File.ReadAllText(original));

        Assert.True(data.ObjectDocuments.History.Undo());
        Save(session, data);
        Assert.Equal(before, session.MaterialFolders.Inspect(store).Rows.Single(row => row.DocumentId == document.Id).VersionId);
        Assert.Equal("первая версия", File.ReadAllText(copy));
        Assert.True(data.ObjectDocuments.History.Redo());
        Save(session, data);
        Assert.Equal("вторая версия", File.ReadAllText(copy));

        var trash = (IObjectTrash)session.Repository;
        data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(local)!]);
        Save(session, data);
        Assert.False(File.Exists(copy));
        var entry = Assert.Single(trash.LoadTrash());
        trash.RestoreDeleted(entry.Id);
        Assert.Equal("вторая версия", File.ReadAllText(copy));
        Assert.Equal("первая версия", File.ReadAllText(original));
    }

    [Fact]
    public void ReopenDoesNotPublishUnsavedVersionEvenWhenCanonicalBytesAreIdentical()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        Guid id;
        Guid? version;
        using (var first = Open(workspace, location))
        {
            var data = Data(first);
            var local = Local(first, data, "Труба");
            var document = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Оригинал.pdf", "байты"));
            Save(first, data);
            id = local.Id;
            version = first.MaterialFolders!.Inspect(first.MaterialStore(false)).Rows.Single(row => row.DocumentId == document.Id).VersionId;
            data.AttachFile(document, Source("Другое имя.pdf", "байты"));
            Assert.Equal(MaterialFolderAccessState.SaveRequired, first.LocateMaterialFolder(false, local.Id, data, document.Id).State);
            Assert.NotEqual(version, ((IVersionedDocumentFiles)first.Files).Inventory(location.Folder).Links.Single().VersionId);
        }
        using var reopened = Open(workspace, location);
        Assert.Equal("Оригинал.pdf", Assert.Single(Names(Folder(reopened, false, id))));
        Assert.Equal(version, reopened.MaterialFolders!.Inspect(reopened.MaterialStore(false)).Rows.Single(row => row.DocumentId is not null).VersionId);
        var reopenedData = Data(reopened);
        Save(reopened, reopenedData);
        Assert.Equal(version, reopened.MaterialFolders.Inspect(reopened.MaterialStore(false)).Rows.Single(row => row.DocumentId is not null).VersionId);
        var localMaterial = reopened.Catalog.ObjectMaterial(id)!;
        var localDocument = Assert.Single(localMaterial.Documents);
        reopenedData.SelectObjectMaterial(localMaterial);
        reopenedData.AttachFile(localDocument, Source("Подтверждённое новое имя.pdf", "байты"));
        Save(reopened, reopenedData);
        Assert.NotEqual(version, reopened.MaterialFolders.Inspect(reopened.MaterialStore(false)).Rows.Single(row => row.DocumentId is not null).VersionId);
        Assert.True(reopenedData.ObjectDocuments.History.Undo());
        Save(reopened, reopenedData);
        Assert.Equal(version, reopened.MaterialFolders.Inspect(reopened.MaterialStore(false)).Rows.Single(row => row.DocumentId is not null).VersionId);
    }

    [Fact]
    public void NamesAreStableAndRenamingLeavesUnknownFilesAndCanonicalBytesAlone()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var material = Local(session, data, "Образец:😀");
        var first = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "первый"));
        data.AddMaterialDocument(MaterialDocumentScope.Object, "Сертификат", null, Source("Паспорт.PDF", "второй"));
        var similar = Local(session, data, "Образец?😀");
        Save(session, data);
        var store = session.MaterialStore(false);
        var folders = session.MaterialFolders!;
        var old = Folder(session, false, material.Id);
        Assert.False(string.Equals(old, Folder(session, false, similar.Id), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, Names(old).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var firstCopy = Assert.Single(folders.Inspect(store).Rows, row => row.DocumentId == first.Id);
        first.Number = "ЕАЭС № X";
        Save(session, data);
        Assert.Equal(firstCopy.RelativePath, folders.Inspect(store).Rows.Single(row => row.DocumentId == first.Id).RelativePath);
        Assert.Throws<ArgumentException>(() => folders.PreviewName(store, material.Id, first.Id, "NUL"));
        var proposed = folders.PreviewName(store, material.Id, first.Id, "Паспорт X");
        Assert.EndsWith("Паспорт X.pdf", proposed);
        Assert.Empty(folders.SetName(store, material.Id, first.Id, "Паспорт X").Issues);
        var foreign = Path.Combine(old, "Рабочие заметки.txt");
        File.WriteAllText(foreign, "сохранить");
        Assert.Empty(folders.SetName(store, material.Id, null, "Ручное имя").Issues);
        var renamed = Folder(session, false, material.Id);
        Assert.Contains("Паспорт X.pdf", Names(renamed));
        Assert.Equal("сохранить", File.ReadAllText(foreign));
        Assert.Equal("первый", File.ReadAllText(data.FullPath(first)!));
        Assert.Contains(folders.Inspect(store).Rows, row => row.RelativePath.EndsWith("Рабочие заметки.txt"));
    }

    [Fact]
    public void ChangedCopyIsPreservedAndMissingCopyIsRebuiltOnRequest()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var local = Local(session, data, "Материал");
        var doc = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "сохранённые байты"));
        Save(session, data);
        var store = session.MaterialStore(false);
        var folders = session.MaterialFolders!;
        var copy = Path.Combine(Folder(session, false, local.Id), "Паспорт.pdf");
        var original = data.FullPath(doc)!;
        File.WriteAllText(copy, "изменено");
        Assert.Contains(folders.Inspect(store).Rows, row => row.DocumentId == doc.Id && row.State.Contains("изменено"));
        folders.SetEnabled(store, false, removeCopies: true);
        Assert.Equal("изменено", File.ReadAllText(copy));
        Assert.Equal("сохранённые байты", File.ReadAllText(original));
        File.Delete(copy);
        Assert.Empty(folders.SetEnabled(store, true).Issues);
        Assert.Equal("сохранённые байты", File.ReadAllText(copy));
        File.Delete(copy);
        Assert.Contains(folders.Inspect(store).Rows, row => row.State == "Копия отсутствует");
        Assert.Empty(folders.Refresh(store, true).Issues);
        Assert.Equal("сохранённые байты", File.ReadAllText(copy));
    }

    [Fact]
    public void NavigationRepairsOnlyTheSelectedMaterialAndPreservesExternalChanges()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        Guid firstId, secondId, passportId, declarationId;
        string passportCopy, declarationCopy, otherCopy;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            firstId = Local(session, data, "Труба").Id;
            passportId = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("scan  001.pdf", "паспорт")).Id;
            declarationId = data.AddMaterialDocument(MaterialDocumentScope.Object, "Декларация", null, Source("Декларация.pdf", "декларация")).Id;
            secondId = Local(session, data, "Провод").Id;
            data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "другой паспорт"));
            Save(session, data);

            passportCopy = DocumentPath(session, firstId, "scan  001.pdf");
            declarationCopy = DocumentPath(session, firstId, "Декларация.pdf");
            otherCopy = DocumentPath(session, secondId, "Паспорт.pdf");
            Assert.Equal(passportCopy, session.LocateMaterialFolder(false, firstId, data, passportId).Path);
        }

        Assert.Equal("паспорт", File.ReadAllText(passportCopy));
        using var reopened = Open(workspace, location);
        Assert.Equal(declarationCopy, reopened.LocateMaterialFolder(false, firstId, null, declarationId).Path);
        File.Delete(passportCopy);
        File.Delete(otherCopy);
        File.WriteAllText(declarationCopy, "внешнее изменение");
        Assert.Equal(new(MaterialFolderAccessState.Ready, Path.GetDirectoryName(passportCopy), HasMissingCopies: true),
            reopened.LocateMaterialFolder(false, firstId, null));
        Assert.Equal(new(MaterialFolderAccessState.Missing), reopened.LocateMaterialFolder(false, firstId, null, passportId));
        Assert.Equal(new(MaterialFolderAccessState.Conflict), reopened.LocateMaterialFolder(false, firstId, null, declarationId));
        reopened.MaterialFolders!.Repair(reopened.MaterialStore(false), firstId);
        Assert.Equal("паспорт", File.ReadAllText(passportCopy));
        Assert.Equal("внешнее изменение", File.ReadAllText(declarationCopy));
        Assert.False(File.Exists(otherCopy));

        File.Delete(passportCopy);
        File.Delete(declarationCopy);
        Directory.Delete(Path.GetDirectoryName(passportCopy)!);
        Assert.Equal(MaterialFolderAccessState.Missing, reopened.LocateMaterialFolder(false, firstId, null).State);
        Assert.Empty(reopened.MaterialFolders.Repair(reopened.MaterialStore(false), firstId));
        Assert.Equal("декларация", File.ReadAllText(declarationCopy));
    }

    [Fact]
    public void ExistingNativeObjectRequiresConfirmedActivationForTheSelectedMaterial()
    {
        var workspace = Workspace();
        var location = workspace.CreateObjectFolder("Ранее созданный объект");
        var site = new ObjectSite { Name = location.Name };
        using (var repository = workspace.Open(location))
            repository.ReplaceObject(new ObjectCatalog(site, [], [], [], [], [], [], [], []), []);
        Guid firstId, secondId, documentId;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            firstId = Local(session, data, "Выбранный материал").Id;
            documentId = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "байты")).Id;
            secondId = Local(session, data, "Остальной материал").Id;
            Save(session, data);
        }

        using var reopened = Open(workspace, location);
        Assert.Equal(MaterialFolderAccessState.NotConnected, reopened.LocateMaterialFolder(false, firstId, null).State);
        var store = reopened.MaterialStore(false);
        var folders = reopened.MaterialFolders!;
        var saved = reopened.SavedMaterials(false);
        var plan = folders.PreviewActivation(store, firstId, saved);
        Assert.False(Directory.Exists(Path.Combine(store.Root, "Материалы")));
        Assert.Empty(plan.Plan.Issues);
        Assert.Empty(folders.Activate(store, plan, saved).Issues);
        Assert.Equal(DocumentPath(reopened, firstId, "Паспорт.pdf"), reopened.LocateMaterialFolder(false, firstId, null, documentId).Path);
        Assert.Equal(MaterialFolderAccessState.NotConnected, reopened.LocateMaterialFolder(false, secondId, null).State);
    }

    [Fact]
    public void LockedCopyDoesNotBlockOtherAttachmentsAndCanBeRetried()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var local = Local(session, data, "Материал");
        var first = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "1"));
        var second = data.AddMaterialDocument(MaterialDocumentScope.Object, "Инструкция", null, Source("Инструкция.pdf", "1"));
        Save(session, data);
        string folder = Folder(session, false, local.Id);
        string passport = Path.Combine(folder, "Паспорт.pdf");
        string guide = Path.Combine(folder, "Инструкция.pdf");
        using (new FileStream(passport, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            data.AttachFile(first, Source("Паспорт 2.pdf", "2"));
            data.AttachFile(second, Source("Инструкция 2.pdf", "2"));
            Save(session, data);
            Assert.NotEmpty(session.MaterialFolderIssues);
            Assert.Equal("2", File.ReadAllText(guide));
        }
        Assert.Empty(session.MaterialFolders!.Refresh(session.MaterialStore(false)).Issues);
        Assert.Equal("2", File.ReadAllText(passport));
    }

    [Fact]
    public void DamagedSourceDoesNotBecomeTheCanonicalVersionOrAReplacementCopy()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var material = Local(session, data, "Материал");
        var document = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "правильные байты"));
        Save(session, data);
        var file = DocumentPath(session, material.Id, "Паспорт.pdf");
        string source = data.FullPath(document)!;
        var store = session.MaterialStore(false);
        var service = session.MaterialFolders!;
        File.WriteAllText(source, "повреждение");
        Assert.Contains(service.Inspect(store).Rows, row => row.DocumentId == document.Id && row.State.StartsWith("Ошибка источника"));
        Assert.Equal("правильные байты", File.ReadAllText(file));
        Assert.Equal(document.FileHash, Assert.Single(((IVersionedDocumentFiles)session.Files).Inventory(store.Root).Versions).Sha256);
        File.Delete(file);
        Assert.NotEmpty(service.Refresh(store, true).Issues);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void ReparsePointReplacingMaterialFolderIsRejectedWithoutWritingOutside()
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var material = Local(session, data, "Материал");
        data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "Документ"));
        Save(session, data);
        string folder = Folder(session, false, material.Id);
        Directory.Move(folder, folder + " внешний перенос");
        string outside = Directory.CreateDirectory(Path.Combine(_root, "внешняя папка")).FullName;
        string sentinel = Path.Combine(outside, "Паспорт.pdf");
        File.WriteAllText(sentinel, "сторонний файл");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                start.Environment["DOCSET_FOLDER_TEST_LINK"] = folder;
                start.Environment["DOCSET_FOLDER_TEST_TARGET"] = outside;
                foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
                    "New-Item -ItemType Junction -Path $env:DOCSET_FOLDER_TEST_LINK -Target $env:DOCSET_FOLDER_TEST_TARGET -ErrorAction Stop | Out-Null" })
                    start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                Assert.True(process.WaitForExit(15_000));
                Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(folder, outside);

            var service = session.MaterialFolders!;
            Assert.Equal(MaterialFolderAccessState.Unavailable, service.Locate(session.MaterialStore(false), material.Id).State);
            Assert.NotEmpty(service.Refresh(session.MaterialStore(false), true).Issues);
            Assert.Equal("сторонний файл", File.ReadAllText(sentinel));
            Assert.Single(Directory.GetFiles(outside));
        }
        finally
        {
            if (new DirectoryInfo(folder).LinkTarget is not null) Directory.Delete(folder);
        }
    }

    [Fact]
    public void ExplicitSnapshotUpdateChangesOnlyOneObjectAndPreservesItsPublishedKit()
    {
        var workspace = Workspace();
        var templates = GoldenCaseFiles.Locate().TemplatesDirectory;
        var first = ObjectSetup.Create(workspace, "Корпус А", "", templates);
        var second = ObjectSetup.Create(workspace, "Корпус Б", "", templates);
        Guid cardId, materialId, secondId;
        using (var session = Open(workspace, first))
        {
            var libraryData = Data(session);
            var card = libraryData.CreateCard("Труба");
            cardId = card.Id;
            libraryData.SelectCard(card);
            libraryData.AddMaterialDocument(MaterialDocumentScope.Shared, "Паспорт", null, Source("Паспорт.pdf", "первая версия"));
            materialId = libraryData.AddToObject(card).Id;
            Save(session, libraryData);
        }
        using (var session = Open(workspace, second))
        {
            var otherData = Data(session);
            secondId = otherData.AddToObject(session.Catalog.Material(cardId)!).Id;
            Save(session, otherData);
        }
        using var primary = Open(workspace, first);
        var data = Data(primary);
        var document = Assert.Single(primary.Catalog.Material(cardId)!.Documents);
        var material = primary.Catalog.ObjectMaterial(materialId)!;
        var site = primary.Catalog.Site;
        var org = new DocSet.Domain.Objects.Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
        var person = new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
        var assignment = new DocSet.Domain.People.PersonAssignment { ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1" };
        primary.Catalog.AddOrganization(org); primary.Catalog.AddPerson(person); primary.Catalog.AddAssignment(assignment); primary.Catalog.AddDesignDocument(design);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var act = new Act { ObjectId = primary.Catalog.Site.Id, NumberBase = 1, WorkName = "Синтетическая работа",
            StartDate = new(2026, 11, 1), EndDate = new(2026, 11, 1), ActDate = new(2026, 11, 2) };
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id);
        act.AddMaterial(material.Id, [document.Id]);
        primary.Repository.SaveChanges(new([act], [], primary.Catalog));
        var kit = primary.Generation.Generate(act.Id);
        var pinned = ((IActInputVersions)primary.Repository).LoadActInput(act.Id);
        Assert.NotNull(pinned);
        var released = Directory.GetFiles(kit.KitFolder).ToDictionary(path => path, primary.Files.Hash);

        data.AttachFile(document, Source("Паспорт новый.pdf", "вторая версия"));
        Save(primary, data);
        Assert.Equal("первая версия", File.ReadAllText(DocumentPath(primary, materialId, "Паспорт.pdf")));
        Assert.True(data.UpdateMaterialSnapshot(material));
        Save(primary, data);
        Assert.Equal("вторая версия", File.ReadAllText(DocumentPath(primary, materialId, "Паспорт.pdf")));
        using var other = Open(workspace, second);
        Assert.Equal("первая версия", File.ReadAllText(DocumentPath(other, secondId, "Паспорт.pdf")));
        Assert.Equal(pinned.Id, ((IActInputVersions)primary.Repository).LoadActInput(act.Id)?.Id);
        Assert.All(released, item => Assert.Equal(item.Value, primary.Files.Hash(item.Key)));
    }

    [Theory]
    [InlineData("material-folder:Prepared")]
    [InlineData("material-folder:Verified")]
    [InlineData("material-folder:Quarantined")]
    [InlineData("material-folder:Published")]
    [InlineData("material-folder:Indexed")]
    public void InterruptedReplacementCanBeRetriedFromItsDurableCheckpoint(string stage)
    {
        var workspace = Workspace();
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        Guid materialId;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var local = Local(session, data, "Материал");
            materialId = local.Id;
            data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("Паспорт.pdf", "1"));
            Save(session, data);
        }
        var failing = new FileSystemDocumentFiles(step => { if (step == stage) throw new IOException("forced checkpoint"); });
        using (var session = Open(new ProjectionWorkspace(workspace, failing.MaterialFolders), location))
        {
            var data = Data(session);
            var local = session.Catalog.ObjectMaterial(materialId)!;
            data.SelectObjectMaterial(local);
            data.AttachFile(Assert.Single(local.Documents), Source("Паспорт новый.pdf", "2"));
            Save(session, data);
            Assert.Contains(session.MaterialFolderIssues, text => text.Contains("forced checkpoint"));
            if (stage == "material-folder:Verified")
                Assert.Equal(1, session.MaterialFolders!.Inspect(session.MaterialStore(false)).StagingBytes);
        }
        using var reopened = Open(workspace, location);
        Assert.Empty(reopened.MaterialFolderIssues);
        Assert.Equal("2", File.ReadAllText(Assert.Single(Directory.GetFiles(Folder(reopened, false, materialId)))));
        Assert.Empty(reopened.MaterialFolders!.Refresh(reopened.MaterialStore(false)).Issues);
        Assert.Single(Directory.GetFiles(Folder(reopened, false, materialId)));
    }

    [Fact]
    public void ActivationValidatesExplicitSelectionAndLeavesPreexistingUnknownFoldersAlone()
    {
        var workspace = Workspace();
        using (var legacyNativeStore = new SqliteLibrary(workspace.LibraryFolder)) { }
        var location = ObjectSetup.Create(workspace, "Корпус", "", null);
        using var session = Open(workspace, location);
        var data = Data(session);
        var selected = data.CreateCard("Подключённый материал");
        data.SelectCard(selected);
        data.AddMaterialDocument(MaterialDocumentScope.Shared, "Паспорт", null, Source("Паспорт.pdf", "байты"));
        var other = data.CreateCard("Другой материал");
        Save(session, data);
        var folders = session.MaterialFolders!;
        var store = session.MaterialStore(true);
        var saved = session.SavedMaterials(true);
        Assert.Equal(MaterialFolderAccessState.NotConnected, session.LocateMaterialFolder(true, selected.Id, data).State);
        var area = Path.Combine(store.Root, "Материалы");
        Directory.CreateDirectory(area);
        Assert.Throws<IOException>(() => folders.PreviewActivation(store, selected.Id, saved));
        Directory.Delete(area);
        var plan = folders.PreviewActivation(store, selected.Id, saved);
        Assert.False(Directory.Exists(area));
        Assert.True(plan.BytesToCopy > 0);
        Assert.Throws<InvalidOperationException>(() => folders.Activate(store, plan, [.. saved.Select(material => material.Id == selected.Id ?
            material with { Name = "Изменилось" } : material)]));
        Assert.Empty(folders.Activate(store, plan, saved).Issues);
        Assert.Contains("Паспорт.pdf", Names(Folder(session, true, selected.Id)));
        Assert.Equal(MaterialFolderAccessState.NotConnected, folders.Locate(store, other.Id).State);
        var again = folders.PreviewActivation(store, selected.Id, saved);
        Assert.Equal(0, again.BytesToCopy);
        Assert.Empty(folders.Activate(store, again, saved).Issues);
        Assert.Single(Directory.GetDirectories(area));
    }

    private FileSystemObjectWorkspace Workspace(string name = "app") => new(Path.Combine(_root, name));
    private static ObjectSession Open(IObjectWorkspace workspace, ObjectLocation location) => ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
    private static ObjectData Data(ObjectSession session) => new(session.Catalog, () => [], session.Files, session.Location.Folder, session.Library.Folder);
    private static void Save(ObjectSession session, ObjectData data)
    {
        session.Save(data.CollectLibraryChanges(), new([], [], session.Catalog) { MaterialVersions = data.ObjectMaterialVersionEdits });
        data.AcceptChanges();
    }

    private static ObjectMaterial Local(ObjectSession session, ObjectData data, string name)
    {
        var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = session.Catalog.Site.Id, DisplayName = name }).Item;
        data.SelectObjectMaterial(material);
        return material;
    }

    private static string Folder(ObjectSession session, bool library, Guid id) =>
        session.LocateMaterialFolder(library, id, null).Path ?? throw new InvalidOperationException("Нет папки материала");

    private static string DocumentPath(ObjectSession session, Guid id, string name) => Path.Combine(Folder(session, false, id), name);

    private static string[] Names(string directory) => [.. Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    private string Source(string name, string content)
    {
        string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class ProjectionWorkspace(FileSystemObjectWorkspace workspace, IMaterialFolders folders) : IObjectWorkspace
    {
        public string Root => workspace.Root;
        public IMaterialFolders MaterialFolders => folders;
        public string LibraryFolder => workspace.LibraryFolder;
        public IDocumentFiles Files => workspace.Files;
        public IReadOnlyList<ObjectLocation> ListObjects() => workspace.ListObjects();
        public ObjectLocation CreateObjectFolder(string name) => workspace.CreateObjectFolder(name);
        public ObjectLocation? TryLocate(string folder) => workspace.TryLocate(folder);
        public IObjectRepository Open(ObjectLocation location) => workspace.Open(location);
        public ISharedLibrary OpenLibrary() => workspace.OpenLibrary();
    }
}
