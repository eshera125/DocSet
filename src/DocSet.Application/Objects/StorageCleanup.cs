namespace DocSet.Application.Objects;

public sealed record PendingCleanup(string Original, string Quarantine, string Hash, long Length, string? Conflict = null);
public sealed record CleanupFileResult(string RelativePath, long RemovedBytes, bool Removed, string Message);
public sealed record StorageCleanupResult(IReadOnlyList<CleanupFileResult> Files)
{
    public long RemovedBytes => Files.Sum(file => file.RemovedBytes);
}

public interface IStorageCleanup
{
    bool IsCleanupSupported(string root);
    IDisposable HoldMutations(string root);
    void DeleteConfirmedCopy(string root, PhysicalFile verifiedCopy);
    void RecoverCleanup(string root);
}

public static class StorageCleanup
{
    public static bool IsSupported(ObjectSession session) =>
        !session.EditingHistory.CanUndo && !session.EditingHistory.CanRedo &&
        session.Files is IStorageCleanup cleanup && cleanup.IsCleanupSupported(session.Location.Folder);

    public static IReadOnlyList<PhysicalFile> Recheck(ObjectSession session, IReadOnlyList<PhysicalFile> selected,
        CancellationToken cancellationToken = default)
    {
        if (session.EditingHistory.CanUndo || session.EditingHistory.CanRedo)
            throw new InvalidOperationException("Сохраните рабочий набор перед очисткой, чтобы завершить историю редактирования.");
        if (!IsSupported(session)) throw new InvalidOperationException("Очистка поддерживается для локального хранилища Windows.");
        if (selected.Count == 0) throw new InvalidOperationException("Выберите копии для очистки.");
        string root = session.Location.Folder;
        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.Library.Folder));
        var objectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(objectRoot, library, StringComparison.OrdinalIgnoreCase)
            || library.StartsWith(objectRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || objectRoot.StartsWith(library + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Папки объекта и общей библиотеки пересекаются.");

        var current = FileDependencies.Inspect(session, cancellationToken);
        if (!current.Complete)
            throw new InvalidOperationException("Очистка заблокирована. " + string.Join("\n", current.Blockers.Take(5)));
        var approved = current.Files.Where(candidate => candidate.SafeToRemove).ToDictionary(file => FileDependencies.Key(file.File.RelativePath));
        var result = new List<PhysicalFile>();
        var seen = new HashSet<string>();
        foreach (var file in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = FileDependencies.Key(file.RelativePath);
            if (!seen.Add(key)) continue;
            if (!approved.TryGetValue(key, out var candidate) || candidate.File.Length != file.Length ||
                candidate.File.Hash != file.Hash || candidate.File.CopyOperationId != file.CopyOperationId)
                throw new InvalidOperationException("Кандидат изменился или защищён. Пересчитайте отчёт. " + file.RelativePath);
            result.Add(candidate.File);
        }
        return result;
    }

    public static StorageCleanupResult Execute(ObjectSession session, IReadOnlyList<PhysicalFile> selected, IProgress<double>? progress = null)
    {
        if (session.Files is not IStorageCleanup cleanup)
            throw new InvalidOperationException("Хранилище не поддерживает очистку.");
        string root = session.Location.Folder;
        using var exclusive = cleanup.HoldMutations(root);
        var known = Recheck(session, selected);
        var results = new List<CleanupFileResult>(known.Count);
        bool failed = false;
        foreach (var file in known)
        {
            if (failed)
            {
                results.Add(new(file.RelativePath, 0, false, "Пропущен после ошибки в этом пакете"));
                continue;
            }
            try
            {
                cleanup.DeleteConfirmedCopy(root, file);
                results.Add(new(file.RelativePath, file.Length, true, "Удалён"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed = true;
                results.Add(new(file.RelativePath, 0, false, error.Message));
            }
            progress?.Report(results.Count * 100.0 / known.Count);
        }
        return new(results.AsReadOnly());
    }
}
