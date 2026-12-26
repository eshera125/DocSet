using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Recognition;
using DocSet.Application.Library;

namespace DocSet.Infrastructure.Recognition;

// Здесь хранятся задания и история обработки. Оригиналы и PDF принадлежат файловому хранилищу объекта.
public sealed class JsonRecognitionStore(string directory) : IRecognitionStore, ICloudOperationLog, IAutomaticAttemptStore, IMaterialRecognitionJournal
{
    public IReadOnlyList<RecognitionJob> ReadJobs()
    {
        if (!Directory.Exists(directory)) return [];
        using var snapshot = LockJobSnapshots();
        return Directory.GetFiles(directory, "job-*.json").OrderBy(File.GetCreationTimeUtc)
            .Select(path =>
            {
                try { return ReadJob(path); }
                catch (Exception error) when (error is JsonException or InvalidDataException)
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).AsSpan(4), "N", out var id)) return null;
                    return new RecognitionJob(id, "", new(), RecognitionJobState.Failed,
                        Error: "Повреждена запись очереди.");
                }
            }).OfType<RecognitionJob>().ToArray();
    }

    private static RecognitionJob ReadJob(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var job = JsonSerializer.Deserialize<RecognitionJob>(stream);
        if (job is null || job.Options is null || string.IsNullOrWhiteSpace(job.Path) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).AsSpan(4), "N", out var id) ||
            job.Id != id || !Enum.IsDefined(job.State) || job.Attempts < 0 ||
            job.Sha256 is { } hash && !IsSha256(hash) ||
            job.Result is { } result && result.Id != id)
            throw new InvalidDataException($"Повреждена запись очереди {Path.GetFileName(path)}.");
        return job;
    }

    public void Save(RecognitionJob job)
    {
        Directory.CreateDirectory(directory);
        WriteAtomic(Path.Combine(directory, $"job-{job.Id:N}.json"), job, LockJobSnapshots);
    }

    public RecognitionJob ReadJob(Guid id)
    {
        using var snapshot = LockJobSnapshots();
        return ReadJob(Path.Combine(directory, $"job-{id:N}.json"));
    }

    // ReplaceFile on Windows can make the destination temporarily unavailable to new readers.
    private IDisposable LockJobSnapshots() => RecognitionStorageLock.Acquire(Path.Combine(directory, "job-snapshots.lock"));

    public IDisposable LockEnqueue() => RecognitionStorageLock.Acquire(Path.Combine(directory, "enqueue.lock"));
    public IDisposable? TryOwnJob(Guid id) => RecognitionStorageLock.TryAcquire(Path.Combine(directory, $"job-{id:N}.lock"));
    public IDisposable? TryOwnDocument(Guid id) => RecognitionStorageLock.TryAcquire(Path.Combine(directory, $"document-{id:N}.lock"));

    private sealed record ManualResult(Guid ObjectId, Guid? MaterialId, RecognitionResult Result, DateTimeOffset? SavedAt = null);

    public sealed record SavedManualRecognition(RecognitionResult Result, DateTimeOffset SavedAt, bool Legacy);

    public void SaveManualResult(Guid objectId, Guid? materialId, RecognitionResult result)
    {
        if (objectId == Guid.Empty || result.Id == Guid.Empty || !IsSha256(result.Source.Sha256))
            throw new InvalidDataException("У результата отсутствует идентичность оригинала.");
        string name = ManualName(objectId, materialId, result.Source.Path, result.Source.Sha256, result.Id);
        string destination = Path.Combine(directory, name);
        using var gate = RecognitionStorageLock.Acquire(destination + ".lock");
        if (Read<ManualResult>(destination) is not null) return;
        Write(name, new ManualResult(objectId, materialId, result, DateTimeOffset.UtcNow));
    }

    public async Task<RecognitionResult?> ReadManualResultAsync(Guid objectId, Guid? materialId, string path,
        CancellationToken token) =>
        (await ReadManualHistoryAsync(objectId, materialId, path, token).ConfigureAwait(false)).FirstOrDefault()?.Result;

    public async Task<IReadOnlyList<SavedManualRecognition>> ReadManualHistoryAsync(Guid objectId, Guid? materialId,
        string path, CancellationToken token)
    {
        string fullPath = Path.GetFullPath(path);
        using var source = File.OpenRead(fullPath);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(source, token).ConfigureAwait(false));
        if (!Directory.Exists(directory)) return [];
        string legacyName = ManualName(objectId, materialId, fullPath, hash);
        var matches = new List<SavedManualRecognition>();
        foreach (var candidate in Directory.EnumerateFiles(directory, Path.GetFileNameWithoutExtension(legacyName) + "*.json"))
        {
            token.ThrowIfCancellationRequested();
            var entry = Read<ManualResult>(candidate);
            if (entry?.Result is not { } result || entry.ObjectId != objectId || entry.MaterialId != materialId ||
                !string.Equals(result.Source.Sha256, hash, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFullPath(result.Source.Path), fullPath, StringComparison.OrdinalIgnoreCase))
                continue;
            bool legacy = Path.GetFileName(candidate) == legacyName;
            if (!legacy && Path.GetFileName(candidate) != ManualName(objectId, materialId, fullPath, hash, result.Id))
                throw new InvalidDataException("Номер сохранённого результата не совпадает с именем записи.");
            matches.Add(new(result, entry.SavedAt ?? File.GetLastWriteTimeUtc(candidate), legacy));
        }
        return matches.OrderByDescending(item => item.SavedAt).ThenBy(item => item.Legacy)
            .DistinctBy(item => item.Result.Id).ToArray();
    }

    public IDisposable? TryOwnManualSource(Guid objectId, Guid? materialId, string path) =>
        RecognitionStorageLock.TryAcquire(Path.Combine(directory, ManualName(objectId, materialId, path, "") + ".lock"));

    public sealed record DetailCleanup(long RemovedBytes, int Compacted, int Deferred, int Failed);

    public long DetailedBytes() => DetailPaths().Sum(path => new FileInfo(path).Length);

    /// <summary>Compacts detailed page text only after all of the original pages were reviewed
    /// and the import is still present in the committed object.</summary>
    public DetailCleanup CleanupDetails(DateTimeOffset? olderThan, IReadOnlyDictionary<Guid, string> committedDocuments)
    {
        long removedBytes = 0;
        int compacted = 0, deferred = 0, failed = 0;
        HashSet<(Guid Id, string Hash, int Pages)> completed;
        try { completed = ReviewedSources(committedDocuments); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return new(0, 0, 0, 1); }
        foreach (var path in DetailPaths())
        {
            try
            {
                if (olderThan is { } cutoff && File.GetLastWriteTimeUtc(path) >= cutoff.UtcDateTime) continue;
                long before = new FileInfo(path).Length;
                bool changed = Path.GetFileName(path).StartsWith("job-", StringComparison.Ordinal)
                    ? CompactJob(path, completed) : CompactManual(path, completed);
                if (!changed) { deferred++; continue; }
                compacted++;
                removedBytes += Math.Max(0, before - new FileInfo(path).Length);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { failed++; }
        }
        return new(removedBytes, compacted, deferred, failed);
    }

    private IEnumerable<string> DetailPaths()
    {
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return [];
        return Directory.EnumerateFiles(directory, "*.json").Where(path =>
            (Path.GetFileName(path).StartsWith("job-", StringComparison.Ordinal) ||
             Path.GetFileName(path).StartsWith("manual-", StringComparison.Ordinal)) &&
            !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    }

    private HashSet<(Guid Id, string Hash, int Pages)> ReviewedSources(IReadOnlyDictionary<Guid, string> committedDocuments)
    {
        if (!Directory.Exists(directory) || committedDocuments.Count == 0) return [];
        return Directory.EnumerateFiles(directory, "import-*.json")
            .Select(Read<RecognitionImport>).OfType<RecognitionImport>()
            .GroupBy(entry => entry.DocumentId).Select(group => group.MaxBy(entry => entry.At)!)
            .Where(entry => entry.Applied && committedDocuments.TryGetValue(entry.DocumentId, out var sha) && sha == entry.Sha256)
            .SelectMany(entry => entry.Pages.GroupBy(page => (page.JobId, page.Sha256)))
            .Where(group => group.Select(page => page.Page).Order().SequenceEqual(Enumerable.Range(1, group.Count())))
            .Select(group => (group.Key.JobId, group.Key.Sha256, group.Count())).ToHashSet();
    }

    private bool CompactJob(string path, HashSet<(Guid Id, string Hash, int Pages)> completed)
    {
        if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).AsSpan(4), "N", out var id)) return false;
        using var owner = TryOwnJob(id);
        if (owner is null) return false;
        using var snapshot = LockJobSnapshots();
        var job = ReadJob(path);
        if (job is not { State: RecognitionJobState.Ready, Result: { } result } ||
            Compact(result, completed) is not { } revised) return false;
        WriteAtomic(path, job with { Result = revised });
        return true;
    }

    private bool CompactManual(string path, HashSet<(Guid Id, string Hash, int Pages)> completed)
    {
        var entry = Read<ManualResult>(path);
        if (entry is null) return false;
        using var source = TryOwnManualSource(entry.ObjectId, entry.MaterialId, entry.Result.Source.Path);
        if (source is null) return false;
        using var owner = RecognitionStorageLock.TryAcquire(path + ".lock");
        if (owner is null || Read<ManualResult>(path) is not { } current ||
            Compact(current.Result, completed) is not { } revised) return false;
        WriteAtomic(path, current with { Result = revised, SavedAt = current.SavedAt ?? File.GetLastWriteTimeUtc(path) });
        return true;
    }

    private static RecognitionResult? Compact(RecognitionResult result, HashSet<(Guid Id, string Hash, int Pages)> completed)
    {
        if (!completed.Contains((result.Id, result.Source.Sha256, result.Pages.Count)) ||
            result.Pages.All(page => page.Blocks.Count == 0 && page.NumberReadings is not { Count: > 0 })) return null;
        return result with { Pages = result.Pages.Select(page => page with { Blocks = [],
            NumberReadings = null }).ToArray(), DetailsRemoved = true };
    }

    private static string ManualName(Guid objectId, Guid? materialId, string path, string hash, Guid? resultId = null)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"{objectId:N}|{materialId:N}|{Path.GetFullPath(path).ToUpperInvariant()}|{hash.ToUpperInvariant()}"));
        return $"manual-{Convert.ToHexString(key)}{(resultId is { } id ? $"-{id:N}" : "")}.json";
    }

    public IDisposable? TryOwnBatch(Guid id) =>
        RecognitionStorageLock.TryAcquire(Path.Combine(directory, $"batch-{id:N}.lock"));

    public void SaveBatch(MaterialRecognitionBatch batch) => SaveBatch(batch, false);

    internal void SaveBatch(MaterialRecognitionBatch batch, bool isolatedCopy)
    {
        ValidateBatch(batch);
        string name = $"batch-{batch.Id:N}.json";
        using var gate = isolatedCopy ? null : RecognitionStorageLock.Acquire(Path.Combine(directory, name + ".lock"));
        if (ReadBatch(Path.Combine(directory, name)) is { } existing &&
            (existing.ContractVersion != 1 || batch.ContractVersion != 1 ||
             existing.ObjectId != batch.ObjectId || existing.LibraryStoreId != batch.LibraryStoreId))
            throw new InvalidDataException("Пакет уже существует.");
        // v2 has an immutable index. Import -> target and all subsequent transitions replace just one row.
        Write(name, batch.ContractVersion == 1 ? batch : batch with { Targets = [], PendingImports = null });
    }

    private static bool IsSha256(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    private static bool SafeName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        !name.Contains('/') && !name.Contains('\\') && !name.Any(char.IsControl);

    private static bool Valid(MaterialRecognitionTarget? item) => item is not null &&
        item.JobId != Guid.Empty && item.MaterialId != Guid.Empty && item.DocumentId != Guid.Empty &&
        item.VersionId != Guid.Empty && IsSha256(item.Sha256) && IsSha256(item.Baseline) &&
        (item.OriginalName is null || SafeName(item.OriginalName));

    private static bool Valid(MaterialRecognitionImport? item) => item is not null &&
        item.Id != Guid.Empty && item.MaterialId != Guid.Empty && SafeName(item.OriginalName) && IsSha256(item.Sha256);

    private static void ValidateBatch(MaterialRecognitionBatch batch)
    {
        var pending = batch.PendingImports ?? [];
        if (batch.ContractVersion is not (1 or 2) || batch.Id == Guid.Empty || batch.ObjectId == Guid.Empty ||
            batch.LibraryStoreId == Guid.Empty || batch.Targets is null ||
            batch.Targets.Any(t => !Valid(t)) || pending.Any(p => !Valid(p)) ||
            batch.Targets.Select(t => t.JobId).Concat(pending.Select(p => p.Id)).Distinct().Count() != batch.Targets.Length + pending.Length ||
            batch.ContractVersion == 1 && (batch.Items is not null || batch.PolicyRevision is not null || batch.RouteFingerprint is not null) ||
            batch.RouteFingerprint is not null && (!IsSha256(batch.RouteFingerprint) || batch.PolicyRevision is null) ||
            batch.ContractVersion == 2 && (batch.Scope is not { } scope || !Enum.IsDefined(scope) ||
                batch.CloudConsentId is not null || batch.PolicyRevision == Guid.Empty ||
                batch.Items is not { Length: > 0 } items ||
                items.Where((row, i) => row is null || row.JobId == Guid.Empty || row.MaterialId == Guid.Empty ||
                    row.SequenceNumber != i + 1 || !SafeName(row.OriginalName)).Any() ||
                items.Select(row => row.JobId).Distinct().Count() != items.Length))
            throw new InvalidDataException("Недопустимый состав или версия пакета распознавания.");
    }

    public IReadOnlyList<string> BatchDiagnostics { get; private set; } = [];

    public IReadOnlyList<MaterialRecognitionBatch> ReadBatches()
    {
        var problems = new List<string>();
        var batches = new List<MaterialRecognitionBatch>();
        if (!Directory.Exists(directory))
        {
            BatchDiagnostics = [];
            return [];
        }
        foreach (var path in Directory.EnumerateFiles(directory, "batch-*.json"))
        {
            try
            {
                if (ReadBatch(path) is not { } batch) continue;
                var targets = batch.Targets.ToList();
                var imports = (batch.PendingImports ?? []).ToList();
                foreach (var item in batch.Items ?? batch.Targets.Select((t, i) =>
                    new MaterialRecognitionItem(t.JobId, i + 1, t.MaterialId, t.OriginalName ?? "")).ToArray())
                {
                    try
                    {
                        var state = ReadCheckpoint(item.JobId);
                        if (batch.ContractVersion == 1)
                        {
                            if (state.BatchId is not null) throw new InvalidDataException();
                            continue;
                        }
                        if (state.BatchId != batch.Id ||
                            state.Import is { } p && (p.MaterialId != item.MaterialId || p.OriginalName != item.OriginalName) ||
                            state.Target is { } t && (t.MaterialId != item.MaterialId || t.OriginalName != item.OriginalName) ||
                            state.Report is { } r && (r.SequenceNumber != item.SequenceNumber || r.OriginalName != item.OriginalName))
                            throw new InvalidDataException();
                        if (state.Target is { } target) targets.Add(target);
                        if (state.Import is { } import) imports.Add(import);
                    }
                    catch (Exception e) when (Damaged(e))
                    {
                        problems.Add($"Пакет {batch.Id:N}, строка {item.SequenceNumber}: состояние недоступно.");
                    }
                }
                batches.Add(batch.ContractVersion == 1 ? batch : batch with { Targets = targets.ToArray(), PendingImports = imports.ToArray() });
            }
            catch (Exception e) when (Damaged(e))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                problems.Add(name.Length >= 6 && Guid.TryParseExact(name.AsSpan(6), "N", out var id)
                    ? $"Пакет {id:N} повреждён или несовместим." : "Неизвестный манифест распознавания.");
            }
        }
        BatchDiagnostics = problems;
        return batches.OrderBy(b => b.Created).ToArray();
    }

    private static bool Damaged(Exception error) =>
        error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException;

    private static MaterialRecognitionBatch? ReadBatch(string path)
    {
        if (Read<MaterialRecognitionBatch>(path) is not { } batch) return null;
        ValidateBatch(batch);
        if ($"batch-{batch.Id:N}.json" != Path.GetFileName(path) ||
            batch.ContractVersion == 2 && (batch.Targets.Length != 0 || batch.PendingImports is not null))
            throw new InvalidDataException("Манифест распознавания повреждён.");
        return batch;
    }

    private static void ValidateCheckpoint(Guid id, MaterialRecognitionCheckpoint state)
    {
        if (id == Guid.Empty || state.JobId != id || !Enum.IsDefined(state.Progress) || state.Attempts < 0 ||
            state.BatchId == Guid.Empty || state.ResultId == Guid.Empty ||
            state.AppliedFingerprint is not null && !IsSha256(state.AppliedFingerprint) ||
            state.ApplicationFields?.Any(field => !Enum.IsDefined(field)) == true ||
            state.SourceSha256 is not null && !IsSha256(state.SourceSha256) ||
            state.PdfName is not null && (!SafeName(state.PdfName) || !MaterialAttachmentSourceExtensions.IsPdf(state.PdfName)) ||
            (state.DraftId is null) != (state.DraftStamp is null) || state.DraftId == Guid.Empty ||
            state.DraftStamp is not null && !IsSha256(state.DraftStamp) ||
            state.ConverterVersion is { } converter && (!SafeName(converter) || converter.Length > 128) ||
            state.Import is { } p && (state.BatchId is null || !Valid(p) || p.Id != id || state.Target is not null) ||
            state.Target is { } t && (state.BatchId is null || !Valid(t) || t.JobId != id) ||
            state.Target is not null && state.Progress == MaterialRecognitionProgress.Finished &&
                (state.ResultId is null || state.AppliedFingerprint is null) ||
            state.Report is { } r && (r.JobId != id || !SafeName(r.OriginalName) || r.SafeReason is not null ||
                r.PdfVersionName is not null && !SafeName(r.PdfVersionName) ||
                !Enum.IsDefined(r.ImportOutcome) || !Enum.IsDefined(r.AnalysisOutcome) || !Enum.IsDefined(r.PersistenceState) ||
                !Enum.IsDefined(r.AnalysisChannel) || !Enum.IsDefined(r.Stage) || !Enum.IsDefined(r.FieldsSaveOutcome) ||
                !Enum.IsDefined(r.AvailableAction) || !Enum.IsDefined(r.PreparationFailure) || !Enum.IsDefined(r.PersistenceFailure) ||
                state.Target is { } linked && (r.DocumentId != linked.DocumentId || r.VersionId != linked.VersionId ||
                    r.PdfSha256 != linked.Sha256)) ||
            state.Progress is MaterialRecognitionProgress.ResultReady or MaterialRecognitionProgress.Applying && state.ResultId is null ||
            state.Progress == MaterialRecognitionProgress.Pending && (state.Attempts != 0 || state.ResultId is not null))
            throw new InvalidDataException("Состояние задания распознавания повреждено.");
    }

    public MaterialRecognitionCheckpoint ReadCheckpoint(Guid id)
    {
        var state = Read<MaterialRecognitionCheckpoint>(Path.Combine(directory, $"target-{id:N}.json"))
            ?? new(id, MaterialRecognitionProgress.Pending);
        ValidateCheckpoint(id, state);
        return state;
    }

    public void SaveCheckpoint(MaterialRecognitionCheckpoint checkpoint) => SaveCheckpoint(checkpoint, false);

    internal void SaveCheckpoint(MaterialRecognitionCheckpoint checkpoint, bool isolatedCopy)
    {
        var id = checkpoint.JobId;
        ValidateCheckpoint(id, checkpoint);
        string name = $"target-{id:N}.json";
        using var gate = isolatedCopy ? null : RecognitionStorageLock.Acquire(Path.Combine(directory, name + ".lock"));
        if (Read<MaterialRecognitionCheckpoint>(Path.Combine(directory, name)) is { } previous)
        {
            ValidateCheckpoint(id, previous);
            if (previous.BatchId != checkpoint.BatchId || previous.Target is not null && previous.Target != checkpoint.Target ||
                previous.BatchId is not null && (previous.Attempts > checkpoint.Attempts ||
                    previous.ResultId is not null && previous.ResultId != checkpoint.ResultId ||
                    previous.Target is not null && previous.Progress == MaterialRecognitionProgress.Finished && previous.Progress != checkpoint.Progress))
                throw new InvalidDataException("Задание изменилось.");
        }
        Write(name, checkpoint);
    }

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Запись распознавания расположена по файловой ссылке.");
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("Запись распознавания повреждена.");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public void RecordImport(RecognitionImport entry) => Write($"import-{Guid.NewGuid():N}.json", entry);
    public void Record(CloudOperation operation) => Write($"cloud-{operation.Id:N}.json", operation);

    public bool TryRecordPending(CloudOperation operation, bool allowReuseBlocked = false)
    {
        if (operation.Id == Guid.Empty)
            throw new ArgumentException("Идентификатор попытки обязателен.", nameof(operation));
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, $"cloud-{operation.Id:N}.json");
        if (new FileInfo(destination).LinkTarget is not null ||
            File.Exists(destination) && File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Запись распознавания расположена по файловой ссылке.");

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(operation with { Pending = true });
        try
        {
            using var stream = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (stream.Length > 0)
            {
                CloudOperation? existing;
                try { existing = JsonSerializer.Deserialize<CloudOperation>(stream); }
                catch (JsonException) { return false; }

                bool canReuseBlocked = allowReuseBlocked && existing is
                {
                    Pending: false,
                    Dispatched: false,
                    Failure: CloudFailure.AutomaticAttemptExists,
                    Response: null,
                    Usage: null
                } && existing.Id == operation.Id;
                if (!canReuseBlocked)
                    return false;
                stream.Position = 0;
                stream.SetLength(0);
            }
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 or 11)
        {
            return false;
        }
    }
    public void RecordAutomatic(AutomaticRecognitionEntry entry) => Write($"auto-{entry.DocumentId:N}-{entry.Id:N}.json", entry);

    public void RecordAttachmentFailure(Guid materialId, bool readingSource, Exception error) =>
        Write($"attachment-{Guid.NewGuid():N}.json", new
        {
            At = DateTimeOffset.UtcNow, MaterialId = materialId,
            Stage = readingSource ? "ReadSource" : "SaveOriginal", Error = error.GetType().Name, error.HResult
        });

    public IAutomaticAttemptLease Reserve(string key, CloudOperation operation, bool retry)
    {
        ValidateKey(key);
        Directory.CreateDirectory(directory);
        string name = $"request-{key}.json";
        string path = Path.Combine(directory, name);
        var gate = RecognitionStorageLock.TryAcquire(path + ".lock");
        if (gate is null)
            return new AttemptLease(null, ReadAttempt(path) ?? new(operation, AutomaticCloudState.Pending, RequestKey: key), null);
        try
        {
            var existing = ReadAttempt(path);
            bool safeRetry = existing is
            {
                State: AutomaticCloudState.Failed,
                Operation.Response: null,
                Operation.Dispatched: not true,
                Operation.Failure: CloudFailure.UnknownPrice or CloudFailure.BudgetExceeded or CloudFailure.CloudBusy or
                    CloudFailure.PriceChanged or CloudFailure.BudgetUnavailable
            } || existing is
            {
                State: AutomaticCloudState.Failed,
                Operation.Response: null,
                Operation.Dispatched: false,
                Operation.Failure: CloudFailure.ConsentRevoked
            };
            bool sameAttemptBlocked = existing is not null && existing.Operation.Id == operation.Id &&
                !(retry && existing is
                {
                    State: AutomaticCloudState.Failed,
                    Operation:
                    {
                        Pending: false,
                        Dispatched: false,
                        Failure: CloudFailure.AutomaticAttemptExists,
                        Response: null,
                        Usage: null
                    }
                });
            if (existing is not null && (sameAttemptBlocked || (!retry && !safeRetry) || existing.State == AutomaticCloudState.Succeeded))
            {
                gate.Dispose();
                return new AttemptLease(null, existing, null);
            }
            var pending = new AutomaticCloudAttempt(operation with { Pending = true }, AutomaticCloudState.Pending, RequestKey: key);
            Write(name, pending);
            return new AttemptLease(gate, pending, outcome => Write(name, outcome));
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    public AutomaticCloudAttempt? ReadAutomaticAttempt(string key)
    {
        ValidateKey(key);
        try { return ReadAttempt(Path.Combine(directory, $"request-{key}.json")); }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void ValidateKey(string key)
    {
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Некорректный ключ попытки.", nameof(key));
    }

    private static AutomaticCloudAttempt? ReadAttempt(string path)
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<AutomaticCloudAttempt>(file)
                ?? throw new InvalidDataException("Не удалось прочитать резервирование распознавания.");
        }
        catch (FileNotFoundException) { return null; }
    }

    private sealed class AttemptLease(FileStream? initialGate, AutomaticCloudAttempt attempt,
        Action<AutomaticCloudAttempt>? persist) : IAutomaticAttemptLease
    {
        private readonly object _sync = new();
        private FileStream? _gate = initialGate;
        private bool _completed;
        public AutomaticCloudAttempt Attempt { get; } = attempt;
        public bool OwnsReservation { get { lock (_sync) return _gate is not null; } }
        public void Complete(AutomaticCloudAttempt outcome)
        {
            lock (_sync)
            {
                if (_gate is null || outcome.Operation.Id != Attempt.Operation.Id)
                    throw new InvalidOperationException("Резервирование принадлежит другой попытке.");
                if (_completed) return;
                persist!(outcome);
                _completed = true;
            }
        }
        public void Dispose()
        {
            lock (_sync)
            {
                _gate?.Dispose();
                _gate = null;
            }
        }
    }

    public IReadOnlyList<AutomaticRecognitionEntry> ReadAutomatic(Guid documentId)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, $"auto-{documentId:N}-*.json").Select(path =>
        {
            if (Read<AutomaticRecognitionEntry>(path) is not { } entry || entry.DocumentId != documentId ||
                entry.Id == Guid.Empty || Path.GetFileName(path) != $"auto-{documentId:N}-{entry.Id:N}.json" ||
                !Enum.IsDefined(entry.Status) || entry.Fields is null || entry.Pages is null)
                throw new InvalidDataException("Не удалось прочитать историю распознавания.");
            return entry;
        }).OrderByDescending(entry => entry.At).ToArray();
    }

    private void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(directory);
        WriteAtomic(Path.Combine(directory, name), value);
    }

    internal static void WriteAtomic<T>(string destination, T value, Func<IDisposable>? lockPublish = null)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            using var gate = lockPublish?.Invoke();
            try { ReplaceSnapshot(temporary, destination); }
            catch (FileNotFoundException)
            {
                try { File.Move(temporary, destination); }
                catch (IOException) when (File.Exists(destination))
                { ReplaceSnapshot(temporary, destination); }
            }
        }
        finally { File.Delete(temporary); }
    }

    private static void ReplaceSnapshot(string temporary, string destination)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int unableToRemoveReplaced = unchecked((int)0x80070497);
        var started = Stopwatch.GetTimestamp();
        int delay = 25;
        while (true)
        {
            try
            {
                File.Replace(temporary, destination, destinationBackupFileName: null);
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() &&
                error.HResult is sharingViolation or unableToRemoveReplaced &&
                Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1) &&
                File.Exists(temporary) && File.Exists(destination))
            {
                // ReplaceFile leaves both names in place for these errors. A reader can
                // close its handle and let the same flushed snapshot be published atomically.
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 100);
            }
        }
    }
}
