using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Documents.Aosr;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class ObjectFileCenterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-file-center-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Same_document_id_has_independent_versions_per_material()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "", null);
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var materials = data.AddObjectMaterialsFromText("Кабель\nСветильник");
        Guid documentId = Guid.NewGuid();
        MaterialDocument Add(ObjectMaterial owner, string number)
        {
            data.SelectObjectMaterial(owner);
            return data.ObjectDocuments.Add(new() { Id = documentId, Scope = MaterialDocumentScope.Object,
                Kind = "Паспорт", Number = number, DateText = "21.11.2026" }).Item;
        }
        var cable = Add(materials[0], "К-12");
        var lamp = Add(materials[1], "С-45");
        string first = Source("один.pdf"), second = Source("два.pdf"), replacement = Source("три.pdf");
        data.AttachFile(cable, first);
        data.AttachFile(lamp, second);
        data.SelectObjectMaterial(materials[0]);
        data.AttachFile(cable, replacement);

        var rows = data.PlanDocumentExport();
        Assert.All(rows, row => Assert.Equal(documentId, row.DocumentId));
        var cableRow = Assert.Single(rows, row => row.Matches("кабель к-12 21.11.2026"));
        var cableVersions = data.FileVersions(cableRow, rows);
        Assert.Equal(2, cableVersions.Count);
        Assert.Equal("три.pdf", Assert.Single(cableVersions, row => row.IsCurrent).Version.OriginalName);
        var lampRow = Assert.Single(rows, row => row.MaterialId == materials[1].Id);
        Assert.Equal("два.pdf", Assert.Single(data.FileVersions(lampRow, rows)).Version.OriginalName);
        Assert.Equal(DocumentFileState.Verified, data.Inspect(cableRow).State);
        File.WriteAllText(data.FullPath(cable)!, "подмена");
        Assert.Equal(DocumentFileState.HashMismatch, data.Inspect(cableRow).State);
        File.Delete(data.FullPath(lamp)!);
        Assert.Equal(DocumentFileState.Missing, data.Inspect(lampRow).State);
    }

    [Fact]
    public void Filtered_plan_preserves_metadata_and_identity_at_ten_thousand_rows()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "", null);
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        for (int i = 0; i < 10_000; i++)
            session.Catalog.AddSupportingDocument(new SupportingDocument
            {
                ObjectId = session.Catalog.Site.Id,
                Kind = SupportingDocumentKind.TestReport,
                TypeText = "Гидравлическое испытание",
                Number = $"ПР-{i:00000}",
                Title = "Трубопровод",
                Date = new DateOnly(2026, 11, 21)
            });
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var plan = data.PlanDocumentExport();
        Assert.Equal(10_000, plan.Count);
        var chosen = Assert.Single(plan, row => row.Category == "Протоколы испытаний" && row.Matches("трубопровод пр-09990 21.11.2026"));
        Assert.Equal("Гидравлическое испытание", chosen.Type);
        Assert.Equal(DocumentFileState.NotAttached, data.Inspect(chosen).State);
        Assert.Equal("ПР-09999", plan.OrderByDescending(row => row.Number, StringComparer.Ordinal).First().Number);
    }

    [Theory]
    [InlineData("unsafe", DocumentFileState.UnsafePath)]
    [InlineData("access", DocumentFileState.AccessDenied)]
    [InlineData("read", DocumentFileState.ReadError)]
    public void Inspect_reports_path_and_access_failures_separately(string failure, DocumentFileState expected)
    {
        Assert.Equal(expected, DocumentFileStatus.Inspect(new UnreadableFiles(failure), _root, "file.pdf", "hash").State);
    }

    private sealed class UnreadableFiles(string failure) : IDocumentFiles
    {
        public string? Resolve(string storeRoot, string? relativePath) => failure switch
        {
            "access" => throw new UnauthorizedAccessException(),
            "read" => throw new IOException(),
            _ => null
        };
        public StoredFile Import(string sourcePath, string storeRoot) => throw new NotSupportedException();
        public IDisposable HoldDirectory(string path, bool create) => throw new NotSupportedException();
        public void CopyVerified(string sourcePath, string targetPath, string expectedHash) => throw new NotSupportedException();
        public string Hash(string fullPath) => throw new NotSupportedException();
    }

    private string Source(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, name);
        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
