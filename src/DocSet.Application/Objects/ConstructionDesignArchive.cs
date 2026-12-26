using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Objects;

public sealed record DesignArchiveSnapshot(Guid Revision, IReadOnlyList<DesignDocument> Documents);

public interface IConstructionDesignArchive
{
    Guid ConstructionSiteId { get; }
    string Folder { get; }
    DesignArchiveSnapshot Load();
    DesignArchiveSnapshot Save(Guid expectedRevision, IReadOnlyList<DesignDocument> documents);
}

/// <summary>Редактируемый архив РД и подготовка автономных снимков рабочих актов.</summary>
public sealed partial class ConstructionDesignSession
{
    private readonly IConstructionDesignArchive _archive;
    private readonly IVersionedDocumentFiles _files;
    private ObjectCatalog _catalog;
    private Guid _revision;
    private string _saved;
    private HashSet<Guid> _published;

    internal ConstructionDesignSession(IConstructionDesignArchive archive, IVersionedDocumentFiles files, ObjectCatalog catalog)
    {
        _archive = archive;
        _files = files;
        _catalog = catalog;
        var snapshot = archive.Load();
        _revision = snapshot.Revision;
        _saved = SnapshotJson.Write(snapshot.Documents);
        _published = snapshot.Documents.Select(doc => doc.Id).ToHashSet();
        SetDocuments(snapshot.Documents);
    }

    public Guid SiteId => _archive.ConstructionSiteId;
    internal Guid PublishedRevision => _revision;
    public string Folder => _archive.Folder;
    public IReadOnlyList<DesignDocument> Documents => _catalog.DesignChoices;
    public bool IsPublished(Guid id) => _published.Contains(id);

    internal void SetDocuments(IReadOnlyList<DesignDocument> documents) => _catalog.SetConstructionDesign(documents);

    internal void RestoreWorkingSet(ObjectCatalog catalog, IReadOnlyList<DesignDocument> documents)
    {
        _catalog = catalog;
        SetDocuments(documents);
    }

    internal StoredFile Attach(Guid revisionId, string path)
    {
        var file = _files.Import(path, Folder);
        var version = _files.Register(Folder, "design", revisionId, file, Path.GetFileName(path), bind: false);
        return file with { VersionId = version.Id };
    }

    internal ObjectChanges Save(ObjectChanges changes, string objectFolder)
    {
        var documents = Documents;
        var known = _catalog.DesignDocuments.Select(document => document.Id).ToHashSet();
        var used = changes.ActUpserts.SelectMany(act => act.DesignRefs).Select(reference => reference.DesignDocumentId)
            .Distinct().Where(id => !known.Contains(id)).ToArray();
        var inventory = used.Length > 0 ? _files.Inventory(Folder) : null;
        var copies = new List<DesignDocument>(used.Length);
        foreach (var id in used)
        {
            var shared = documents.SingleOrDefault(document => document.Id == id) ??
                throw new InvalidOperationException("Выбранная редакция РД отсутствует в архиве строительства.");
            var local = shared.CopyFor(_catalog.Site.Id);
            if (shared.FilePath is not null)
            {
                var version = DesignFileVersion.Find(inventory!, shared) ??
                    throw new IOException("Версия файла РД отсутствует в архиве: " + shared.DisplayText);
                var copy = DesignFileVersion.Copy(_files, Folder, shared.FilePath, objectFolder, local.Id, version);
                local.FilePath = copy.RelativePath;
                local.FileHash = copy.Hash;
                _files.BindVersion(objectFolder, "design", local.Id, version.Id);
            }
            copies.Add(local);
        }

        Publish(documents);
        RememberOrigin(objectFolder, copies.Select(doc => doc.Id).ToArray());
        // Рабочие акты, в том числе перенесённые из другой области, читают свой снимок редакции.
        foreach (var local in copies) _catalog.AddDesignDocument(local);
        return copies.Count == 0 ? changes : changes with { Catalog = _catalog };
    }

    private void Publish(IReadOnlyList<DesignDocument> documents)
    {
        string serialized = SnapshotJson.Write(documents);
        if (serialized == _saved) return;
        var persisted = _archive.Save(_revision, documents);
        _revision = persisted.Revision;
        _saved = serialized;
        _published = documents.Select(doc => doc.Id).ToHashSet();
    }

    private const string SnapshotKind = "construction-design-origin";
    private sealed record SnapshotOrigin(Guid SiteId, Guid[] Revisions);

    private void RememberOrigin(string objectFolder, Guid[] ids)
    {
        if (ids.Length == 0 || _files is not IStorageOperations operations) return;
        var id = StableGuid.From("construction-design-origin:" + SiteId + ":" + string.Join(",", ids.Order()));
        if (operations.ReadOperations(objectFolder).Any(operation => operation.Id == id)) return;
        operations.WriteOperation(objectFolder, new(id, SnapshotKind, "Completed",
            SnapshotJson.Write(new SnapshotOrigin(SiteId, ids)), DateTimeOffset.UtcNow));
    }
}

public static class DesignFileVersion
{
    public static FileVersion? Find(FileInventory inventory, DesignDocument document)
    {
        var record = inventory.Records.SingleOrDefault(item => item.Context == "design" && item.DocumentId == document.Id);
        var bound = inventory.Links.SingleOrDefault(link => link.Context == "design" && link.DocumentId == document.Id)?.VersionId;
        var candidates = inventory.Versions.Where(version => version.FileRecordId == record?.Id &&
            string.Equals(version.Sha256, document.FileHash, StringComparison.OrdinalIgnoreCase) &&
            inventory.Locations.Any(location => location.VersionId == version.Id && SamePath(location.RelativePath, document.FilePath))).ToArray();
        if (document.AttachmentVersionId is { } id) return candidates.SingleOrDefault(version => version.Id == id);
        return candidates.SingleOrDefault(version => version.Id == bound) ?? candidates.LastOrDefault();
    }

    public static StoredFile Copy(IVersionedDocumentFiles files, string source, string relativePath, string destination,
        Guid revisionId, FileVersion version)
    {
        string input = StoragePath.Require(source, relativePath);
        var indexed = files.Inventory(destination).Locations.SingleOrDefault(item => item.VersionId == version.Id);
        if (indexed is not null)
        {
            if (!string.Equals(files.Hash(input), version.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Исходная версия РД изменилась.");
            var existing = new StoredFile(indexed.RelativePath, version.Sha256, version.Id);
            files.Replicate(destination, "design", revisionId, existing, version);
            return existing;
        }
        var stored = files.Import(input, destination);
        if (!string.Equals(stored.Hash, version.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 автономной копии РД не совпадает.");
        files.Replicate(destination, "design", revisionId, stored, version);
        return stored with { VersionId = version.Id };
    }

    private static bool SamePath(string left, string? right) =>
        string.Equals(left.Replace('\\', '/'), right?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
