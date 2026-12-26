using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;

namespace DocSet.Application.Generation;

public sealed record PendingKit(string Staging, string Final, List<GeneratedArtifact> Artifacts, ActInputVersion? Input,
    Dictionary<string, string> Hashes, Guid? InputVersionId = null, ActReleaseRevision? ExpectedRelease = null,
    ActLifecycleState? UpdatedLifecycle = null, Guid? ExpectedConstructionSiteId = null, bool HasSiteExpectation = false);

public static class KitRecovery
{
    public static IReadOnlyList<string> Recover(IObjectRepository repository, IDocumentFiles files, string root,
        IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        if (files is not IStorageOperations journal) return [];
        var issues = new List<string>();
        foreach (var operation in journal.ReadOperations(root).Where(o => o.Kind == "kit" && o.State != "Completed"))
        {
            if (operation.State == "NeedsReview")
            {
                issues.Add(StorageRecovery.Describe(operation));
                continue;
            }
            try { Complete(repository, files, root, operation, recovering: true, constructionNumbers: constructionNumbers, location: location); }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error))
            {
                var failed = Park(journal, root, operation, error);
                issues.Add(StorageRecovery.Describe(failed));
            }
        }
        return issues;
    }

    public static void Complete(IObjectRepository repository, IDocumentFiles files, string root, StorageOperation operation,
        bool recovering = false, IConstructionNumberRegistry? constructionNumbers = null, ObjectLocation? location = null)
    {
        var journal = (IStorageOperations)files;
        try
        {
            if (operation.State is not ("Ready" or "Published"))
                throw new SaveConflictException("Комплект остался в незавершённой подготовке.");
            var versions = repository as IActInputVersions ??
                throw new SaveConflictException("Хранилище выпуска актов недоступно.");
            var kit = SnapshotJson.Read<PendingKit>(operation.Payload);
            if (kit.Artifacts is not { Count: > 0 } || kit.Artifacts.Any(artifact => artifact is null) ||
                kit.Hashes is not { Count: > 0 } || string.IsNullOrEmpty(kit.Staging) || string.IsNullOrEmpty(kit.Final))
                throw new InvalidDataException("Журнал комплекта не содержит полного состава файлов.");

            // D-02: Если транзакция выпуска в SQLite уже подтверждена, не применяем её повторно и не блокируем завершение журнала!
            bool alreadyApplied = repository.HasApplied(operation.Id) ||
                (kit.ExpectedRelease is null && operation.State == "Published" && versions.HasRecordedGeneration(kit.Artifacts));
            if (alreadyApplied)
            {
                journal.WriteOperation(root, operation with { State = "Completed", Diagnostic = null });
                if (location is { } committedLoc) constructionNumbers?.Refresh(committedLoc);
                return;
            }

            if (kit.ExpectedRelease is not { } expected)
                throw new SaveConflictException("В журнале прежнего формата отсутствует подтверждение редакции или записи комплекта.");

            void CommitVerified(ConstructionNumberSnapshot? snapshot)
            {
                if (recovering)
                {
                    if (kit.HasSiteExpectation && kit.ExpectedConstructionSiteId != snapshot?.ConstructionSiteId)
                        throw new SaveConflictException("Принадлежность рабочей базы к строительству изменилась после подготовки выпуска.");
                    if (!kit.HasSiteExpectation && snapshot?.ConstructionSiteId is not null)
                    {
                        // Для журналов, созданных до подключения базы к строительству, также проверяем актуальное строительство.
                    }

                    var act = repository.LoadAct(expected.ActId) ?? throw new SaveConflictException("Акт отсутствует в сохранённом объекте.");
                    if (act.Status is ActStatus.Cancelled or ActStatus.Signed)
                        throw new SaveConflictException("Состояние акта не допускает завершение прерванного выпуска.");
                    var catalog = repository.LoadCatalog();
                    var localActs = repository.LoadActs();
                    var historical = versions.LoadActInputHistory();
                    var issues = ActNumberPolicy.CheckAct(act, catalog, localActs, historical, snapshot, strictVerification: true);
                    var conflict = issues.FirstOrDefault(i => i.Severity == DiagnosticSeverity.Error);
                    if (conflict is not null)
                        throw new SaveConflictException("Восстановление выпуска остановлено проверкой уникальности номера: " + conflict.Message);
                }

                versions.CommitGeneration(operation.Id, expected, kit.Input, kit.Artifacts, PublishFiles, kit.UpdatedLifecycle);
                journal.WriteOperation(root, operation with { State = "Completed", Diagnostic = null });
            }

            if (recovering && constructionNumbers is not null && location is { } loc)
            {
                constructionNumbers.ExecuteLocked(loc, snapshot =>
                {
                    CommitVerified(snapshot);
                    return 0;
                });
                constructionNumbers.Refresh(loc);
            }
            else
            {
                CommitVerified(null);
                if (location is { } loc2) constructionNumbers?.Refresh(loc2);
            }

            void PublishFiles()
            {
                string staging = StoragePath.Require(root, kit.Staging), final = StoragePath.Require(root, kit.Final);
                string area = StoragePath.Require(root, Path.Combine("generated", "acts"));
                if (!SamePath(Path.GetDirectoryName(staging), area) || !SamePath(Path.GetDirectoryName(final), area) ||
                    !Path.GetFileName(staging).StartsWith(".incomplete-", StringComparison.Ordinal) ||
                    Path.GetFileName(final).StartsWith(".incomplete-", StringComparison.OrdinalIgnoreCase) ||
                    kit.Hashes.Keys.Any(name => !StoragePath.IsWindowsSegment(name)) ||
                    kit.Artifacts.Any(artifact => !SamePath(Path.GetDirectoryName(StoragePath.Require(root, artifact.OutputPath)), final) ||
                        kit.Hashes.GetValueOrDefault(Path.GetFileName(artifact.OutputPath)) != artifact.OutputHash))
                    throw new InvalidDataException("Журнал содержит пути или контрольные суммы вне состава комплекта.");
                using var parent = files.HoldDirectory(area, false);
                bool finalExists = Directory.Exists(final);
                if (finalExists && Directory.Exists(staging))
                    throw new IOException("Место публикации занято. Подготовленный комплект сохранён.");
                string folder = finalExists ? final : staging;
                using (var held = files.HoldDirectory(folder, false))
                    foreach (var pair in kit.Hashes)
                        if (files.Hash(StoragePath.Require(folder, pair.Key)) != pair.Value)
                            throw new InvalidDataException("Контрольная сумма файла комплекта изменилась.");
                if (folder == staging) Directory.Move(staging, final);
                journal.WriteOperation(root, operation with { State = "Published" });
            }
        }
        catch (SaveConflictException error)
        {
            throw new SaveConflictException(StorageRecovery.Describe(Park(journal, root, operation, error)));
        }
    }

    private static bool SamePath(string? first, string second) => string.Equals(first, second,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static StorageOperation Park(IStorageOperations journal, string root, StorageOperation operation, Exception error)
    {
        var existing = journal.ReadOperations(root).SingleOrDefault(o => o.Id == operation.Id);
        if (existing is { State: "NeedsReview" }) return existing;
        var parked = operation with { State = "NeedsReview", Diagnostic = "Комплект сохранён для проверки. " + error.Message };
        StorageRecovery.TryRecordDiagnostic(journal, root, parked);
        return parked;
    }
}
