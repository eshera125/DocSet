using DocSet.Application.Generation;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Objects;

public sealed record FileDependency(string RelativePath, string Kind, Guid OwnerId, Guid? VersionId = null);
public sealed record FileRemovalCandidate(PhysicalFile File, IReadOnlyList<FileDependency> Dependencies, bool SafeToRemove, string Reason)
{
    public bool UnknownOrigin { get; init; }
    public bool Damaged { get; init; }
}

public sealed record StorageStatistics(long Bytes, int PhysicalCopies, int Documents, int Records, int Versions, int Locations,
    int CurrentCopies, int HistoricalVersions, int Damaged, int Missing, int Unknown, int PendingOperations, int PendingFiles);

public sealed record FileDependencyReport(IReadOnlyList<FileRemovalCandidate> Files, IReadOnlyList<FileDependency> Dependencies,
    bool Complete, IReadOnlyList<string> Blockers)
{
    public long PotentiallyReclaimableBytes => Files.Where(f => f.SafeToRemove).Sum(f => f.File.Length);
    public StorageStatistics? Statistics { get; init; }
}

/// <summary>Read-only inventory. Unknown provenance or incomplete evidence always blocks deletion.</summary>
public static class FileDependencies
{
    public static FileDependencyReport Inspect(ObjectSession session, CancellationToken cancellationToken = default)
    {
        if (session.Files is not IVersionedDocumentFiles files || session.Files is not IStorageOperations operations)
            return new([], [], false, ["Хранилище не поддерживает инвентаризацию"]);
        string root = session.Location.Folder;
        var dependencies = new List<FileDependency>();
        var blockers = new List<string>();
        var inventory = files.Inventory(root);
        var physical = files.InspectManagedFiles(root, cancellationToken);
        var journal = operations.ReadOperations(root);
        var byPath = physical.ToDictionary(p => Key(p.RelativePath));
        var locations = inventory.Locations.ToDictionary(l => l.VersionId);
        var bindings = inventory.Links.Select(link => link.VersionId).ToHashSet();
        var currentPaths = new HashSet<string>();
        var damagedPaths = new HashSet<string>();
        var missingPaths = new HashSet<string>();
        var resolved = new Dictionary<string, bool>(StringComparer.Ordinal);
        int pendingOperations = 0;
        var pendingFiles = new HashSet<string>();
        void PendingFile(string relative)
        {
            try
            {
                if (files.Resolve(root, relative) is { } path && !File.GetAttributes(path).HasFlag(FileAttributes.Directory))
                    pendingFiles.Add(Key(relative));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                blockers.Add(relative + " — " + error.Message);
            }
        }
        void Add(string? path, string kind, Guid owner, Guid? version = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            cancellationToken.ThrowIfCancellationRequested();
            if (!resolved.ContainsKey(path))
            {
                bool safe = false;
                try
                {
                    string? full = files.Resolve(root, path);
                    safe = full is not null;
                    if (!safe) blockers.Add("Небезопасная зависимость: " + path);
                    else if (!byPath.ContainsKey(Key(path)))
                    {
                        try
                        {
                            File.GetAttributes(full!);
                            blockers.Add("Физический адрес зависимости не подтверждён инвентаризацией: " + path);
                        }
                        catch (FileNotFoundException) { }
                        catch (DirectoryNotFoundException) { }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    blockers.Add(path + " — " + error.Message);
                }
                resolved.Add(path, safe);
            }
            dependencies.Add(new(path, kind, owner, version));
        }

        void Observe(string? path, string? expected)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var key = Key(path);
            currentPaths.Add(key);
            if (!byPath.TryGetValue(key, out var actual))
            {
                if (resolved.GetValueOrDefault(path)) missingPaths.Add(key);
            }
            else if (actual.Hash is { } hash && expected is { Length: > 0 } && !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                damagedPaths.Add(key);
        }

        void Catalog(ObjectCatalog catalog, string kind, bool active = false)
        {
            void Attachment(IAttachedFile doc, string type, Guid owner)
            {
                Add(doc.FilePath, kind + ":" + type, owner);
                if (active) Observe(doc.FilePath, doc.FileHash);
            }
            foreach (var material in catalog.ObjectMaterials)
                foreach (var doc in catalog.AllDocumentsOf(material)) Attachment(doc, "material", material.Id);
            foreach (var doc in catalog.SupportingDocuments) Attachment(doc, "supporting", doc.Id);
            foreach (var doc in catalog.DesignDocuments) Attachment(doc, "design", doc.Id);
        }

        void ActFiles(Act act, ObjectCatalog catalog, string kind)
        {
            foreach (var material in act.Materials)
                foreach (var doc in catalog.Resolve(material)?.Documents ?? []) Add(doc.FilePath, kind, act.Id);
            foreach (var doc in act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>()) Add(doc.FilePath, kind, act.Id);
            foreach (var doc in act.DesignRefs.Select(r => catalog.DesignDocument(r.DesignDocumentId)).OfType<DesignDocument>()) Add(doc.FilePath, kind, act.Id);
        }

        var current = session.Repository.LoadCatalog();
        Catalog(current, "object", active: true);
        foreach (var entry in session.ReadDrafts())
        {
            if (entry.Draft is not { } draft)
                blockers.Add(entry.Diagnostic ?? "Не удалось прочитать зависимости черновика.");
            else
                foreach (var file in draft.Files.Where(file => file.Scope == DraftStoreScope.Object))
                    Add(file.Path, "draft", entry.Id, file.VersionId);
        }
        foreach (var act in session.Repository.LoadActs())
        {
            ActFiles(act, current, "act");
            foreach (var artifact in session.Repository.LoadGeneratedArtifacts(act.Id)) Add(artifact.OutputPath, "kit", act.Id);
        }
        if (session.Repository is IActInputVersions pinned)
            foreach (var input in pinned.LoadActInputHistory())
            {
                ActFiles(input.Act, input.Catalog.ToCatalog(), "act-history");
                foreach (var link in input.Files)
                {
                    if (!locations.TryGetValue(link.VersionId, out var location)) blockers.Add("Утрачена запись исторической версии");
                    else Add(location.RelativePath, "act-version", input.Act.Id, link.VersionId);
                }
                foreach (string path in input.Templates.Values) Add(path, "act-version", input.Act.Id);
            }
        else blockers.Add("История актов недоступна");
        if (session.Repository is IObjectTrash trash)
            foreach (var item in trash.LoadTrash())
            {
                Catalog(item.Before.ToCatalog(), "trash");
                foreach (var artifact in item.Artifacts ?? []) Add(artifact.OutputPath, "kit", item.Id);
            }
        else blockers.Add("Корзина недоступна");

        int historical = 0;
        foreach (var version in inventory.Versions)
        {
            if (!locations.TryGetValue(version.Id, out var location)) { blockers.Add("Версия без размещения"); continue; }
            Add(location.RelativePath, "file-history", version.FileRecordId, version.Id);
            var key = Key(location.RelativePath);
            if (!bindings.Contains(version.Id) || !currentPaths.Contains(key)) historical++;
            if (!byPath.TryGetValue(key, out var actual))
            {
                missingPaths.Add(key);
                blockers.Add("Файл зарегистрированной версии отсутствует: " + location.RelativePath);
            }
            else if (actual.Hash != version.Sha256 || actual.Length != version.Length)
            {
                if (actual.Error is null) damagedPaths.Add(key);
                blockers.Add("Версия недоступна или повреждена: " + location.RelativePath);
            }
        }

        var knownCopies = new Dictionary<string, (Guid Id, string Hash)>();
        foreach (var operation in journal)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool pending = operation.State != "Completed";
            if (pending)
            {
                pendingOperations++;
                blockers.Add("Незавершённая операция: " + operation.Kind + " / " + operation.State);
            }
            if (operation.State == "NeedsReview")
            {
                if (operation.Diagnostic is { } diagnostic) blockers.Add(diagnostic);
                continue;
            }
            if (operation.Kind == "copy")
            {
                var copy = SnapshotJson.Read<CopyOperation>(operation.Payload);
                if (pending) { PendingFile(copy.Temporary); PendingFile(copy.Target); }
                else knownCopies[Key(copy.Target)] = (operation.Id, copy.Hash);
            }
            if (operation.Kind == "save")
            {
                var save = SnapshotJson.Read<PendingSave>(operation.Payload);
                if (save.Catalog is not null) Catalog(save.Catalog.ToCatalog(), "save-history");
            }
            if (operation.Kind == "cleanup" && pending)
            {
                var cleanup = SnapshotJson.Read<PendingCleanup>(operation.Payload);
                PendingFile(cleanup.Original);
                PendingFile(cleanup.Quarantine);
                if (cleanup.Conflict is { } conflict) blockers.Add(conflict);
            }
            if (operation.Kind == "kit")
            {
                if (operation.State is "Ready" or "Published" or "Completed")
                {
                    var kit = SnapshotJson.Read<PendingKit>(operation.Payload);
                    foreach (var file in kit.Hashes)
                    {
                        string path = Path.Combine(kit.Final, file.Key);
                        Add(path, "kit", operation.Id);
                        if (pending) { PendingFile(Path.Combine(kit.Staging, file.Key)); PendingFile(path); }
                    }
                    if (kit.Input is { } input) ActFiles(input.Act, input.Catalog.ToCatalog(), "kit-input");
                }
                else if (operation.State == "Building")
                {
                    string prefix = Key(operation.Payload) + "/";
                    foreach (string path in byPath.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))) pendingFiles.Add(path);
                }
            }
        }
        foreach (var batch in new BatchJournal(session.Location, files).Read().Where(batch => batch.Status == BatchStatus.Interrupted))
        {
            pendingOperations++;
            blockers.Add("Незавершённый пакетный выпуск: " + batch.GenerationId);
        }
        foreach (var file in physical.Where(p => Key(p.RelativePath).StartsWith("TEMPLATES/", StringComparison.Ordinal)))
            Add(file.RelativePath, "object-template", current.Site.Id);
        foreach (var file in physical.Where(p => Key(p.RelativePath).StartsWith("GENERATED/", StringComparison.Ordinal)))
            Add(file.RelativePath, "kit", current.Site.Id);
        blockers.AddRange(physical.Where(p => p.Error is not null).Select(p => p.RelativePath + " — " + p.Error));
        foreach (var (key, copy) in knownCopies)
            if (byPath.TryGetValue(key, out var file) && file.Error is null && !string.Equals(file.Hash, copy.Hash, StringComparison.OrdinalIgnoreCase))
            {
                damagedPaths.Add(key);
                blockers.Add("SHA-256 зарегистрированной копии не совпадает: " + file.RelativePath);
            }

        bool complete = blockers.Count == 0;
        var references = dependencies.ToLookup(d => Key(d.RelativePath));
        var candidates = physical.Select(file =>
        {
            string key = Key(file.RelativePath);
            var refs = references[key].Distinct().ToList();
            bool damaged = damagedPaths.Contains(key);
            bool known = knownCopies.TryGetValue(key, out var copy);
            bool unknown = !known && refs.Count == 0 && !file.DirectoryIssue;
            bool safe = complete && known && copy.Hash == file.Hash && refs.Count == 0 && file.Error is null && IsCopyPath(file.RelativePath, copy.Hash);
            string reason = file.Error ?? (damaged ? "SHA-256 или размер не совпадает"
                : refs.Count > 0 ? "Есть зависимости"
                : unknown ? "Неизвестное происхождение"
                : !complete ? "Неполная проверка зависимостей"
                : safe ? "Проверенная копия без ссылок" : "Путь вне области подтверждённых копий");
            return new FileRemovalCandidate(known ? file with { CopyOperationId = copy.Id } : file, refs, safe, reason)
                { UnknownOrigin = unknown, Damaged = damaged };
        }).ToList();
        var copies = physical.Where(file => !file.DirectoryIssue && file.Error is null).ToList();
        int totalDocuments = current.ObjectMaterials.Sum(material => current.AllDocumentsOf(material).Count)
            + current.SupportingDocuments.Count + current.DesignDocuments.Count;
        return new(candidates, dependencies.Distinct().ToList(), complete, blockers.Distinct().ToList())
        {
            Statistics = new(copies.Sum(p => p.Length), copies.Count, totalDocuments, inventory.Records.Count, inventory.Versions.Count,
                inventory.Locations.Count, copies.Count(p => currentPaths.Contains(Key(p.RelativePath))), historical, damagedPaths.Count, missingPaths.Count,
                candidates.Count(f => f.UnknownOrigin), pendingOperations, pendingFiles.Count)
        };
    }

    internal static string Key(string path) => path.Replace('\\', '/').ToUpperInvariant();

    public static bool IsCopyPath(string path, string hash)
    {
        var parts = path.Split('/', '\\');
        return parts.Length == 3 && string.Equals(parts[0], "files", StringComparison.OrdinalIgnoreCase)
            && hash.Length == 64 && hash.All(Uri.IsHexDigit)
            && string.Equals(parts[1], hash, StringComparison.OrdinalIgnoreCase) && StoragePath.IsWindowsSegment(parts[2]);
    }
}
