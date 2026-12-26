using System.Globalization;
using DocSet.Application.Objects;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record ObjectDocumentFile(Guid DocumentId, string Category, string Owner, string Name,
    string SearchText, IReadOnlyList<string> Folders, string? RelativePath, string? ExpectedHash)
{
    public string Context { get; init; } = "";
    public Guid? MaterialId { get; init; }
    public string Type { get; init; } = "";
    public string Title { get; init; } = "";
    public string Number { get; init; } = "";
    public string Date { get; init; } = "";
    public string Organization { get; init; } = "";
    public bool AppliesToObject { get; init; } = true;
    public string PhysicalName => RelativePath?.Split('/', '\\').Last() ?? "";
    public bool HasFile => !string.IsNullOrWhiteSpace(RelativePath);

    public bool Matches(string query) => MaterialSearch.Matches(query, Category, Owner, Name, PhysicalName, SearchText);
}

public sealed partial class ObjectData
{
    public string FileName(MaterialDocument document)
    {
        var shared = Catalog.Materials.FirstOrDefault(card => card.Documents.Contains(document));
        var material = shared is null ? Catalog.ObjectMaterials.FirstOrDefault(owner => Catalog.AllDocumentsOf(owner).Contains(document)) : null;
        return MaterialFileName(document, material is null ? shared?.Name : Catalog.ObjectNameOf(material));
    }

    public static string FileName(DesignDocument document) => DocumentFileNames.Name(document.FilePath,
        document.Code, document.Section, document.Revision, document.Sheets, document.IssueDate);

    public static string FileName(SupportingDocument document) => DocumentFileNames.Name(document.FilePath,
        document.TypeText, document.Number, document.Title, document.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static string MaterialFileName(MaterialDocument document, string? materialName) =>
        DocumentFileNames.MaterialName(document.FilePath ?? "", string.IsNullOrWhiteSpace(materialName) ? "Материал" : materialName,
            string.IsNullOrWhiteSpace(document.Kind) ? PendingDocumentKind : document.Kind,
            string.Equals(document.Number.Trim(), "б/н", StringComparison.OrdinalIgnoreCase) ? "" : document.Number);

    private static string MaterialDocumentTitle(MaterialDocument document, string? materialName)
    {
        if (string.IsNullOrWhiteSpace(document.Kind) || document.Kind == PendingDocumentKind) return string.Empty;
        string typeAndNumber = string.IsNullOrWhiteSpace(document.Number) ? document.Kind : $"{document.Kind} № {document.Number}";
        return string.IsNullOrWhiteSpace(materialName) ? typeAndNumber : $"{typeAndNumber} — {materialName}";
    }

    public IReadOnlyList<ObjectDocumentFile> PlanDocumentExport()
    {
        var result = new List<ObjectDocumentFile>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in Catalog.ObjectMaterials)
        {
            var card = Catalog.ObjectCard(material);
            string name = Catalog.ObjectNameOf(material);
            string baseFolder = DocumentFileNames.FitPortableSegment(DocumentFileNames.Segment(name, "Материал"));
            string folder = baseFolder;
            for (int n = 2; !folders.Add(folder); n++)
                folder = DocumentFileNames.FitPortableSegment($"{n} - {baseFolder}");
            foreach (var document in Catalog.AllDocumentsOf(material))
                result.Add(new(document.Id, "Материалы", name, MaterialFileName(document, name),
                    DocumentFileNames.Join(card?.Name, card?.Brand ?? material.LocalBrand, card?.Manufacturer ?? material.LocalManufacturer,
                        document.Kind, document.Number, document.DateText, document.Issuer, document.Note),
                    ["Материалы", folder], document.FilePath, document.FileHash)
                {
                    Context = MaterialFileContext(material.Id), MaterialId = material.Id, Type = document.Kind,
                    Title = MaterialDocumentTitle(document, name), Number = document.Number, Date = document.DateText,
                    Organization = DocumentFileNames.Join(document.Issuer, card?.Manufacturer ?? material.LocalManufacturer),
                    AppliesToObject = material.Uses(document)
                });
        }
        foreach (var document in Catalog.SupportingDocuments)
        {
            string category = document.Kind switch
            {
                SupportingDocumentKind.ExecutiveScheme => "Исполнительные схемы",
                SupportingDocumentKind.TestReport => "Протоколы испытаний",
                _ => "Другие приложения",
            };
            result.Add(new(document.Id, category, document.Title, FileName(document),
                DocumentFileNames.Join(document.TypeText, document.Number, document.Date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), document.Issuer),
                [category], document.FilePath, document.FileHash)
            {
                Context = "supporting", Type = document.TypeText, Title = document.Title, Number = document.Number,
                Date = document.Date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "", Organization = document.Issuer
            });
        }
        foreach (var document in Catalog.DesignDocuments)
            result.Add(new(document.Id, "Рабочая документация", document.DisplayText, FileName(document),
                DocumentFileNames.Join(document.Code, document.Section, document.Revision, document.Sheets, document.IssueDate, document.OrganizationText),
                ["Рабочая документация"], document.FilePath, document.FileHash)
            {
                Context = "design", Type = "Рабочая документация", Title = document.DisplayText,
                Number = document.Code, Date = document.IssueDate, Organization = document.OrganizationText,
                AppliesToObject = !document.IsSuperseded
            });
        return result;
    }

    public DocumentFileStatus Inspect(ObjectDocumentFile document, CancellationToken cancellationToken = default) =>
        DocumentFileStatus.Inspect(Files, ObjectFolder, document.RelativePath, document.ExpectedHash, cancellationToken);

    public string Export(ObjectDocumentFile document, string folder, bool hierarchy = false)
    {
        string target = hierarchy ? StoragePath.Require(Path.GetFullPath(folder), Path.Combine(document.Folders.ToArray())) : folder;
        return Export(Inspect(document), target, document.Name, fitMaterialPath: document.MaterialId is not null);
    }

    public string Export(MaterialDocument document, string folder, bool objectContext = false) =>
        Export(Inspect(document), folder, objectContext && _currentObjectMaterial is { } owner
            ? MaterialFileName(document, Catalog.ObjectNameOf(owner)) : FileName(document), fitMaterialPath: true);

    public string Export(DesignDocument document, string folder) => Export(Inspect(document), folder, FileName(document));

    public string Export(SupportingDocument document, string folder) => Export(Inspect(document), folder, FileName(document));

    private string Export(DocumentFileStatus source, string folder, string name, bool fitMaterialPath = false)
    {
        string full = CheckExportFolder(folder);
        if (source.State != DocumentFileState.Verified) throw new IOException("Файл недоступен для экспорта: " + source.Text);
        int? limit = fitMaterialPath ? DocumentExport.MaterialPathLimit - full.Length - 1 : null;
        if (limit < DocumentExport.TemporaryFileNameLength) throw new PathTooLongException("Выберите более короткий путь выгрузки.");
        return DocumentExport.Copy(Files ?? throw new InvalidOperationException("Хранилище недоступно"), source, full, name,
            CancellationToken.None, limit);
    }
}
