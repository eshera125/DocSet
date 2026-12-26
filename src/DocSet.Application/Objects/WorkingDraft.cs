using DocSet.Domain.Acts;
using DocSet.Domain.Library;

namespace DocSet.Application.Objects;

public sealed record DraftRevision(Guid ObjectId, Guid LibraryStoreId, long ObjectRevision, long LibraryRevision,
    Guid? ConstructionSiteId, Guid? DesignRevision);

public sealed record DraftInput(string Section, Guid RowId, string Field, string Text, bool IsActive = false);

public sealed record ConfirmedDraftOperation(
    Guid OperationId,
    string CommandName,
    string ActionCode,
    Guid ActId,
    int BaseRevision,
    long ObjectRevision,
    string ConfirmationFingerprint,
    Guid? LifecycleRecordId,
    DateTimeOffset ConfirmedAt);

public sealed record DraftContent(CatalogState Catalog, Act[] Acts, LibraryChanges Library,
    IReadOnlyList<MaterialVersionEdit> MaterialVersions, DesignDocument[]? ArchiveDesign, DraftInput[] Inputs)
{
    public IReadOnlyList<ConfirmedDraftOperation> ConfirmedOperations { get; init; } = [];
}

public enum DraftStoreScope { Object, Library, DesignArchive }

public sealed record DraftFile(DraftStoreScope Scope, string Path, string Sha256, Guid? VersionId = null);

public sealed record WorkingDraft(DraftRevision Revision, DraftContent Content, DraftFile[] Files);

public sealed record DraftEntry(Guid Id, string Stamp, DateTimeOffset WrittenAt, WorkingDraft? Draft, string? Diagnostic)
{
    public Guid? ProposedSaveId { get; init; }
}

public interface IWorkingDraftStore
{
    IReadOnlyList<DraftEntry> Read(string root);
    DraftEntry Write(string root, Guid id, WorkingDraft draft, DateTimeOffset time);
    bool Remove(string root, DraftEntry entry);
    void LinkSave(string root, DraftEntry entry, Guid operationId);
}

public static class DraftDependencies
{
    public static DraftFile[] Collect(DraftContent content, Func<DraftStoreScope, string> root, IDocumentFiles files)
    {
        var paths = new List<(DraftStoreScope Scope, IAttachedFile File)>();
        var objectCatalog = content.Catalog.ToCatalog();
        paths.AddRange(objectCatalog.ObjectMaterials.SelectMany(material =>
            material.Documents.Concat(material.CardSnapshot?.Documents ?? []))
            .Select(doc => (DraftStoreScope.Object, (IAttachedFile)doc)));
        paths.AddRange(objectCatalog.SupportingDocuments.Cast<IAttachedFile>().Concat(objectCatalog.DesignDocuments)
            .Select(doc => (DraftStoreScope.Object, doc)));
        paths.AddRange(content.Library.Materials.SelectMany(material => material.Documents)
            .Select(doc => (DraftStoreScope.Library, (IAttachedFile)doc)));
        paths.AddRange((content.ArchiveDesign ?? []).Select(doc => (DraftStoreScope.DesignArchive, (IAttachedFile)doc)));

        var result = new HashSet<DraftFile>();
        foreach (var (scope, file) in paths)
        {
            if (string.IsNullOrEmpty(file.FilePath)) continue;
            string fullPath = files.Resolve(root(scope), file.FilePath)
                ?? throw new IOException("Недопустимый путь файла черновика: " + file.FilePath);
            var hash = file.FileHash is { Length: > 0 } expected ? expected : files.Hash(fullPath);
            result.Add(new(scope, file.FilePath, hash, (file as DesignDocument)?.AttachmentVersionId));
        }

        AddVersions(DraftStoreScope.Object, content.MaterialVersions);
        AddVersions(DraftStoreScope.Library, content.Library.MaterialVersions ?? []);
        Verify(result, root, files);
        return result.OrderBy(file => file.Scope).ThenBy(file => file.Path, StringComparer.Ordinal)
            .ThenBy(file => file.VersionId).ToArray();

        void AddVersions(DraftStoreScope scope, IReadOnlyList<MaterialVersionEdit> edits)
        {
            if (edits.All(edit => edit.VersionId is null)) return;
            var inventory = (files as IVersionedDocumentFiles)?.Inventory(root(scope))
                ?? throw new IOException("Индекс файловых версий черновика недоступен.");
            foreach (var edit in edits.Where(edit => edit.VersionId is not null))
            {
                var version = inventory.Versions.SingleOrDefault(value => value.Id == edit.VersionId);
                var record = inventory.Records.SingleOrDefault(value => value.Id == version?.FileRecordId);
                var location = inventory.Locations.SingleOrDefault(value => value.VersionId == edit.VersionId);
                if (version is null || record?.DocumentId != edit.DocumentId || record.Context != edit.Context || location is null)
                    throw new InvalidDataException("Файловая привязка черновика не найдена: " + edit.VersionId);
                result.Add(new(scope, location.RelativePath, version.Sha256, version.Id));
            }
        }
    }

    public static void Verify(IEnumerable<DraftFile> dependencies, Func<DraftStoreScope, string> root, IDocumentFiles files)
    {
        foreach (var store in dependencies.GroupBy(file => file.Scope))
        {
            string folder = root(store.Key);
            var inventory = store.Any(file => file.VersionId is not null) ? (files as IVersionedDocumentFiles)?.Inventory(folder) : null;
            foreach (var group in store.GroupBy(file => file.Path))
            {
                string path = files.Resolve(folder, group.Key)
                    ?? throw new IOException("Недопустимый путь файла черновика: " + group.Key);
                string hash = files.Hash(path);
                if (group.Any(file => !string.Equals(file.Sha256, hash, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Файл черновика повреждён: " + group.Key);
                foreach (var file in group)
                    if (file.VersionId is { } id && (inventory is null ||
                        !inventory.Locations.Any(location => location.VersionId == id && FileDependencies.Key(location.RelativePath) == FileDependencies.Key(file.Path)) ||
                        !inventory.Versions.Any(version => version.Id == id && string.Equals(version.Sha256, hash, StringComparison.OrdinalIgnoreCase))))
                        throw new InvalidDataException("Версия файла черновика не подтверждена: " + file.Path);
            }
        }
    }
}
