using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DocSet.FileStorage.Contracts.Tests;

/// <summary>Только новые синтетические источники/БД. Рабочие пути и legacy не принимаются.</summary>
internal sealed class StorageFixture : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "docset-storage-contracts-" + Guid.NewGuid().ToString("N"));
    public string ObjectFolder => Path.Combine(Root, "object");
    public string LibraryFolder => Path.Combine(Root, "library");
    public FileSystemDocumentFiles Files { get; } = new();
    public ObjectCatalog Catalog { get; }
    public List<Act> Acts { get; } = [];
    public ObjectData Data { get; }
    public ObjectMaterial Material { get; }
    public MaterialDocument Document { get; }
    public SqliteObjectRepository Repository { get; }

    public StorageFixture()
    {
        Directory.CreateDirectory(ObjectFolder);
        Directory.CreateDirectory(LibraryFolder);
        Catalog = new ObjectCatalog(new ObjectSite { Name = "Synthetic" }, [], [], [], [], [], [], [], []);
        Data = new ObjectData(Catalog, () => Acts, Files, ObjectFolder, LibraryFolder);
        Material = Data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = Catalog.Site.Id, DisplayName = "Synthetic material" }).Item;
        Document = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Passport", Number = "1" };
        Material.Documents.Add(Document);
        Data.SelectObjectMaterial(Material);
        Data.ObjectMaterials.History.Clear();
        Repository = new SqliteObjectRepository(Path.Combine(ObjectFolder, "object.docset"));
        Repository.ReplaceObject(Catalog, Acts);
        Data.AcceptChanges();
    }

    public string Source(string name, string content)
    {
        string path = Path.Combine(Root, "sources", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public Act NewAct(int number)
    {
        var act = new Act { ObjectId = Catalog.Site.Id, NumberBase = number, SortOrder = number, WorkName = "Synthetic work" };
        act.AddMaterial(Material.Id, [Document.Id]);
        Acts.Add(act);
        return act;
    }

    public void Save()
    {
        Data.PrepareSave();
        Repository.SaveChanges(new ObjectChanges(Acts, [], Catalog));
        Data.AcceptChanges();
    }

    // Порядок материалов, схем и назначений РД сохраняется; выбор документов — множество ID.
    public static string Graph(Act act) => JsonSerializer.Serialize(new
    {
        act.Id,
        Materials = act.Materials.Select(m => new { m.ObjectMaterialId, m.DisplayNameOverride, Documents = m.DocumentIds.Order().ToArray() }).ToArray(),
        Supporting = act.SupportingDocumentIds.ToArray(),
        Design = act.DesignRefs.ToArray(),
    });

    public void AssertBytes(MaterialDocument document, string expectedHash)
    {
        Assert.Equal(expectedHash, document.FileHash);
        string path = Assert.IsType<string>(Data.FullPath(document));
        Assert.True(File.Exists(path), "Связь должна разрешаться в существующий файл");
        Assert.Equal(expectedHash, Files.Hash(path));
    }

    public void Dispose()
    {
        Repository.Dispose();
        SqliteConnection.ClearAllPools();
        // Root создан этим экземпляром, не содержит пользовательских данных.
        Directory.Delete(Root, recursive: true);
    }
}

internal sealed class UnusedRenderer : IAosrDocumentRenderer
{
    public TemplateCheck ValidateTemplate(string path) => throw new NotSupportedException();
    public string ComputeInputHash(Act act, ObjectCatalog catalog, string version) => throw new NotSupportedException();
    public AosrRenderResult Render(Act act, ObjectCatalog catalog, string template, string output, DateTimeOffset at) => throw new NotSupportedException();
}
