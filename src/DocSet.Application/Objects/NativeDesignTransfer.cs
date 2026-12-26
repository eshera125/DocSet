using DocSet.Domain.Library;

namespace DocSet.Application.Objects;

public sealed record NativeDesignTransferPreview(
    IReadOnlyList<string> Rows, IReadOnlyList<string> Notes, IReadOnlyList<string> Errors, string Checkpoint)
{
    public bool CanPublish => Rows.Count > 0 && Errors.Count == 0;
}

public sealed partial class ConstructionDesignSession
{
    internal NativeDesignTransferPreview PreviewNativeDesign(string objectFolder)
    {
        var plan = BuildTransferPlan(objectFolder);
        return new(plan.Candidates.Select(doc => doc.DisplayText +
                (doc.Revision.Length == 0 ? "" : " · " + doc.Revision) +
                (doc.FilePath is null ? " · без PDF" : " · PDF")).ToArray(),
            plan.Notes, plan.Errors, plan.Checkpoint);
    }

    internal int TransferNativeDesign(string objectFolder, NativeDesignTransferPreview preview)
    {
        if (!preview.CanPublish)
            throw new InvalidOperationException("Подготовьте предварительный просмотр РД без ошибок.");
        using var mutation = (_files as IStorageCleanup)?.HoldMutations(objectFolder);
        var plan = BuildTransferPlan(objectFolder);
        if (plan.Errors.Count != 0 || plan.Checkpoint != preview.Checkpoint)
            throw new InvalidOperationException("Исходная РД или архив изменились. Повторите предварительный просмотр. " + string.Join(" ", plan.Errors));

        var archiveDocuments = Documents.ToList();
        foreach (var document in plan.Candidates)
        {
            var target = document.CopyFor(SiteId);
            target.ProjectId = plan.Projects[document.Id];
            foreach (var retained in plan.Versions.Where(item => item.RevisionId == document.Id))
            {
                var copy = DesignFileVersion.Copy(_files, objectFolder, retained.RelativePath, Folder, document.Id, retained.Version);
                if (retained.Version.Id != plan.CurrentVersions.GetValueOrDefault(document.Id)) continue;
                Assign(target, copy);
            }
            if (target.FilePath is not null && target.AttachmentVersionId is null)
            {
                var source = plan.Sources[document.Id];
                var copy = Attach(document.Id, source.Path!);
                if (copy.Hash != source.Hash)
                    throw new IOException("Файл РД изменился после предварительного просмотра: " + document.DisplayText);
                Assign(target, copy);
            }
            archiveDocuments.Add(target);
        }

        // Запись о происхождении защищает снимки и при переносе всей папки на другую машину.
        RememberOrigin(objectFolder, plan.Candidates.Select(doc => doc.Id).ToArray());
        Publish(archiveDocuments);
        SetDocuments(archiveDocuments);
        return plan.Candidates.Count;

        static void Assign(DesignDocument document, StoredFile file) =>
            (document.FilePath, document.FileHash, document.AttachmentVersionId) = (file.RelativePath, file.Hash, file.VersionId);
    }

    private TransferPlan BuildTransferPlan(string objectFolder)
    {
        var errors = new List<string>();
        if (SnapshotJson.Write(Documents) != _saved)
            errors.Add("Сохраните текущие изменения архива РД.");
        var archive = _archive.Load();
        if (archive.Revision != _revision)
            errors.Add("Архив изменился. Переоткройте рабочий объект.");
        var origins = (_files as IStorageOperations)?.ReadOperations(objectFolder)
            .Where(op => op.Kind == SnapshotKind && op.State == "Completed")
            .Select(op => SnapshotJson.Read<SnapshotOrigin>(op.Payload))
            .SelectMany(origin => origin.Revisions.Select(id => (id, origin.SiteId))).ToLookup(item => item.id, item => item.SiteId);
        var current = Documents.ToDictionary(doc => doc.Id);
        var notes = new List<string>();
        var candidates = new List<DesignDocument>();
        foreach (var local in _catalog.DesignDocuments)
        {
            if (origins?[local.Id].Any(site => site != SiteId) == true)
            {
                notes.Add(local.DisplayText + " — снимок другого строительства, доступен в исходных актах.");
                continue;
            }
            if (current.TryGetValue(local.Id, out var known))
            {
                if (origins?[local.Id].Contains(SiteId) != true && !SameRevision(local, known))
                    errors.Add(local.DisplayText + " — этот ID уже занят другой редакцией в архиве.");
                else
                    notes.Add(local.DisplayText + " — редакция уже подключена.");
                continue;
            }
            if (local.Code.Length > 0 && Documents.Concat(candidates).Any(doc => string.Equals(doc.Code, local.Code, StringComparison.OrdinalIgnoreCase)))
                notes.Add(local.DisplayText + " — шифр уже встречается в архиве. Записи имеют разные ID и будут сохранены отдельно.");
            if (local.FilePath is { } file && Documents.Concat(candidates).Any(doc => doc.FilePath is { } path &&
                string.Equals(Path.GetFileName(path), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase) && doc.FileHash != local.FileHash))
                notes.Add(local.DisplayText + " — встречается PDF с тем же именем и другим SHA-256. Обе версии сохранятся.");
            candidates.Add(local);
        }

        var projects = ResolveProjects(candidates, current, errors);
        var sources = new Dictionary<Guid, DocumentFileStatus>();
        var currentVersions = new Dictionary<Guid, Guid>();
        var retained = new List<RetainedDesignVersion>();
        var inventory = _files.Inventory(objectFolder);
        foreach (var document in candidates)
        {
            if (document.FilePath is not null)
            {
                var status = DocumentFileStatus.Inspect(_files, objectFolder, document.FilePath, document.FileHash);
                if (!status.Available) errors.Add(document.DisplayText + " — " + status.Text);
                sources.Add(document.Id, status);
                var bound = DesignFileVersion.Find(inventory, document);
                if (bound is not null) currentVersions.Add(document.Id, bound.Id);
            }
            var record = inventory.Records.SingleOrDefault(item => item.Context == "design" && item.DocumentId == document.Id);
            if (record is null) continue;
            foreach (var version in inventory.Versions.Where(version => version.FileRecordId == record.Id))
            {
                var location = inventory.Locations.SingleOrDefault(item => item.VersionId == version.Id);
                var status = DocumentFileStatus.Inspect(_files, objectFolder, location?.RelativePath, version.Sha256);
                if (!status.Available || status.Length != version.Length)
                    errors.Add(document.DisplayText + " — версия " + version.OriginalName + ": " + status.Text);
                else
                    retained.Add(new(document.Id, location!.RelativePath, version));
            }
        }
        var checkpoint = SnapshotJson.Write(new { archive.Revision, candidates, sources, retained });
        return new(candidates, projects, sources, currentVersions, retained, notes, errors, checkpoint);
    }

    private static Dictionary<Guid, Guid> ResolveProjects(List<DesignDocument> candidates,
        IReadOnlyDictionary<Guid, DesignDocument> current, List<string> errors)
    {
        var byId = candidates.ToDictionary(doc => doc.Id);
        var projects = new Dictionary<Guid, Guid>();
        var predecessors = new HashSet<Guid>();
        foreach (var document in candidates)
        {
            if (document.SupersededById is not { } next) continue;
            if ((!byId.ContainsKey(next) && !current.ContainsKey(next)) || !predecessors.Add(next) ||
                current.Values.Any(doc => doc.SupersededById == next))
                errors.Add(document.DisplayText + " — в цепочке редакций отсутствует преемник или есть конфликт.");
        }
        foreach (var root in candidates.Where(doc => !predecessors.Contains(doc.Id)))
        {
            var chain = new List<Guid>();
            var item = root;
            Guid project = Guid.NewGuid();
            while (!chain.Contains(item.Id))
            {
                chain.Add(item.Id);
                if (item.SupersededById is not { } next) break;
                if (current.TryGetValue(next, out var archived)) { project = archived.ProjectId!.Value; break; }
                if (!byId.TryGetValue(next, out var successor)) break;
                item = successor;
            }
            foreach (var id in chain) projects.TryAdd(id, project);
        }
        if (projects.Count != candidates.Count) errors.Add("Обнаружен цикл в редакциях исходного объекта.");
        return projects;
    }

    private static bool SameRevision(DesignDocument local, DesignDocument archived) =>
        local.Code == archived.Code && local.Section == archived.Section && local.Revision == archived.Revision &&
        local.Sheets == archived.Sheets && local.IssueDate == archived.IssueDate && local.OrganizationText == archived.OrganizationText &&
        local.Note == archived.Note && local.FileHash == archived.FileHash && local.SupersededById == archived.SupersededById;

    private sealed record RetainedDesignVersion(Guid RevisionId, string RelativePath, FileVersion Version);
    private sealed record TransferPlan(List<DesignDocument> Candidates, Dictionary<Guid, Guid> Projects,
        Dictionary<Guid, DocumentFileStatus> Sources, Dictionary<Guid, Guid> CurrentVersions, List<RetainedDesignVersion> Versions,
        List<string> Notes, List<string> Errors, string Checkpoint);
}
