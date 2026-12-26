using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Documents.Aosr;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class TrashHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-trash-history-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Selects_older_package_after_reopen_and_retains_conflicting_package()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "", null);
        Guid id;
        Guid packageId;
        Guid actId;
        string physical;
        using (var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
            var materials = data.AddObjectMaterialsFromText("Кабель\nСветильник\nТруба");
            data.SelectObjectMaterial(materials[1]);
            string source = Path.Combine(_root, "паспорт.pdf");
            File.WriteAllText(source, "синтетические данные");
            var doc = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, source);
            physical = data.FullPath(doc)!;
            var act = new Act { ObjectId = session.Catalog.Site.Id, WorkName = "Работы" };
            act.AddMaterial(materials[1].Id, [doc.Id]);
            actId = act.Id;
            id = materials[1].Id;
            session.Repository.SaveChanges(new([act], [], session.Catalog));
            session.Catalog.RemoveObjectMaterial(id);
            session.Repository.SaveChanges(new([], [], session.Catalog));
            var trash = (IObjectTrash)session.Repository;
            packageId = Assert.Single(trash.LoadTrash()).Id;
            session.Catalog.RemoveObjectMaterial(materials[2].Id);
            session.Repository.SaveChanges(new([], [], session.Catalog));
        }

        using var reopened = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var history = (IObjectTrash)reopened.Repository;
        var older = history.LoadTrashHistory().Single(package => package.Package.Id == packageId);
        Assert.Single(TrashDetails.Object(older).ActNumbers);
        history.RestoreDeleted(packageId);
        Assert.Equal(new[] { "Кабель", "Светильник" }, reopened.Repository.LoadCatalog().ObjectMaterials.Select(m => m.DisplayName));
        Assert.Single(reopened.Repository.LoadAct(actId)!.Materials.Single(m => m.ObjectMaterialId == id).DocumentIds);
        Assert.Equal("синтетические данные", File.ReadAllText(physical));
        var stillDeleted = Assert.Single(history.LoadTrash());
        var conflict = reopened.Repository.LoadCatalog();
        var original = stillDeleted.Before.ObjectMaterials.Single(m => stillDeleted.RemovedIds.Contains(m.Id));
        var replacement = new ObjectMaterial { Id = original.Id, ObjectId = conflict.Site.Id, DisplayName = "Поздняя запись" };
        conflict.AddObjectMaterial(replacement);
        reopened.Repository.SaveChanges(new([], [], conflict));
        Assert.Throws<InvalidOperationException>(() => history.RestoreDeleted(stillDeleted.Id));
        Assert.Single(history.LoadTrash());
        Assert.True(history.LoadTrashHistory().Single(package => package.Package.Id == packageId).Restored);
        Assert.Equal("Поздняя запись", reopened.Repository.LoadCatalog().ObjectMaterial(original.Id)!.DisplayName);
    }

    [Fact]
    public void Library_restore_preserves_document_order_and_flags_conflict()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        using var library = workspace.OpenLibrary();
        var card = new Material { Name = "Кабель", Documents = [new() { Kind = "Паспорт" }, new() { Kind = "Сертификат" }, new() { Kind = "Декларация" }] };
        var certificate = card.Documents[1];
        library.Save(new([card], [], [], [], [], [], []));
        card.Documents.Remove(certificate);
        library.Save(new([card], [], [], [], [], [], []));
        using var restarted = workspace.OpenLibrary();
        var trash = (ILibraryTrash)restarted;
        var entry = Assert.Single(trash.LoadTrashHistory());
        Assert.Equal("Сертификат", Assert.Single(TrashDetails.Library(entry).Items).Type);
        trash.RestoreDeleted(entry.Package.Id);
        Assert.Equal(new[] { "Паспорт", "Сертификат", "Декларация" }, Assert.Single(restarted.Load().Materials).Documents.Select(d => d.Kind));
        Assert.True(Assert.Single(trash.LoadTrashHistory()).Restored);
        Assert.Empty(trash.LoadTrash());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
