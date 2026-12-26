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

public sealed class FileDependenciesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docset-dependencies-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void UnboundVerifiedCopy_IsCountedOnce_UnknownFileIsBlocked_AndNothingIsDeleted()
    {
        var workspace = new FileSystemObjectWorkspace(root); var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Path.Combine(root, "a.tmp"); File.WriteAllText(source, "same bytes");
        string other = Path.Combine(root, "b.pdf"); File.WriteAllText(other, "same bytes");
        var first = workspace.Files.Import(source, location.Folder); var second = workspace.Files.Import(other, location.Folder);
        Assert.Equal(first, second);
        File.WriteAllText(Path.Combine(location.FilesFolder, "unknown.pdf"), "unknown origin");
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var before = Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => workspace.Files.Hash(p));
        var report = FileDependencies.Inspect(session);
        Assert.True(report.Complete, string.Join("\n", report.Blockers));
        Assert.Single(report.Files, f => f.SafeToRemove);
        Assert.Equal(new FileInfo(source).Length, report.PotentiallyReclaimableBytes);
        Assert.Equal(2, report.Statistics!.PhysicalCopies);
        Assert.Equal(new FileInfo(source).Length + "unknown origin".Length, report.Statistics.Bytes);
        Assert.Equal(1, report.Statistics.Unknown);
        Assert.Equal(0, report.Statistics.Documents);
        Assert.Contains(report.Files, f => f.File.RelativePath.EndsWith("unknown.pdf") && !f.SafeToRemove);
        Assert.All(before, p => Assert.Equal(p.Value, workspace.Files.Hash(p.Key)));
    }

    [Fact]
    public void CurrentAct_History_Trash_AndKit_AllBlockRemoval()
    {
        var workspace = new FileSystemObjectWorkspace(root); var location = ObjectSetup.Create(workspace, "Synthetic", "", GoldenCaseFiles.Locate().TemplatesDirectory);
        string source = Path.Combine(root, "input.pdf"); File.WriteAllText(source, "retained bytes");
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = session.Catalog.Site.Id, DisplayName = "Synthetic" }).Item;
        data.SelectObjectMaterial(material);
        var doc = data.ObjectDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт" }).Item; data.AttachFile(doc, source);
        var site = session.Catalog.Site;
        var org = new Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
        var person = new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
        var assignment = new DocSet.Domain.People.PersonAssignment { ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1" };
        session.Catalog.AddOrganization(org); session.Catalog.AddPerson(person); session.Catalog.AddAssignment(assignment); session.Catalog.AddDesignDocument(design);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var act = new Act { ObjectId = session.Catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic", StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2) };
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id);
        act.AddMaterial(material.Id, [doc.Id]); session.Save(data.CollectLibraryChanges(), new([act], [], session.Catalog));
        session.Generation.Generate(act.Id);
        var current = FileDependencies.Inspect(session);
        Assert.Contains(current.Dependencies, d => d.Kind == "object:material");
        Assert.Contains(current.Dependencies, d => d.Kind == "act");
        session.Catalog.RemoveObjectMaterial(material.Id);
        session.Repository.SaveChanges(new([], [], session.Catalog));
        var report = FileDependencies.Inspect(session);
        Assert.True(report.Complete, string.Join("\n", report.Blockers));
        Assert.Contains(report.Dependencies, d => d.Kind == "act-history");
        Assert.Contains(report.Dependencies, d => d.Kind == "file-history");
        Assert.Contains(report.Dependencies, d => d.Kind == "trash:material");
        Assert.Contains(report.Dependencies, d => d.Kind == "kit");
        Assert.Contains(report.Dependencies, d => d.Kind == "object-template");
        Assert.True(report.Statistics!.HistoricalVersions > 0);
        Assert.DoesNotContain(report.Files, f => f.SafeToRemove);
        Assert.Equal(0, report.PotentiallyReclaimableBytes);
        foreach (var protectedCopy in report.Files)
            Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [protectedCopy.File]));
        Assert.All(report.Files, file => Assert.True(File.Exists(session.Files.Resolve(location.Folder, file.File.RelativePath))));
    }

    [Fact]
    public void PendingOperationOrCorruptVersion_BlocksAllCandidates()
    {
        var workspace = new FileSystemObjectWorkspace(root); var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Path.Combine(root, "input.pdf"); File.WriteAllText(source, "version");
        var files = (FileSystemDocumentFiles)workspace.Files; var stored = files.Import(source, location.Folder);
        files.Register(location.Folder, "document", Guid.NewGuid(), stored, "input.pdf");
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        File.WriteAllText(files.Resolve(location.Folder, stored.RelativePath)!, "corruption");
        var corrupt = FileDependencies.Inspect(session);
        Assert.False(corrupt.Complete);
        Assert.Equal(1, corrupt.Statistics!.Damaged);
        File.WriteAllText(files.Resolve(location.Folder, stored.RelativePath)!, "version");
        files.WriteOperation(location.Folder, new(Guid.NewGuid(), "kit", "Building", "partial", DateTimeOffset.UtcNow));
        var report = FileDependencies.Inspect(session);
        Assert.False(report.Complete); Assert.Equal(0, report.PotentiallyReclaimableBytes);
        Assert.Equal(1, report.Statistics!.PendingOperations);
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
