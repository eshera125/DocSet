using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;

namespace DocSet.Infrastructure.Workspace;

internal sealed class FileSystemConstructionDesignArchive(Guid siteId, string folder, FileSystemDocumentFiles files) : IConstructionDesignArchive
{
    private const string CatalogName = "design.json";

    public Guid ConstructionSiteId => siteId;
    public string Folder => folder;

    public DesignArchiveSnapshot Load()
    {
        if (Directory.Exists(Folder)) files.RecoverCopies(Folder);
        return Read();
    }

    public DesignArchiveSnapshot Save(Guid expectedRevision, IReadOnlyList<DesignDocument> documents)
    {
        using var mutation = StorageMutation.Enter(Folder, create: true);
        var current = Read();
        if (current.Revision != expectedRevision)
            throw new InvalidOperationException("Архив РД изменился после открытия. Переоткройте рабочий объект перед повторным редактированием РД.");
        if (current.Documents.Select(doc => doc.Id).Except(documents.Select(doc => doc.Id)).Any())
            throw new InvalidOperationException("Сохранённые редакции остаются в архиве РД.");
        var next = new DesignArchiveSnapshot(Guid.NewGuid(), documents);
        Validate(next);
        var previous = current.Documents.ToDictionary(doc => doc.Id);
        var changedFiles = documents.Where(doc => doc.FilePath is not null &&
            (!previous.TryGetValue(doc.Id, out var old) ||
                (old.AttachmentVersionId, old.FilePath, old.FileHash) != (doc.AttachmentVersionId, doc.FilePath, doc.FileHash))).ToList();
        var inventory = changedFiles.Count == 0 ? null : files.Inventory(Folder);
        foreach (var document in changedFiles)
        {
            var version = DesignFileVersion.Find(inventory!, document);
            if (version is null || files.Hash(StoragePath.Require(Folder, document.FilePath!)) != version.Sha256)
                throw new IOException("Проверка файла архива РД не прошла: " + document.DisplayText);
        }
        ConstructionDirectory.Write(StoragePath.Require(Folder, CatalogName), next);
        return next;
    }

    internal DesignArchiveSnapshot Read()
    {
        try
        {
            using var stream = new FileStream(StoragePath.Require(Folder, CatalogName), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<DesignArchiveSnapshot>(stream)
                ?? throw new InvalidDataException("Архив РД пуст.");
            Validate(snapshot);
            return snapshot;
        }
        catch (FileNotFoundException) { return new(Guid.Empty, []); }
        catch (DirectoryNotFoundException) { return new(Guid.Empty, []); }
        catch (System.Text.Json.JsonException e) { throw new InvalidDataException("Каталог архива РД повреждён.", e); }
    }

    private void Validate(DesignArchiveSnapshot snapshot)
    {
        if (snapshot.Revision == Guid.Empty || snapshot.Documents is null || snapshot.Documents.Any(doc => doc is null) ||
            snapshot.Documents.GroupBy(doc => doc.Id).Any(group => group.Count() != 1) ||
            snapshot.Documents.Any(doc => doc.Id == Guid.Empty || doc.ObjectId != siteId ||
                doc.ProjectId is null || doc.ProjectId == Guid.Empty ||
                (doc.FilePath is null ? doc.AttachmentVersionId is not null || doc.FileHash is not null :
                    doc.AttachmentVersionId is null || doc.FileHash is not { Length: 64 } || StoragePath.Resolve(Folder, doc.FilePath) is null)))
            throw new InvalidDataException("Нарушена целостность каталога архива РД.");
        var byId = snapshot.Documents.ToDictionary(doc => doc.Id);
        var predecessors = new HashSet<Guid>();
        foreach (var doc in snapshot.Documents)
        {
            if (doc.SupersededById is not { } next) continue;
            if (next == doc.Id || !byId.TryGetValue(next, out var successor) || successor.ProjectId != doc.ProjectId || !predecessors.Add(next))
                throw new InvalidDataException("В архиве РД нарушена цепочка редакций.");
        }
        var visited = new HashSet<Guid>();
        foreach (var doc in snapshot.Documents.Where(doc => !predecessors.Contains(doc.Id)))
        {
            var item = doc;
            while (visited.Add(item.Id) && item.SupersededById is { } next)
                item = byId[next];
        }
        if (visited.Count != byId.Count)
            throw new InvalidDataException("Цепочка редакций архива РД замкнута.");
    }
}
