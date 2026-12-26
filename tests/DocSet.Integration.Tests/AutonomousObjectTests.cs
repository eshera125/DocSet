using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class AutonomousObjectTests
{
    [Theory]
    [InlineData("material")]
    [InlineData("scheme")]
    [InlineData("design")]
    public void IssuedActs_KeepInputVersions_UntilExplicitIndividualRefresh(string kind)
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-pins-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new FileSystemObjectWorkspace(root);
            var location = ObjectSetup.Create(workspace, "Synthetic", "", GoldenCaseFiles.Locate().TemplatesDirectory);
            string source = Path.Combine(root, "input.pdf"); File.WriteAllText(source, "old bytes");
            Guid firstId, secondId;
            using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
            {
                var data = new ObjectData(s.Catalog, () => [], s.Files, location.Folder, s.Library.Folder);
                var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = s.Catalog.Site.Id, DisplayName = "Synthetic" }).Item;
                data.SelectObjectMaterial(material);
                var doc = data.ObjectDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "old" }).Item;
                var scheme = data.Schemes.Editor.AddRow().Document; scheme.Number = "old";
                var design = data.Design.Add(new DesignDocument { ObjectId = s.Catalog.Site.Id, Code = "old" }).Item;
                data.AttachFile(doc, source); data.AttachFile(scheme, source); data.AttachFile(design, source);
                var site = s.Catalog.Site;
                var org = new ObjectSite().CustomerId is null ? new Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true } : new Organization();
                var person = new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
                var assignment = new DocSet.Domain.People.PersonAssignment { ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
                s.Catalog.AddOrganization(org); s.Catalog.AddPerson(person); s.Catalog.AddAssignment(assignment);
                site.CustomerId = site.GeneralContractorId = org.Id;
                var act = new Act { ObjectId = s.Catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic", StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2) };
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
                act.AddMaterial(material.Id, [doc.Id]); act.SupportingDocumentIds.Add(scheme.Id); act.AddDesign(design.Id);
                var second = act.Duplicate(); second.NumberBase = 2; firstId = act.Id; secondId = second.Id;
                s.Save(data.CollectLibraryChanges(), new([act, second], [], s.Catalog));
                var old = s.Generation.Generate(firstId); s.Generation.Generate(secondId);
                var oldFiles = old.Files.ToDictionary(f => f.FullPath, f => s.Files.Hash(f.FullPath));
                File.WriteAllText(source, "new bytes");
                if (kind == "material") { doc.Number = "new"; data.AttachFile(doc, source); }
                if (kind == "scheme") { scheme.Number = "new"; data.AttachFile(scheme, source); }
                if (kind == "design") { design.Code = "new"; data.AttachFile(design, source); }
                s.Save(data.CollectLibraryChanges(), new([], [], s.Catalog));
                // Foundation D (D.8): историческая редакция остаётся неизменной и воспроизводится явно; исходные файлы комплекта не меняются.
                var pinnedId = old.InputVersionId!.Value;
                var reproduced = s.Generation.ReproduceHistoricalRevision(firstId, pinnedId);
                Assert.Equal(old.Artifact.InputHash, reproduced.Artifact.InputHash);
                Assert.All(oldFiles, p => Assert.Equal(p.Value, s.Files.Hash(p.Key)));
            }
            using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
            {
                var versions = (IActInputVersions)s.Repository;
                var first = versions.LoadActInput(firstId)!;
                var second = versions.LoadActInput(secondId)!;
                Assert.Equal(first.Id, versions.LoadActInput(firstId)!.Id);
                var previous = s.Generation.ReproduceHistoricalRevision(firstId, first.Id);
                s.Generation.UpdateActVersions(firstId);
                var updated = s.Generation.Generate(firstId);
                Assert.NotEqual(previous.Artifact.InputHash, updated.Artifact.InputHash);
                Assert.Equal(second.Id, versions.LoadActInput(secondId)!.Id);
                Assert.True(versions.LoadActInputHistory().Count >= 3);
                var oldHash = workspace.Files.Hash(Path.Combine(root, "input.pdf"));
                Assert.Contains(versions.LoadActInput(firstId)!.Files, link =>
                    ((IVersionedDocumentFiles)s.Files).Inventory(location.Folder).Versions.Any(v => v.Id == link.VersionId && v.Sha256 == oldHash));
                Assert.All(s.Generation.ReproduceHistoricalRevision(secondId, second.Id).Preflight.Attachments,
                    a => Assert.Equal("old bytes", File.ReadAllText(a.SourcePath)));
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Transfer_WithoutLibrary_GeneratesFromLocalSharedVersion()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-autonomy-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "a"));
            var location = ObjectSetup.Create(workspace, "Synthetic", "", GoldenCaseFiles.Locate().TemplatesDirectory);
            string source = Path.Combine(root, "passport.pdf"); File.WriteAllText(source, "original shared version");
            Guid actId, docId;
            using (var s = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
            {
                var data = new ObjectData(s.Catalog, () => [], s.Files, location.Folder, s.Library.Folder);
                var card = data.CreateCard("Synthetic"); data.SelectCard(card);
                var doc = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт" }).Item;
                docId = doc.Id; data.AttachFile(doc, source);
                var material = data.AddToObject(card);
                var site = s.Catalog.Site;
                var org = new Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
                var person = new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
                var assignment = new DocSet.Domain.People.PersonAssignment { ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
                var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1" };
                s.Catalog.AddOrganization(org); s.Catalog.AddPerson(person); s.Catalog.AddAssignment(assignment); s.Catalog.AddDesignDocument(design);
                site.CustomerId = site.GeneralContractorId = org.Id;
                var act = new Act { ObjectId = s.Catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic", StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2) };
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
                act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
                act.AddDesign(design.Id);
                act.AddMaterial(material.Id, [doc.Id]); actId = act.Id;
                s.Save(data.CollectLibraryChanges(), new([act], [], s.Catalog));
            }
            var destination = new FileSystemObjectWorkspace(Path.Combine(root, "b"));
            var copy = destination.CreateObjectFolder("Copy");
            foreach (var path in Directory.EnumerateFiles(location.Folder, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(copy.Folder, Path.GetRelativePath(location.Folder, path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(path, target);
            }
            Directory.Move(workspace.Root, Path.Combine(root, "unavailable"));
            using var moved = ObjectSession.Open(destination, copy, new AosrDocumentRenderer());
            Assert.Empty(moved.Library.Load().Materials);
            var result = moved.Generation.Generate(actId);
            var attachment = Assert.Single(result.Preflight.Attachments);
            Assert.Equal(docId, attachment.DocumentId);
            Assert.True(attachment.Exists);
            Assert.StartsWith(copy.Folder, attachment.SourcePath);
            Assert.Equal("original shared version", File.ReadAllText(result.Files.Single(f => f.Kind == "Приложение").FullPath));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
