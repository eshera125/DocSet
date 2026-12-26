using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class DocumentExportTests
{
    [Fact]
    public void Search_and_export_use_metadata_without_changing_storage_versions()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new FileSystemObjectWorkspace(root);
            var location = ObjectSetup.Create(workspace, "Синтетический объект", "", null);
            string source = Path.Combine(root, "source.pdf");
            File.WriteAllText(source, "синтетическое содержимое");
            using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
            var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
            var material = Assert.Single(data.AddObjectMaterialsFromText("Кабель/силовой"));
            material.LocalBrand = "ВВГнг";
            material.LocalManufacturer = "Завод № 1";
            data.SelectObjectMaterial(material);
            var document = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", new() { Number = "А/4", DateText = "05.11.2026" }, source);
            var versions = (IVersionedDocumentFiles)session.Files;
            var initial = versions.Inventory(location.Folder);
            string output = Path.Combine(root, "Выгрузка");

            var plan = Assert.Single(data.PlanDocumentExport());
            Assert.False(Directory.Exists(output));
            Assert.True(plan.Matches("ввгнг завод А/4 паспорт"));
            Assert.False(plan.Matches("сертификат"));
            Assert.Equal("Кабель силовой — Паспорт — А 4.pdf", plan.Name);
            string first = data.Export(plan, output, hierarchy: true);
            string second = data.Export(plan, output, hierarchy: true);
            Assert.Equal(Path.Combine(output, "Материалы", "Кабель силовой", plan.Name), first);
            Assert.EndsWith(" (2).pdf", second);
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(first));
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(second));
            Assert.Throws<InvalidOperationException>(() => data.Export(document, Path.Combine(location.Folder, "files")));

            document.Number = "новое имя";
            Assert.NotEqual(plan.Name, data.FileName(document));
            var after = versions.Inventory(location.Folder);
            Assert.Equal(initial.Links, after.Links);
            Assert.Equal(initial.Versions, after.Versions);
            Assert.Equal(initial.Locations, after.Locations);
            File.WriteAllText(data.FullPath(document)!, "повреждённые байты");
            Assert.Throws<IOException>(() => data.Export(document, output));
            Assert.Equal(2, Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Count());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("CON", "_CON.pdf")]
    [InlineData("LPT¹.report", "_LPT¹.report.pdf")]
    [InlineData("a:/b*?<>\\|\"", "a b.pdf")]
    [InlineData(" ", "source.pdf")]
    public void Names_are_safe_Windows_components(string metadata, string expected)
    {
        Assert.Equal(expected, DocumentFileNames.Name("source.pdf", metadata));
        string longName = DocumentFileNames.Name("source.pdf", new string('Ж', 260) + "🙂");
        Assert.True(longName.Length <= 160);
        Assert.EndsWith(".pdf", longName);
    }
}
