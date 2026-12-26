using System.Text;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Documents.Aosr;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class BatchDocumentExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-batch-documents-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Exports_structure_with_safe_names_and_publishes_new_directory()
    {
        using var session = Create();
        var data = Data(session);
        var material = Assert.Single(data.AddObjectMaterialsFromText(new string('Ж', 124) + string.Concat(Enumerable.Repeat("🙂", 30))));
        data.SelectObjectMaterial(material);
        data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("a.pdf"));
        data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("b.pdf"));
        var scheme = new SupportingDocument { ObjectId = session.Catalog.Site.Id, Kind = SupportingDocumentKind.ExecutiveScheme, Title = "Схема К1" };
        data.AttachFile(scheme, Source("c.pdf"));
        session.Catalog.AddSupportingDocument(scheme);
        var plan = data.PlanDocumentExport();
        var preview = data.PreviewExport(plan);
        Assert.Equal(3, preview.AvailableCount);
        Assert.Equal(0, preview.SkippedCount);
        string output = Path.Combine(_root, "Передача");
        var first = data.PublishExport(preview, output);
        var second = data.PublishExport(preview, output);
        Assert.NotEqual(first.Folder, second.Folder);
        Assert.Equal(3, first.Files);
        Assert.Equal(3, Directory.GetFiles(second.Folder, "*", SearchOption.AllDirectories).Length);
        Assert.All(preview.Items, i => Assert.True(File.Exists(Path.Combine(first.Folder, i.RelativeTarget))));
        Assert.Contains(preview.Items, i => i.RelativeTarget.EndsWith(" (2).pdf"));
        Assert.All(preview.Items, i => Assert.All(i.RelativeTarget.Split(Path.DirectorySeparatorChar), x => Assert.True(x.Length <= 160)));
        Assert.All(preview.Items, i => Assert.All(i.RelativeTarget.Split(Path.DirectorySeparatorChar),
            segment => Assert.InRange(Encoding.UTF8.GetByteCount(segment), 1, 255)));
        string materialFolder = preview.Items.First(i => i.Document.MaterialId == material.Id).Document.Folders.Last();
        Assert.EndsWith("🙂", materialFolder);
        Assert.DoesNotContain('\uFFFD', materialFolder);
        var section = data.PreviewExport(plan.Where(p => p.MaterialId == material.Id).ToList());
        Assert.Equal(2, data.PublishExport(section, output).Files);
        Assert.Throws<InvalidOperationException>(() => data.PublishExport(preview, session.Location.Folder));
        Assert.Throws<InvalidOperationException>(() => data.PublishExport(preview, Path.Combine(session.Library.Folder, "Вывод")));
        var other = new FileSystemObjectWorkspace(_root);
        var location2 = ObjectSetup.Create(other, "Другой", "", null);
        Assert.Throws<InvalidOperationException>(() => data.PublishExport(preview, Path.Combine(location2.Folder, "Вывод")));
    }

    [Fact]
    public void Blocks_unverified_and_cancelled_exports_and_reports_explicit_partial_export()
    {
        using var session = Create();
        var data = Data(session);
        data.SelectObjectMaterial(Assert.Single(data.AddObjectMaterialsFromText("Кабель")));
        var valid = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, Source("valid.pdf"));
        var corrupt = data.AddMaterialDocument(MaterialDocumentScope.Object, "Сертификат", null, Source("corrupt.pdf"));
        var unverified = data.AddMaterialDocument(MaterialDocumentScope.Object, "Свидетельство", null, Source("legacy.pdf"));
        unverified.FileHash = null;
        data.AddMaterialDocument(MaterialDocumentScope.Object, "Заключение", null, null);
        File.WriteAllText(data.FullPath(corrupt)!, "повреждение");
        var plan = data.PlanDocumentExport();
        var preview = data.PreviewExport(plan);
        Assert.Equal(3, preview.SkippedCount);
        Assert.Contains(preview.Items, i => i.Source.State == DocumentFileState.HashMismatch);
        Assert.Contains(preview.Items, i => i.Source.State == DocumentFileState.Unverified);
        string output = Path.Combine(_root, "Вывод");
        Assert.Throws<InvalidOperationException>(() => data.PublishExport(preview, output));
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => data.PublishExport(preview, output, allowSkipped: true, cancellation.Token,
            new CancelOnProgress(cancellation)));
        Assert.Empty(Directory.GetFileSystemEntries(output));
        var partial = data.PublishExport(preview, output, allowSkipped: true);
        Assert.Equal(1, partial.Files);
        Assert.Contains("Пропущено: 3", File.ReadAllText(Path.Combine(partial.Folder, "Отчёт о пропущенных документах.txt")));
        File.Delete(data.FullPath(valid)!);
        Assert.Throws<IOException>(() => data.PublishExport(preview, output, allowSkipped: true));
        Assert.Single(Directory.GetFileSystemEntries(output));
    }

    private sealed class CancelOnProgress(CancellationTokenSource source) : IProgress<DocumentExportProgress>
    {
        public void Report(DocumentExportProgress value) => source.Cancel();
    }

    private ObjectSession Create()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        return ObjectSession.Open(workspace, ObjectSetup.Create(workspace, "Объект", "", null), new AosrDocumentRenderer());
    }

    private static ObjectData Data(ObjectSession session) => new(session.Catalog, () => [], session.Files, session.Location.Folder, session.Library.Folder);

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
