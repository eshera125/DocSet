using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class StorageRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docset-recovery-" + Guid.NewGuid().ToString("N"));
    private string Source() { Directory.CreateDirectory(root); string path = Path.Combine(root, "source.pdf"); File.WriteAllText(path, "synthetic bytes"); return path; }

    [Theory]
    [InlineData("copy:Prepared")]
    [InlineData("copy:Verified")]
    [InlineData("copy:Completed")]
    public void InterruptedCopy_IsRecoverableWithoutSource_AndNeverDeletesBytes(string point)
    {
        string source = Source(), store = Path.Combine(root, "store");
        var failing = new FileSystemDocumentFiles(p => { if (p == point) throw new IOException("simulated termination"); });
        Assert.Throws<IOException>(() => failing.Import(source, store));
        File.Move(source, source + ".unavailable");
        var files = new FileSystemDocumentFiles(); files.RecoverCopies(store); files.RecoverCopies(store);
        var operation = Assert.Single(files.ReadOperations(store));
        Assert.Equal(point == "copy:Prepared" ? "Incomplete" : "Completed", operation.State);
        var pending = SnapshotJson.Read<CopyOperation>(operation.Payload);
        if (operation.State == "Completed") Assert.Equal("synthetic bytes", File.ReadAllText(files.Resolve(store, pending.Target)!));
        Assert.True(File.Exists(source + ".unavailable"));
    }

    [Theory]
    [InlineData("save:Prepared")]
    [InlineData("save:LibrarySaved")]
    [InlineData("save:Completed")]
    public void InterruptedCrossStoreSave_ReplaysSameIds(string point)
    {
        var workspace = new FileSystemObjectWorkspace(root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        Guid materialId;
        using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var data = new ObjectData(s.Catalog, () => [], s.Files, location.Folder, s.Library.Folder);
            var card = data.CreateCard("Published synthetic"); var material = data.AddToObject(card); materialId = material.Id;
            var failing = new FileSystemDocumentFiles(p => { if (p == point) throw new IOException("simulated termination"); });
            Assert.Throws<IOException>(() => StorageRecovery.Save(s.Repository, s.Library, failing, location.Folder, data.CollectLibraryChanges(), new([], [], s.Catalog)));
        }
        for (int i = 0; i < 2; i++)
        {
            using var reopened = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
            Assert.Equal(materialId, Assert.Single(reopened.Catalog.ObjectMaterials).Id);
            Assert.Single(reopened.Library.Load().Materials);
            Assert.All(((IStorageOperations)reopened.Files).ReadOperations(location.Folder), o => Assert.Equal("Completed", o.State));
        }
    }

    [Theory]
    [InlineData("kit:Ready")]
    [InlineData("kit:Published")]
    [InlineData("kit:Completed")]
    public void InterruptedKitPublication_RecoversMetadataAndPinExactlyOnce(string point)
    {
        var workspace = new FileSystemObjectWorkspace(root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", GoldenCaseFiles.Locate().TemplatesDirectory);
        Guid actId;
        using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var site = s.Catalog.Site;
            var org = new Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
            var person = new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
            var assignment = new DocSet.Domain.People.PersonAssignment { ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
            var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1" };
            s.Catalog.AddOrganization(org); s.Catalog.AddPerson(person); s.Catalog.AddAssignment(assignment); s.Catalog.AddDesignDocument(design);
            site.CustomerId = site.GeneralContractorId = org.Id;
            var act = new Act { ObjectId = site.Id, NumberBase = 1, WorkName = "Synthetic", StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2) };
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
            act.AddDesign(design.Id);
            actId = act.Id;
            s.Repository.SaveChanges(new([act], [], s.Catalog));
            var failing = new FileSystemDocumentFiles(p => { if (p == point) throw new IOException("simulated termination"); });
            var generation = new AosrGenerationService(s.Repository, new AosrDocumentRenderer(), location, files: failing);
            Assert.Throws<IOException>(() => generation.Generate(actId));
        }
        for (int i = 0; i < 2; i++)
        {
            using var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
            var artifact = Assert.Single(s.Repository.LoadGeneratedArtifacts(actId));
            Assert.Equal(artifact.OutputHash, s.Files.Hash(Path.Combine(location.Folder, artifact.OutputPath)));
            Assert.Single(((IActInputVersions)s.Repository).LoadActInputHistory());
            Assert.Single(Directory.GetDirectories(location.GeneratedActsFolder));
        }
    }

    [Fact]
    public void PendingSave_CannotPublishIntoAnUnrelatedWorkspaceLibrary()
    {
        var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "original"));
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var data = new ObjectData(s.Catalog, () => [], s.Files, location.Folder, s.Library.Folder);
            data.AddToObject(data.CreateCard("Pending publication"));
            var failing = new FileSystemDocumentFiles(p => { if (p == "save:Prepared") throw new IOException("interrupted"); });
            Assert.Throws<IOException>(() => StorageRecovery.Save(s.Repository, s.Library, failing, location.Folder, data.CollectLibraryChanges(), new([], [], s.Catalog)));
        }
        var destination = new FileSystemObjectWorkspace(Path.Combine(root, "destination"));
        var copy = destination.CreateObjectFolder("Copy");
        foreach (string path in Directory.EnumerateFiles(location.Folder, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy.Folder, Path.GetRelativePath(location.Folder, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(path, target);
        }
        using var copied = ObjectSession.Open(destination, copy, new AosrDocumentRenderer());
        Assert.Contains("другой библиотеке", Assert.Single(copied.RecoveryIssues));
        Assert.Empty(copied.Catalog.ObjectMaterials);
        using var library = destination.OpenLibrary(); Assert.Empty(library.Load().Materials);
        using var restored = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        Assert.Single(restored.Catalog.ObjectMaterials);
    }

    [Theory]
    [InlineData("material")]
    [InlineData("document")]
    [InlineData("scheme")]
    [InlineData("design")]
    [InlineData("act")]
    public void Trash_RestoresRecordAndOrderedActLinks_AfterRestart(string kind)
    {
        var workspace = new FileSystemObjectWorkspace(root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Source();
        Guid materialId, docId, schemeId, designId, actId;
        using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var acts = new List<Act>(); var data = new ObjectData(s.Catalog, () => acts, s.Files, location.Folder, s.Library.Folder);
            var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = s.Catalog.Site.Id, DisplayName = "Synthetic" }).Item; materialId = material.Id;
            data.SelectObjectMaterial(material);
            var doc = data.ObjectDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт" }).Item; docId = doc.Id; data.AttachFile(doc, source);
            var scheme = data.Schemes.Editor.AddRow(); schemeId = scheme.DocumentId; data.AttachFile(scheme.Document, source);
            var design = data.Design.Add(new DesignDocument { ObjectId = s.Catalog.Site.Id, Code = "RD" }).Item; designId = design.Id; data.AttachFile(design, source);
            var act = new Act { ObjectId = s.Catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic" }; actId = act.Id;
            act.AddMaterial(materialId, [docId]).DisplayNameOverride = "Act name"; act.SupportingDocumentIds.Add(schemeId); act.AddDesign(designId, false, true); acts.Add(act);
            s.Repository.SaveChanges(new(acts, [], s.Catalog)); data.AcceptChanges();
            if (kind == "material") data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(material)!]);
            if (kind == "document") data.ObjectDocuments.DeleteRows([data.ObjectDocuments.RowOf(doc)!]);
            if (kind == "scheme") data.Schemes.Editor.DeleteRows([scheme]);
            if (kind == "design") data.Design.DeleteRows([data.Design.RowOf(design)!]);
            if (kind == "act") acts.Clear();
            data.PrepareSave(); s.Repository.SaveChanges(new(acts, kind == "act" ? [actId] : [], s.Catalog));
        }
        using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var trash = (IObjectTrash)s.Repository; var entry = Assert.Single(trash.LoadTrash());
            var unrelated = new Act { ObjectId = s.Catalog.Site.Id, NumberBase = 99, WorkName = "Later edit" }; s.Repository.SaveActs([unrelated], []);
            trash.RestoreDeleted(entry.Id); Assert.Empty(trash.LoadTrash());
            var restored = s.Repository.LoadAct(actId)!;
            Assert.Equal("Act name", Assert.Single(restored.Materials).DisplayNameOverride);
            Assert.Equal([docId], restored.Materials[0].DocumentIds);
            Assert.Equal([schemeId], restored.SupportingDocumentIds);
            Assert.Equal([new ActDesignRef(designId, false, true)], restored.DesignRefs);
            Assert.Equal("Later edit", s.Repository.LoadAct(unrelated.Id)!.WorkName);
            var catalog = s.Repository.LoadCatalog();
            var document = Assert.Single(catalog.ObjectMaterial(materialId)!.Documents);
            Assert.Equal("synthetic bytes", File.ReadAllText(s.Files.Resolve(location.Folder, document.FilePath)!));
        }
    }

    [Fact]
    public void LibraryTrash_RestoresCardWithDocumentIdAndBytes()
    {
        var workspace = new FileSystemObjectWorkspace(root); string source = Source(); Guid cardId, docId;
        using (var library = workspace.OpenLibrary())
        {
            var file = workspace.Files.Import(source, library.Folder);
            var card = new Material { Name = "Synthetic" }; cardId = card.Id;
            var doc = new MaterialDocument { FilePath = file.RelativePath, FileHash = file.Hash }; docId = doc.Id; card.Documents.Add(doc);
            library.Save(LibraryChanges.Upsert(new([card], [], [], [])));
            library.Save(new([], [], [], [], [], [], [], [cardId]));
        }
        using (var library = workspace.OpenLibrary())
        {
            var trash = (ILibraryTrash)library; trash.RestoreDeleted(Assert.Single(trash.LoadTrash()).Id);
            var card = Assert.Single(library.Load().Materials); Assert.Equal(cardId, card.Id);
            Assert.Equal(docId, Assert.Single(card.Documents).Id);
            Assert.Equal("synthetic bytes", File.ReadAllText(workspace.Files.Resolve(library.Folder, card.Documents[0].FilePath)!));
        }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
