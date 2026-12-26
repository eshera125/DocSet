using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class FreshWorkspaceTests
{
    [Fact]
    public void CreateSaveAndReopen_UsesCurrentFormatAndLocalDocumentVersion()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-fresh-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new FileSystemObjectWorkspace(root);
            var location = ObjectSetup.Create(workspace, "Тестовый объект", "Тестовый адрес", null);
            string source = Path.Combine(root, "passport.pdf");
            File.WriteAllText(source, "synthetic passport");
            var files = (IVersionedDocumentFiles)workspace.Files;
            Guid actId, materialId, documentId;
            using (var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
            {
                Assert.Empty(session.Library.Load().Materials);
                Assert.Empty(session.InitialActs);
                Assert.Equal(SqliteSchema.CurrentVersion, Assert.IsType<SqliteObjectRepository>(session.Repository).SchemaVersion);
                var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
                var card = data.CreateCard("Тестовый материал");
                data.SelectCard(card);
                var doc = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт" }).Item;
                data.AttachFile(doc, source);
                var material = data.AddToObject(card);
                var act = new Act { ObjectId = session.Catalog.Site.Id, NumberBase = 1, WorkName = "Тестовая работа" };
                act.AddMaterial(material.Id, [doc.Id]);
                session.Save(data.CollectLibraryChanges(), new([act], [], session.Catalog));
                (actId, materialId, documentId) = (act.Id, material.Id, doc.Id);
            }

            using var reopened = ObjectSession.Open(new FileSystemObjectWorkspace(root), location, new AosrDocumentRenderer());
            Assert.Equal("Тестовый адрес", reopened.Catalog.Site.Address);
            Assert.Equal(actId, Assert.Single(reopened.InitialActs).Id);
            var link = Assert.Single(reopened.InitialActs[0].Materials);
            Assert.Equal(materialId, link.ObjectMaterialId);
            Assert.Equal(documentId, Assert.Single(link.DocumentIds));
            var snapshot = Assert.Single(reopened.Catalog.ObjectMaterials).CardSnapshot!;
            var localDoc = Assert.Single(snapshot.Documents);
            Assert.Equal(documentId, localDoc.Id);
            Assert.Equal("synthetic passport", File.ReadAllText(workspace.Files.Resolve(location.Folder, localDoc.FilePath)!));
            Assert.Single(reopened.Library.Load().Materials);
            Assert.Single(files.Inventory(location.Folder).Versions);
            Assert.Single(files.Inventory(reopened.Library.Folder).Versions);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
