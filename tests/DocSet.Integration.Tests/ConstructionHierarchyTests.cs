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

public sealed class ConstructionHierarchyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("docset-construction-").FullName;
    private FileSystemObjectWorkspace Workspace => new(Path.Combine(_root, "workspace"));

    [Fact]
    public void TwoContractorsShareOnlyTheirDesignArchiveAndRetainPinnedVersionsOffline()
    {
        var workspace = Workspace;
        var site = workspace.CreateConstructionSite("Строительство А");
        var otherSite = workspace.CreateConstructionSite("Строительство Б");
        var first = Create(workspace, "Подрядчик 1", site.Id);
        var second = Create(workspace, "Подрядчик 2", site.Id);
        var third = Create(workspace, "Подрядчик 3", otherSite.Id);
        Guid firstAct, secondAct, firstRevision, nextRevision, project, versionId, cardId, inputId;
        string hash;
        using (var session = Open(workspace, first))
        {
            var data = Data(session);
            var card = data.CreateCard("Общая карточка");
            cardId = card.Id;
            var material = data.AddToObject(card);
            var party = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт партии", Number = "А-1" };
            data.SelectObjectMaterial(material);
            data.ObjectDocuments.Add(party);
            var organization = new Organization { Name = "Организация 1", IsObjectOnly = true };
            var person = new Person { FullName = "Тест П. П.", IsObjectOnly = true };
            var assignment = new PersonAssignment { ObjectId = session.Catalog.Site.Id, PersonId = person.Id, OrganizationId = organization.Id };
            session.Catalog.AddOrganization(organization);
            session.Catalog.AddPerson(person);
            session.Catalog.AddAssignment(assignment);
            session.Catalog.Site.Settings = session.Catalog.Site.Settings with { NumberMask = ["А-", ActNumberFields.Number] };
            var revision = data.Design.Add(new DesignDocument { Code = "РД-01", Section = "Подземная часть", Revision = "0" }).Item;
            string file = File("initial.pdf", "редакция 0");
            data.AttachFile(revision, file);
            var act = NewAct(session, 1);
            act.AddMaterial(material.Id, [party.Id]);
            act.AddDesign(revision.Id);
            session.Save(data.CollectLibraryChanges(), new([act], [], session.Catalog));
            firstAct = act.Id;
            firstRevision = revision.Id;
            project = revision.ProjectId!.Value;
            versionId = revision.AttachmentVersionId!.Value;
            hash = revision.FileHash!;
            Assert.Equal(versionId, LocalVersion(session, revision.Id).Id);
            inputId = session.Generation.UpdateActVersions(act.Id);
        }

        using (var session = Open(Workspace, second))
        {
            Assert.Equal(cardId, Assert.Single(session.Library.Load().Materials).Id);
            Assert.Empty(session.Catalog.ObjectMaterials);
            Assert.Empty(session.Catalog.Assignments);
            Assert.DoesNotContain("А-", session.Catalog.Site.Settings.NumberMask);
            Assert.Empty(session.InitialActs);
            Assert.Empty(session.Catalog.DesignDocuments);
            Assert.Empty(((IVersionedDocumentFiles)session.Files).Inventory(second.Folder).Versions);
            var data = Data(session);
            var revision = Assert.Single(data.Design.Items);
            Assert.Equal(firstRevision, revision.Id);
            Assert.Equal(hash, data.Inspect(revision).Hash);
            var act = NewAct(session, 2);
            secondAct = act.Id;
            act.AddDesign(revision.Id, inPoint2: true, inPoint6: false);
            var next = data.NewDesignRevision(revision, "1");
            nextRevision = next.Id;
            data.AttachFile(next, File("next.pdf", "редакция 1"));
            session.Save(BatchTestObject.NoLibraryChanges, new([act], [], session.Catalog));
            Assert.Equal(project, next.ProjectId);
            Assert.Equal(versionId, LocalVersion(session, firstRevision).Id);
            Assert.Single(((IVersionedDocumentFiles)session.Files).Inventory(second.Folder).Versions);
        }

        using (var session = Open(Workspace, first))
        {
            Assert.Equal(new[] { firstRevision, nextRevision }, session.Catalog.DesignChoices.Select(doc => doc.Id));
            Assert.Equal(nextRevision, session.Catalog.DesignChoices[0].SupersededById);
            Assert.Equal(firstRevision, Assert.Single(session.Repository.LoadAct(firstAct)!.DesignRefs).DesignDocumentId);
            Assert.Null(session.Repository.LoadAct(secondAct));
            Assert.Equal("А-1", Assert.Single(Assert.Single(session.Catalog.ObjectMaterials).Documents).Number);
            Assert.Single(session.Catalog.Assignments);
        }
        using (var session = Open(Workspace, third))
        {
            Assert.Equal(cardId, Assert.Single(session.Library.Load().Materials).Id);
            Assert.Empty(session.Catalog.DesignChoices);
            Assert.Empty(session.InitialActs);
        }

        workspace.RenameConstructionSite(site.Id, "Строительство А новое");
        var moved = workspace.RenameObject(first, "Подрядчик 1 новый");
        Assert.Equal(first.ObjectId, moved.ObjectId);
        Assert.False(Directory.Exists(first.Folder));
        Assert.Equal(site.Id, Workspace.TryLocate(moved.Folder)!.ConstructionSiteId);
        using (var session = Open(Workspace, moved))
            Assert.Equal("Официальное название", AosrDocumentMapper.Map(session.Repository.LoadAct(firstAct)!, session.Catalog).ObjectName);

        var offlineWorkspace = new FileSystemObjectWorkspace(Path.Combine(_root, "offline"));
        Directory.CreateDirectory(offlineWorkspace.Root);
        string portable = Path.Combine(offlineWorkspace.Root, moved.Name);
        Directory.Move(moved.Folder, portable);
        using var offline = Open(offlineWorkspace, offlineWorkspace.TryLocate(portable)!);
        Assert.Null(offline.ConstructionDesign);
        Assert.Empty(offline.Library.Load().Materials);
        Assert.Equal(firstRevision, Assert.Single(offline.Catalog.DesignDocuments).Id);
        Assert.Equal(hash, LocalVersion(offline, firstRevision).Sha256);
        var reproduced = offline.Generation.ReproduceHistoricalRevision(firstAct, inputId, includeDesign: true);
        Assert.Equal(inputId, reproduced.InputVersionId);
        Assert.Contains(reproduced.Preflight.Attachments, a => a.VersionId == versionId && a.Hash == hash && a.Exists);
        var batch = new BatchGenerationService(offline.Generation, offline.Files, offline.Location);
        var plan = offline.Generation.PlanBatch([firstAct], includeDesign: true);
        Assert.Equal(inputId, Assert.Single(plan.Acts).LatestHistoricalInputId);
        var release = batch.Generate(plan, new(), Path.Combine(_root, "release"), BatchReleaseMode.DraftsAllowed);
        var item = Assert.Single(release.Acts);
        var kit = BatchGenerationTests.ReadKit(release, item);
        Assert.Contains(kit.Attachments, entry => entry.Hash == hash);
    }

    [Fact]
    public void NativeTransferIsExplicitChecksBytesAndRetainsAllSourceVersions()
    {
        var workspace = Workspace;
        var site = workspace.CreateConstructionSite("Строительство");
        var otherSite = workspace.CreateConstructionSite("Другое строительство");
        var location = Create(new(Path.Combine(_root, "original")), "Нативная база");
        string pdf = File("native.pdf", "первая версия");
        Guid revisionId, versionId;
        string oldPath;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var document = data.Design.Add(new DesignDocument { Code = "ОДИН", Section = "Нативная РД" }).Item;
            data.AttachFile(document, pdf);
            oldPath = data.Inspect(document).Path!;
            data.AttachFile(document, File("corrected.pdf", "уточнённая версия"));
            session.Save(BatchTestObject.NoLibraryChanges, new([], [], session.Catalog));
            revisionId = document.Id;
            versionId = LocalVersion(session, document.Id).Id;
        }
        location = workspace.SetConstructionSite(location, site.Id);
        Assert.Equal(location, Assert.Single(Workspace.ListObjects()));
        using (var session = Open(Workspace, location))
        {
            Assert.Empty(session.Catalog.DesignChoices);
            var preview = session.PreviewNativeDesign();
            Assert.True(preview.CanPublish);
            Assert.Single(preview.Rows);
            System.IO.File.AppendAllText(oldPath, "повреждение");
            Assert.False(session.PreviewNativeDesign().CanPublish);
            Assert.Throws<InvalidOperationException>(() => session.TransferNativeDesign(preview));
            System.IO.File.WriteAllText(oldPath, "первая версия");
            Assert.Equal(1, session.TransferNativeDesign(session.PreviewNativeDesign()));
            Assert.Equal(versionId, Assert.Single(session.Catalog.DesignChoices).AttachmentVersionId);
            Assert.Equal(revisionId, Assert.Single(session.Repository.LoadCatalog().DesignDocuments).Id);
            Assert.Equal(2, ((IVersionedDocumentFiles)session.Files).Inventory(session.ConstructionDesign!.Folder).Versions.Count);
            Assert.False(session.PreviewNativeDesign().CanPublish);
        }
        location = Workspace.RenameObject(location, "Нативная база новая");
        Assert.Equal(location.Folder, Assert.Single(Workspace.ListObjects()).Folder);
        location = Workspace.SetConstructionSite(location, otherSite.Id);
        using var moved = Open(Workspace, location);
        Assert.Empty(moved.Catalog.DesignChoices);
        Assert.Single(moved.Catalog.DesignDocuments);
        Assert.Contains("другого строительства", Assert.Single(moved.PreviewNativeDesign().Notes));
    }

    [Fact]
    public void RenameAndArchiveConflictsLeaveOriginalsAvailable()
    {
        var workspace = Workspace;
        var group = workspace.CreateConstructionSite("Строительство");
        var first = Create(workspace, "Первая база", group.Id);
        var second = Create(workspace, "Вторая база", group.Id);
        Assert.Throws<ArgumentException>(() => workspace.RenameObject(first, "NUL"));
        Assert.Throws<IOException>(() => workspace.RenameObject(first, second.Name));
        string lockedFile = Path.Combine(first.Folder, "locked.txt");
        System.IO.File.WriteAllText(lockedFile, "file");
        using (System.IO.File.Open(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => workspace.RenameObject(first, "Новое имя"));
        Assert.Equal(first.ObjectId, workspace.TryLocate(first.Folder)!.ObjectId);

        using var writer = Open(workspace, first);
        using var stale = Open(workspace, second);
        Data(writer).Design.Add(new DesignDocument { Code = "П-1" });
        Data(stale).Design.Add(new DesignDocument { Code = "П-2" });
        writer.Save(BatchTestObject.NoLibraryChanges, new([], [], writer.Catalog));
        Assert.Throws<InvalidOperationException>(() => stale.Save(BatchTestObject.NoLibraryChanges, new([], [], stale.Catalog)));
        stale.Dispose();
        using var reopened = Open(workspace, second);
        Assert.Equal("П-1", Assert.Single(reopened.Catalog.DesignChoices).Code);
        Assert.Empty(reopened.InitialActs);
    }

    private static ObjectLocation Create(FileSystemObjectWorkspace workspace, string name, Guid? group = null)
    {
        var location = ObjectSetup.Create(workspace, name, "Тестовый адрес", GoldenCaseFiles.Locate().TemplatesDirectory, "Официальное название");
        return group is { } id ? workspace.SetConstructionSite(location, id) : location;
    }

    private static ObjectSession Open(FileSystemObjectWorkspace workspace, ObjectLocation location) =>
        ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());

    private static ObjectData Data(ObjectSession session) =>
        new(session.Catalog, () => session.InitialActs, session.Files, session.Location.Folder, session.Library.Folder, session.ConstructionDesign);

    private static Act NewAct(ObjectSession session, int number) => new()
    {
        ObjectId = session.Catalog.Site.Id, NumberBase = number, WorkName = "Проверка хранения",
        StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2),
    };

    private static FileVersion LocalVersion(ObjectSession session, Guid revision)
    {
        var files = ((IVersionedDocumentFiles)session.Files).Inventory(session.Location.Folder);
        Guid id = files.Links.Single(link => link.Context == "design" && link.DocumentId == revision).VersionId;
        return Assert.Single(files.Versions, version => version.Id == id);
    }

    private string File(string name, string text)
    {
        string path = Path.Combine(_root, name);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
