using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Objects;

public enum MaterialFolderScope { Object, Library }

public sealed record MaterialFolderStore(string Root, Guid OwnerId, MaterialFolderScope Scope);

public sealed record MaterialFolderDocument(Guid Id, string Kind, string Number, string? SourcePath, string? Sha256);
public sealed record MaterialVersionEdit(string Context, Guid DocumentId, Guid? VersionId);

public sealed record MaterialFolderMaterial(Guid Id, string Context, string Name, string Manufacturer, string Model,
    IReadOnlyList<MaterialFolderDocument> Documents);

public static class MaterialFolderSource
{
    public static IReadOnlyList<MaterialFolderMaterial> FromObject(ObjectCatalog catalog) =>
        catalog.ObjectMaterials.Select(FromObjectMaterial).ToArray();

    public static MaterialFolderMaterial FromObjectMaterial(ObjectMaterial material)
    {
        var snapshot = material.CardSnapshot;
        var documents = (snapshot?.Documents ?? []).Concat(material.Documents).Where(material.Uses);
        return new MaterialFolderMaterial(material.Id, "material:" + material.Id,
            First(material.DisplayName, snapshot?.Name), First(material.LocalManufacturer, snapshot?.Manufacturer),
            First(material.LocalBrand, snapshot?.Brand), Documents(documents));
    }

    public static IReadOnlyList<MaterialFolderMaterial> FromLibrary(LibrarySnapshot snapshot) => snapshot.Materials.Select(material =>
        FromLibraryCard(material)).ToArray();

    public static MaterialFolderMaterial FromLibraryCard(Material material) => new(material.Id, "card:" + material.Id,
        material.Name, material.Manufacturer, material.Brand, Documents(material.Documents));

    private static MaterialFolderDocument[] Documents(IEnumerable<MaterialDocument> documents) => documents.Select(document =>
        new MaterialFolderDocument(document.Id, document.Kind, document.Number, document.FilePath, document.FileHash)).ToArray();

    private static string First(string local, string? snapshot) => string.IsNullOrWhiteSpace(local) ? snapshot ?? "" : local;
}

public sealed record MaterialFolderRow(Guid MaterialId, Guid? DocumentId, string RelativePath, string SuggestedName,
    string? CustomName, long Bytes, string State, Guid? VersionId = null);

public sealed record MaterialFolderReport(bool Enabled, IReadOnlyList<MaterialFolderRow> Rows, IReadOnlyList<string> Issues)
{
    public long StagingBytes { get; init; }

    public MaterialFolderRow? Folder(Guid materialId) => Rows.FirstOrDefault(row =>
        row.MaterialId == materialId && row.DocumentId is null && row.RelativePath.Length != 0);
}

public sealed record MaterialFolderActivation(Guid MaterialId, string Fingerprint, MaterialFolderReport Plan, long BytesToCopy);

public enum MaterialFolderAccessState
{
    Ready, SaveRequired, NotConnected, Disabled, Missing, Pending, Conflict, SourceUnavailable, Excluded, Unavailable
}

public sealed record MaterialFolderAccess(MaterialFolderAccessState State, string? Path = null, bool HasMissingCopies = false);

public interface IMaterialFolders
{
    void Initialize(MaterialFolderStore store);
    IReadOnlyList<string> Synchronize(MaterialFolderStore store);
    MaterialFolderReport Inspect(MaterialFolderStore store, CancellationToken cancellationToken = default);
    MaterialFolderReport Refresh(MaterialFolderStore store, bool repairMissing = false, CancellationToken cancellationToken = default);
    MaterialFolderActivation PreviewActivation(MaterialFolderStore store, Guid materialId, IReadOnlyList<MaterialFolderMaterial> saved);
    MaterialFolderReport Activate(MaterialFolderStore store, MaterialFolderActivation plan, IReadOnlyList<MaterialFolderMaterial> saved);
    string PreviewName(MaterialFolderStore store, Guid materialId, Guid? documentId, string? name);
    MaterialFolderReport SetName(MaterialFolderStore store, Guid materialId, Guid? documentId, string? name,
        string? expectedPath = null, string? restoreComponent = null);
    MaterialFolderReport SetEnabled(MaterialFolderStore store, bool enabled, bool removeCopies = false);
    MaterialFolderAccess Locate(MaterialFolderStore store, Guid materialId, Guid? documentId = null);
    IReadOnlyList<string> Repair(MaterialFolderStore store, Guid materialId, CancellationToken cancellationToken = default);
}
