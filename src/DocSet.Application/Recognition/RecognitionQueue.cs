using System.Security.Cryptography;

namespace DocSet.Application.Recognition;

public sealed class RecognitionQueue(IRecognitionStore store, IRecognitionPipeline pipeline, Guid? objectId = null,
    TimeProvider? clock = null) : IRecognitionQueue
{
    private const int ContractVersion = 1;
    private readonly SemaphoreSlim _worker = new(1, 1);
    public IReadOnlyList<RecognitionJob> Jobs => store.ReadJobs().Select(ReadState).ToArray();

    private RecognitionJob ReadState(RecognitionJob job)
    {
        if (job.State != RecognitionJobState.Running || job.ObjectId is { } ownerId && ownerId != objectId) return job;
        using var owner = store.TryOwnJob(job.Id);
        if (owner is null) return job;
        var current = store.ReadJob(job.Id);
        if (current.State != RecognitionJobState.Running) return current;
        current = current with { State = RecognitionJobState.Interrupted, Error = "Обработка прервана. Повторите запуск." };
        store.Save(current);
        return current;
    }

    public IReadOnlyList<RecognitionJob> Enqueue(IEnumerable<string> paths, RecognitionOptions options)
    {
        var sources = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(RecognitionLimits.MaxFiles + 1).ToArray();
        if (sources.Length > RecognitionLimits.MaxFiles)
            throw new ArgumentException($"За один запуск можно выбрать до {RecognitionLimits.MaxFiles} файлов.");
        var inputs = sources.Select(path => (Path: path, Hash: Hash(path))).ToArray();
        using var catalog = store.LockEnqueue();
        var existing = store.ReadJobs().ToList();
        var added = new List<RecognitionJob>();
        foreach (var (path, hash) in inputs)
        {
            var job = existing.FirstOrDefault(job => job.ObjectId == objectId && job.ContractVersion == ContractVersion &&
                job.State != RecognitionJobState.Stale && job.Options == options && job.Sha256 == hash &&
                StringComparer.OrdinalIgnoreCase.Equals(job.Path, path));
            if (job is null)
            {
                job = new(Guid.NewGuid(), path, options, RecognitionJobState.Pending, Sha256: hash,
                    ContractVersion: ContractVersion, CreatedAt: (clock ?? TimeProvider.System).GetUtcNow(), ObjectId: objectId);
                store.Save(job);
                existing.Add(job);
            }
            added.Add(job);
        }
        return added;
    }

    public async Task RunAsync(Guid id, CancellationToken cancellationToken)
    {
        await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var owner = store.TryOwnJob(id);
            if (owner is null) return;
            var job = store.ReadJob(id);
            if (job.State == RecognitionJobState.Stale || job.ObjectId is { } ownerId && ownerId != objectId) return;
            try
            {
                // Keep the source open without write or delete sharing throughout the run.
                using var source = File.OpenRead(job.Path);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken).ConfigureAwait(false));
                if (job.Sha256 is { } expected && !string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                {
                    store.Save(job with { State = RecognitionJobState.Stale, Error = "Исходный файл изменился." });
                    return;
                }
                if (job.ContractVersion == ContractVersion &&
                    job.State == RecognitionJobState.Ready && job.Result?.Errors.Count == 0) return;
                job = job with { State = RecognitionJobState.Running, Error = null, Result = null,
                    Sha256 = hash, ContractVersion = ContractVersion, ObjectId = objectId, Attempts = job.Attempts + 1,
                    CreatedAt = job.CreatedAt ?? (clock ?? TimeProvider.System).GetUtcNow() };
                store.Save(job);
                var result = await pipeline.ReadAsync(job.Id, job.Path, job.Options, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(result.Source.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Результат распознавания относится к другому содержимому файла.");
                bool cancelled = cancellationToken.IsCancellationRequested;
                store.Save(job with { State = cancelled ? RecognitionJobState.Cancelled : RecognitionJobState.Ready,
                    Result = result, Error = cancelled ? "Обработка отменена. Поздний результат сохранён для проверки." : null });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                store.Save(job with { State = RecognitionJobState.Cancelled, Error = "Обработка отменена." });
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                store.Save(job with { State = RecognitionJobState.Failed, Error = "Ошибка чтения или обработки оригинала.", Result = null });
            }
        }
        finally
        {
            _worker.Release();
        }
    }

    private static string Hash(string path)
    {
        using var source = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(source));
    }
}
