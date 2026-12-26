using DocSet.Infrastructure.Library;

namespace DocSet.Integration.Tests;

public sealed class FileVersionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docset-versions-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public void UndoRedoAndDetach_RestoreTheExactVersionLinkWithoutDeletingHistory()
    {
        Directory.CreateDirectory(root);
        var files = new FileSystemDocumentFiles();
        var catalog = new DocSet.Domain.Objects.ObjectCatalog(new(), [], [], [], [], [], [], [], []);
        var data = new DocSet.Application.Library.ObjectData(catalog, () => [], files, Path.Combine(root, "store"));
        var material = data.ObjectMaterials.Add(new DocSet.Domain.Library.ObjectMaterial { ObjectId = catalog.Site.Id }).Item;
        data.SelectObjectMaterial(material);
        var doc = data.ObjectDocuments.Add(new DocSet.Domain.Library.MaterialDocument { Scope = DocSet.Domain.Library.MaterialDocumentScope.Object }).Item;
        string source = Path.Combine(root, "file.pdf"); File.WriteAllText(source, "one"); data.AttachFile(doc, source);
        var first = Assert.Single(files.Inventory(data.ObjectFolder!).Links).VersionId;
        File.WriteAllText(source, "two"); data.AttachFile(doc, source);
        var second = Assert.Single(files.Inventory(data.ObjectFolder!).Links).VersionId;
        Assert.NotEqual(first, second);
        data.ObjectDocuments.History.Undo(); Assert.Equal(first, Assert.Single(files.Inventory(data.ObjectFolder!).Links).VersionId);
        data.ObjectDocuments.History.Redo(); Assert.Equal(second, Assert.Single(files.Inventory(data.ObjectFolder!).Links).VersionId);
        data.DetachFile(doc); Assert.Empty(files.Inventory(data.ObjectFolder!).Links);
        data.ObjectDocuments.History.Undo(); Assert.Equal(second, Assert.Single(new FileSystemDocumentFiles().Inventory(data.ObjectFolder!).Links).VersionId);
        Assert.Equal(2, files.Inventory(data.ObjectFolder!).Versions.Count);
    }
    [Fact]
    public void IdenticalBytes_DifferentNames_Deduplicate_WithoutMergingDocuments()
    {
        Directory.CreateDirectory(root);
        var files = new FileSystemDocumentFiles();
        string a = Path.Combine(root, "a.pdf"), b = Path.Combine(root, "b.pdf"), store = Path.Combine(root, "store");
        File.WriteAllText(a, "version one"); File.WriteAllText(b, "version one");
        var first = files.Import(a, store); var same = files.Import(b, store);
        Assert.Equal(first, same);
        Guid doc = Guid.NewGuid();
        var v1 = files.Register(store, "material-a", doc, first, "a.pdf");
        var other = files.Register(store, "material-b", doc, same, "b.pdf");
        Assert.NotEqual(v1.FileRecordId, other.FileRecordId);
        File.WriteAllText(a, "version two");
        var v2 = files.Register(store, "material-a", doc, files.Import(a, store), "a.pdf");
        Assert.NotEqual(v1.Id, v2.Id);
        Assert.Equal(v1.FileRecordId, v2.FileRecordId);
        var inventory = new FileSystemDocumentFiles().Inventory(store);
        Assert.Equal(3, inventory.Versions.Count);
        Assert.Equal(2, inventory.Records.Count);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(store, "files"), "*", SearchOption.AllDirectories).Length);
        Assert.Equal("version one", File.ReadAllText(files.Resolve(store, first.RelativePath)!));
        Assert.Equal(v1, inventory.Versions.Single(v => v.Id == v1.Id));
        File.WriteAllText(files.Resolve(store, first.RelativePath)!, "tampered");
        Assert.Throws<IOException>(() => files.Register(store, "material-a", doc, first, "a.pdf"));
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); }
}
