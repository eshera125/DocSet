using DocSet.Application.Commands;
using DocSet.Domain.Acts;

namespace DocSet.Application.Objects;

public sealed record StorageOperation(Guid Id, string Kind, string State, string Payload, DateTimeOffset CreatedAt)
{
    public string? Diagnostic { get; init; }
}
public sealed record CopyOperation(string Temporary, string Target, string Hash);
public interface IStorageOperations
{
    void WriteOperation(string root, StorageOperation operation);
    IReadOnlyList<StorageOperation> ReadOperations(string root);
    void RecoverCopies(string root);
}

public sealed record TrashHistoryEntry<T>(T Package, bool Restored);
public sealed record DeletedItems(Guid Id, CatalogState Before, List<Act> Acts, List<Guid> RemovedIds, DateTimeOffset CreatedAt,
    List<GeneratedArtifact>? Artifacts = null, List<TrashEntryKey>? Entries = null);
public interface IObjectTrash
{
    IReadOnlyList<DeletedItems> LoadTrash();
    IReadOnlyList<TrashHistoryEntry<DeletedItems>> LoadTrashHistory() => LoadTrash().Select(item => new TrashHistoryEntry<DeletedItems>(item, false)).ToList();
    void RestoreDeleted(Guid id);
}

public sealed record LibraryDeletedItems(Guid Id, LibrarySnapshot Before, List<Guid> RemovedIds, DateTimeOffset CreatedAt);
public interface ILibraryTrash
{
    IReadOnlyList<LibraryDeletedItems> LoadTrash();
    IReadOnlyList<TrashHistoryEntry<LibraryDeletedItems>> LoadTrashHistory() => LoadTrash().Select(item => new TrashHistoryEntry<LibraryDeletedItems>(item, false)).ToList();
    void RestoreDeleted(Guid id);
}

public readonly record struct SaveStamp(Guid Id, long ExpectedRevision);

public interface IJournaledSave<in T>
{
    long ExpectedRevision { get; }
    bool HasApplied(Guid operationId);
    void ApplySave(T changes, SaveStamp stamp);
}

public sealed class SaveConflictException(string message) : InvalidOperationException(message);

public sealed record PendingSave(LibraryChanges Library, List<Act> Acts, List<Guid> Deletes, CatalogState? Catalog, Guid LibraryStoreId,
    IReadOnlyList<MaterialVersionEdit>? MaterialVersions = null, long? LibraryRevision = null, long? ObjectRevision = null,
    Guid? PublishedArchiveRevision = null);

public static class StorageRecovery
{
    private sealed class OriginalLibraryRequired : InvalidOperationException
    {
        public OriginalLibraryRequired() : base("Сохранение относится к другой библиотеке. Откройте объект в исходной рабочей области.") { }
    }

    public static void Save(IObjectRepository repository, ISharedLibrary library, IDocumentFiles files, string root,
        LibraryChanges libraryChanges, ObjectChanges objectChanges, Guid? operationId = null, Guid? publishedArchiveRevision = null,
        IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        if (files is not IStorageOperations operations) { library.Save(libraryChanges); repository.SaveChanges(objectChanges); return; }
        Guid id = operationId ?? Guid.NewGuid();
        if (operationId.HasValue && TryResume(repository, library, files, root, id, constructionNumbers, location)) return;
        var payload = new PendingSave(libraryChanges, [.. objectChanges.ActUpserts], [.. objectChanges.ActDeletes],
            objectChanges.Catalog is { } c ? CatalogState.From(c) : null, library.StoreId, objectChanges.MaterialVersions,
            library.ExpectedRevision, repository.ExpectedRevision, publishedArchiveRevision);
        var operation = new StorageOperation(id, "save", "Prepared", SnapshotJson.Write(payload), DateTimeOffset.UtcNow);
        operations.WriteOperation(root, operation);
        Resume(repository, library, operations, root, operation, recovering: false, constructionNumbers: constructionNumbers, location: location);
    }

    internal static bool TryResume(IObjectRepository repository, ISharedLibrary library, IDocumentFiles files, string root, Guid id,
        IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        if (files is not IStorageOperations operations) return false;
        var existing = operations.ReadOperations(root).SingleOrDefault(o => o.Id == id);
        if (existing is null) return false;
        if (existing.Kind != "save") throw new SaveConflictException("Журнал сохранения требует сверки. " + existing.Diagnostic);
        Resume(repository, library, operations, root, existing, recovering: true, constructionNumbers: constructionNumbers, location: location);
        return true;
    }

    public static IReadOnlyList<string> Recover(IObjectRepository repository, ISharedLibrary library, IDocumentFiles files, string root,
        IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        if (files is not IStorageOperations operations) return [];
        var issues = new List<string>();
        void RecoverFiles(Action restore)
        {
            try { restore(); }
            catch (Exception error) when (IsRecoveryError(error)) { issues.Add(error.Message); }
        }
        RecoverFiles(() => (files as IStorageCleanup)?.RecoverCleanup(root));
        RecoverFiles(() => operations.RecoverCopies(root));
        RecoverFiles(() =>
        {
            operations.RecoverCopies(library.Folder);
            issues.AddRange(operations.ReadOperations(library.Folder).Where(o => o.Kind is "copy" or "journal" && o.State == "NeedsReview")
                .Select(Describe));
        });
        RecoverFiles(() =>
        {
            foreach (var operation in operations.ReadOperations(root).Where(o => o.State != "Completed"))
            {
                if (operation.Kind == "save")
                {
                    try { Resume(repository, library, operations, root, operation, recovering: true, constructionNumbers: constructionNumbers, location: location); }
                    catch (Exception error) when (IsRecoveryError(error)) { issues.Add(error.Message); }
                }
                else if (operation.Kind is "journal" or "copy" && operation.State == "NeedsReview")
                    issues.Add(Describe(operation));
            }
        });
        return issues;
    }

    private static void Resume(IObjectRepository repository, ISharedLibrary library, IStorageOperations operations,
        string root, StorageOperation operation, bool recovering = false,
        IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        if (operation.State == "Completed") return;
        if (operation.State == "NeedsReview")
            throw new SaveConflictException(Describe(operation));
        bool? libraryApplied = null;
        bool objectApplied = false;
        Guid? archiveRevision = null;
        try
        {
            var payload = SnapshotJson.Read<PendingSave>(operation.Payload);
            archiveRevision = payload.PublishedArchiveRevision;
            if (payload.ObjectRevision is not { } expectedObject || payload.LibraryRevision is not { } expectedLibrary ||
                operation.State is not ("Prepared" or "LibrarySaved" or "NeedsOriginalLibrary"))
                throw new SaveConflictException("Журнал прежнего формата не подтверждает границы записи. Требуется сверка журнала и сохранённых данных.");
            if (payload is not
                {
                    Acts: not null, Deletes: not null, Library:
                    { Materials: not null, Normative: not null, Organizations: not null, Persons: not null,
                      NormativeDeletes: not null, OrganizationDeletes: not null, PersonDeletes: not null },
                } || payload.Acts.Any(act => act is null))
                throw new InvalidDataException("В журнале отсутствует полный набор изменений сохранения.");

            objectApplied = repository.HasApplied(operation.Id);
            if (!payload.Library.IsEmpty && payload.LibraryStoreId != library.StoreId)
                throw new OriginalLibraryRequired();
            if (!payload.Library.IsEmpty) libraryApplied = library.HasApplied(operation.Id);
            if ((operation.State == "LibrarySaved" || objectApplied) && libraryApplied == false)
                throw new SaveConflictException("Отсутствует подтверждение сохранения в общей библиотеке.");

            // D-02: Если транзакция SQLite объекта уже подтверждена (SaveReceipts), НЕ применяем её повторно и не паркуем завершённую запись!
            if (objectApplied)
            {
                operations.WriteOperation(root, operation with { State = "Completed", Diagnostic = null });
                if (location is { } committedLoc) constructionNumbers?.Refresh(committedLoc);
                return;
            }

            if (repository.ExpectedRevision != expectedObject)
                throw new SaveConflictException("Рабочая база изменилась после подготовки сохранения.");

            void ApplyLibraryAndObject(ConstructionNumberSnapshot? snapshot)
            {
                if (recovering && (payload.Acts.Count > 0 || payload.Catalog is not null))
                {
                    VerifyRecoveredNumbers(repository, payload, snapshot);
                }

                if (operation.State is "Prepared" or "NeedsOriginalLibrary")
                {
                    library.ApplySave(payload.Library, new(operation.Id, expectedLibrary));
                    if (!payload.Library.IsEmpty) libraryApplied = true;
                    operation = operation with { State = "LibrarySaved" };
                    operations.WriteOperation(root, operation);
                }
                repository.ApplySave(new(payload.Acts, payload.Deletes, payload.Catalog?.ToCatalog()) { MaterialVersions = payload.MaterialVersions },
                    new(operation.Id, expectedObject));
                objectApplied = true;
                operations.WriteOperation(root, operation with { State = "Completed", Diagnostic = null });
            }

            if (recovering && constructionNumbers is not null && location is { } loc && (payload.Acts.Count > 0 || payload.Catalog is not null))
            {
                constructionNumbers.ExecuteLocked(loc, snapshot =>
                {
                    ApplyLibraryAndObject(snapshot);
                    return 0;
                });
                constructionNumbers.Refresh(loc);
            }
            else
            {
                ApplyLibraryAndObject(null);
                if (location is { } loc2) constructionNumbers?.Refresh(loc2);
            }
        }
        catch (Exception error) when (IsRecoveryError(error))
        {
            string progress = $"Библиотека: {(libraryApplied == true ? "запись подтверждена" : "без подтверждённой записи в этой области")}. " +
                $"Рабочая база: {(objectApplied ? "запись подтверждена" : "запись не подтверждена")}. ";
            if (archiveRevision is not null) progress = "Архив РД уже опубликован. " + progress;
            var diagnosed = operation with { Diagnostic = progress + error.Message };
            if (error is OriginalLibraryRequired)
                diagnosed = diagnosed with { State = "NeedsOriginalLibrary" };
            else if (recovering || error is SaveConflictException or System.Text.Json.JsonException or InvalidDataException or ArgumentException)
                diagnosed = diagnosed with { State = "NeedsReview" };
            TryRecordDiagnostic(operations, root, diagnosed);
            if (error is SaveConflictException or OriginalLibraryRequired) throw new SaveConflictException(Describe(diagnosed));
            if (error is IOException) throw new IOException(Describe(diagnosed), error);
            throw new InvalidOperationException(Describe(diagnosed), error);
        }
    }

    private static void VerifyRecoveredNumbers(IObjectRepository repository, PendingSave payload, ConstructionNumberSnapshot? snapshot)
    {
        var savedActsById = repository.LoadActs().ToDictionary(a => a.Id);
        var savedCatalog = repository.LoadCatalog();
        var effectiveCatalog = payload.Catalog?.ToCatalog() ?? savedCatalog;
        var deleteSet = payload.Deletes.ToHashSet();
        var resultingById = savedActsById
            .Where(kv => !deleteSet.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var upserted in payload.Acts)
            resultingById[upserted.Id] = upserted;

        var resultingActs = resultingById.Values.ToArray();
        var historical = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var savedMask = savedCatalog.Site.Settings.NumberMask;
        var newMask = effectiveCatalog.Site.Settings.NumberMask;
        bool maskChanged = !savedMask.SequenceEqual(newMask);

        IReadOnlyList<Act> candidates = maskChanged ? resultingActs : payload.Acts;
        foreach (var candidate in candidates)
        {
            var key = ActNumbering.ComparisonKey(candidate, newMask);
            if (key is null) continue;
            bool isNewOrChanged = maskChanged ||
                !savedActsById.TryGetValue(candidate.Id, out var prev) ||
                ActNumbering.ComparisonKey(prev, savedMask) != key;
            if (!isNewOrChanged) continue;

            var issues = ActNumberPolicy.CheckAct(candidate, effectiveCatalog, resultingActs, historical, snapshot, strictVerification: false);
            var blocking = issues.FirstOrDefault(i => i.Severity == DiagnosticSeverity.Error && i.Code != ActNumberPolicy.VerificationIncompleteCode);
            if (blocking is not null)
                throw new SaveConflictException("Восстановление незавершённого сохранения остановлено из-за конфликта номера: " + blocking.Message);
        }
    }

    internal static string Describe(StorageOperation operation) =>
        $"Операция {operation.Id:N}. {operation.Diagnostic}";

    public static bool IsRecoveryError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException or System.Text.Json.JsonException or ArgumentException;

    public static void TryRecordDiagnostic(IStorageOperations journal, string root, StorageOperation operation)
    {
        try
        {
            var current = journal.ReadOperations(root).SingleOrDefault(o => o.Id == operation.Id);
            if (current is null || current.State is "Completed" or "NeedsReview" ||
                current.State == operation.State && current.Diagnostic == operation.Diagnostic) return;
            journal.WriteOperation(root, current with
            {
                State = operation.State is "NeedsReview" or "NeedsOriginalLibrary" ? operation.State : current.State,
                Diagnostic = operation.Diagnostic,
            });
        }
        catch (Exception error) when (IsRecoveryError(error)) { System.Diagnostics.Trace.TraceWarning(error.ToString()); }
    }
}
