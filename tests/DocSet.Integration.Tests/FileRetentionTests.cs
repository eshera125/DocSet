using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;

namespace DocSet.Integration.Tests;

/// <summary>Уже действующая гарантия: обычное удаление записи не удаляет исходник и сохранённые байты.</summary>
public sealed class FileRetentionTests
{
    [Theory]
    [InlineData("document")]
    [InlineData("material")]
    [InlineData("scheme")]
    [InlineData("design")]
    [InlineData("library-card")]
    public void OrdinaryDelete_Save_Reopen_PreservesSourceAndStoredFiles(string kind)
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-retention-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string source = Path.Combine(root, "user-source.pdf");
            File.WriteAllText(source, "synthetic original bytes");
            string otherSource = Path.Combine(root, "other-source.pdf");
            File.WriteAllText(otherSource, "unrelated synthetic bytes");
            var files = new FileSystemDocumentFiles();
            string hash = files.Hash(source);
            var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "workspace"));
            var location = workspace.CreateObjectFolder("Synthetic");
            Guid removedId;
            string storedPath;
            using (var library = workspace.OpenLibrary())
            using (var repository = workspace.Open(location))
            {
                var catalog = new ObjectCatalog(new ObjectSite { Name = "Synthetic" }, [], [], [], [], [], [], [], []);
                var data = new ObjectData(catalog, () => [], files, location.Folder, library.Folder);
                var card = data.CreateCard("Synthetic card");
                data.SelectCard(card);
                var shared = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Shared" }).Item;
                data.AttachFile(shared, kind == "library-card" ? source : otherSource);
                var material = data.AddToObject(card);
                data.SelectObjectMaterial(material);
                var document = data.ObjectDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Local" }).Item;
                data.AttachFile(document, kind is "document" or "material" ? source : otherSource);
                var scheme = data.Schemes.Editor.AddRow();
                data.AttachFile(scheme.Document, kind == "scheme" ? source : otherSource);
                var design = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Code = "RD" }).Item;
                data.AttachFile(design, kind == "design" ? source : otherSource);
                library.Save(data.CollectLibraryChanges());
                repository.ReplaceObject(catalog, []);
                data.AcceptChanges();

                storedPath = kind switch
                {
                    "library-card" => data.FullPath(shared)!,
                    "scheme" => data.FullPath(scheme.Document.FilePath)!,
                    "design" => data.FullPath(design.FilePath)!,
                    _ => data.FullPath(document)!,
                };
                // Удаляется последняя локальная ссылка именно на эти байты; автоматический GC также запрещён.
                // Для общей карточки остаётся независимый снимок объекта, который тоже должен работать.
                Assert.NotEqual(source, storedPath);
                Assert.Equal(hash, files.Hash(storedPath));
                switch (kind)
                {
                    case "document":
                        removedId = document.Id;
                        data.ObjectDocuments.DeleteRows([data.ObjectDocuments.RowOf(document)!]);
                        break;
                    case "material":
                        removedId = material.Id;
                        data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(material)!]);
                        break;
                    case "scheme":
                        removedId = scheme.DocumentId;
                        data.Schemes.Editor.DeleteRows([scheme]);
                        break;
                    case "design":
                        removedId = design.Id;
                        data.Design.DeleteRows([data.Design.RowOf(design)!]);
                        break;
                    default:
                        removedId = card.Id;
                        data.LibraryMaterials.DeleteRows([data.LibraryMaterials.RowOf(card)!]);
                        break;
                }
                data.PrepareSave();
                library.Save(data.CollectLibraryChanges());
                repository.SaveChanges(new ObjectChanges([], [], catalog));
                data.AcceptChanges();
            }

            using (var library = workspace.OpenLibrary())
            using (var repository = workspace.Open(location))
            {
                var loaded = repository.LoadCatalog(library);
                switch (kind)
                {
                    case "document": Assert.DoesNotContain(loaded.ObjectMaterials.SelectMany(m => m.Documents), d => d.Id == removedId); break;
                    case "material": Assert.Null(loaded.ObjectMaterial(removedId)); break;
                    case "scheme": Assert.Null(loaded.SupportingDocument(removedId)); break;
                    case "design": Assert.Null(loaded.DesignDocument(removedId)); break;
                    default: Assert.DoesNotContain(library.Load().Materials, c => c.Id == removedId); break;
                }
                Assert.Equal(hash, files.Hash(source));
                Assert.Equal(hash, files.Hash(storedPath));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            // Удаляется только созданная этим тестом TEMP-папка, без входных пользовательских путей.
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
