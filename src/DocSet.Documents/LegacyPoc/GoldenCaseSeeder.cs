using DocSet.Application.Objects;

namespace DocSet.Documents.LegacyPoc;

/// <summary>
/// Dev/POC seed тестового объекта: папка объекта в рабочей области, копии шаблонов АОСР.docx и XLSX-реестров в templates/
/// (оригиналы в legacy не меняются), импорт Golden Case case-001: карточки материалов, НТД, люди и организации —
/// в общую библиотеку, данные объекта — в БД объекта (одна транзакция в каждой).
/// </summary>
public static class GoldenCaseSeeder
{
    public const string ObjectFolderName = "case-001";

    public static (ObjectLocation Location, GoldenCaseImport Import) Seed(IObjectWorkspace workspace, GoldenCaseFiles files, string folderName = ObjectFolderName)
    {
        var location = workspace.CreateObjectFolder(folderName);
        ObjectSetup.CopyTemplates(files.TemplatesDirectory, location, overwrite: true);
        var import = GoldenCaseObjectImporter.Import(files.WorkbookPath);
        using (var library = workspace.OpenLibrary())
        {
            var c = import.Catalog;
            library.Save(LibraryChanges.Upsert(new LibrarySnapshot(c.Materials, c.NormativeDocuments, c.Organizations, c.Persons)));
        }

        using var repository = workspace.Open(location);
        repository.ReplaceObject(import.Catalog, import.Acts);
        return (location, import);
    }
}
