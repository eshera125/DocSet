using DocSet.Application.Objects;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record MaterialExportDocument(string Name, string RelativePath, string? Sha256);
public sealed record MaterialExportItem(string Name, string? Root, IReadOnlyList<MaterialExportDocument> Documents);
public sealed record MaterialExportIssue(string Material, string Document, string Reason);
public sealed record MaterialExportResult(string Destination, int Folders, int Files, IReadOnlyList<MaterialExportIssue> Issues);

public sealed partial class ObjectData
{
    public IReadOnlyList<MaterialExportItem> PlanMaterialExport(bool library, IEnumerable<Guid> selectedIds)
    {
        var result = new List<MaterialExportItem>();
        foreach (var id in selectedIds.Distinct())
        {
            if (library && Catalog.Material(id) is { } card) Add(card.Name, LibraryFolder, card.Documents);
            if (!library && Catalog.ObjectMaterial(id) is { } material)
                Add(Catalog.ObjectNameOf(material), ObjectFolder,
                    (material.CardSnapshot?.Documents ?? []).Concat(material.Documents).Where(material.Uses));
        }
        return result;

        void Add(string name, string? root, IEnumerable<MaterialDocument> documents) =>
            result.Add(new(name, root, documents.Where(document => !string.IsNullOrWhiteSpace(document.FilePath))
                .Select(document => new MaterialExportDocument(MaterialFileName(document, name), document.FilePath!, document.FileHash))
                .ToArray()));
    }

    public MaterialExportResult ExportMaterials(IReadOnlyList<MaterialExportItem> plan, string destination,
        CancellationToken token = default, IProgress<DocumentExportProgress>? progress = null)
    {
        var files = Files ?? throw new InvalidOperationException("Хранилище недоступно.");
        string parent = CheckExportFolder(destination);
        using var held = files.HoldDirectory(parent, create: true);
        CheckExportFolder(parent);
        var existing = Directory.EnumerateFileSystemEntries(parent).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issues = new List<MaterialExportIssue>();
        int folders = 0, copied = 0, done = 0;
        int total = plan.Sum(item => item.Documents.Count);
        foreach (var material in plan)
        {
            token.ThrowIfCancellationRequested();
            string staging = StoragePath.Require(parent, ".docset-export-" + Guid.NewGuid().ToString("N"));
            int folderLimit = DocumentExport.MaterialPathLimit - parent.Length - 1 -
                (material.Documents.Count == 0 ? 0 : DocumentExport.TemporaryFileNameLength + 1);
            if (staging.Length > DocumentExport.MaterialPathLimit || folderLimit < 16)
                throw new PathTooLongException("Выберите более короткий путь выгрузки.");
            Directory.CreateDirectory(staging);
            int materialCopies = 0;
            try
            {
                string name = DocumentFileNames.Segment(material.Name, "Материал");
                // Reserve space for the longest possible material folder and for the temporary copy.
                int longestFolder = Math.Min(folderLimit, name.Length + 13);
                int nameLimit = DocumentExport.MaterialPathLimit - Math.Max(staging.Length, parent.Length + 1 + longestFolder) - 1;
                foreach (var document in material.Documents)
                {
                    token.ThrowIfCancellationRequested();
                    var source = DocumentFileStatus.Inspect(files, material.Root, document.RelativePath, document.Sha256, token);
                    if (source.State != DocumentFileState.Verified)
                    {
                        issues.Add(new(material.Name, document.Name, source.Text));
                    }
                    else
                    {
                        try
                        {
                            if (nameLimit < DocumentExport.TemporaryFileNameLength)
                                throw new PathTooLongException("Выберите более короткий путь выгрузки.");
                            DocumentExport.Copy(files, source, staging, document.Name, token, nameLimit);
                            materialCopies++;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            issues.Add(new(material.Name, document.Name, error.Message));
                        }
                    }
                    progress?.Report(new(++done, total));
                }
                for (int i = 1; ; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string candidate = DocumentFileNames.FitSegment(name, i == 1 ? "" : $" ({i})", folderLimit);
                    if (!existing.Add(candidate)) continue;
                    string target = StoragePath.Require(parent, candidate);
                    try { Directory.Move(staging, target); break; }
                    catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
                }
                folders++;
                copied += materialCopies;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    if (StoragePath.HasLink(staging)) throw new IOException("Временный каталог выгрузки был изменён.");
                    Directory.Delete(staging, recursive: true);
                }
            }
        }
        return new(parent, folders, copied, issues);
    }
}
