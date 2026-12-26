using DocSet.Domain.Library;

namespace DocSet.Application.Objects;

public interface IVersionedDocumentFiles : IDocumentFiles
{
    FileVersion Register(string root, string context, Guid documentId, StoredFile file, string originalName, bool bind = true);
    void Replicate(string root, string context, Guid documentId, StoredFile file, FileVersion version) =>
        throw new NotSupportedException("Хранилище не поддерживает перенос идентификаторов версий.");
    FileInventory Inventory(string root);
    void BindVersion(string root, string context, Guid documentId, Guid? versionId);
    Guid? SavedMaterialVersion(string root, string context, Guid documentId) => null;
    IReadOnlyList<PhysicalFile> InspectManagedFiles(string root);

    IReadOnlyList<PhysicalFile> InspectManagedFiles(string root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InspectManagedFiles(root);
    }
}

public sealed record PhysicalFile(string RelativePath, long Length, string? Hash, string? Error)
{
    public bool DirectoryIssue { get; init; }
    public Guid? CopyOperationId { get; init; }
}
