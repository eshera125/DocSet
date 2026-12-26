using DocSet.Application.AI;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

/// <summary>Ожидаемая цель замены существующего вложения материала.</summary>
public sealed record AttachmentReplacementTarget(
    Guid DocumentId,
    Guid? ExpectedVersionId,
    string? ExpectedFilePath,
    string? ExpectedFileHash);

/// <summary>Упорядоченный элемент входной выборки с глобальной нумерацией <c>1..N</c> и номером чанка.</summary>
public sealed record AttachmentInputItem(
    int SequenceNumber,
    int ChunkIndex,
    string SourcePath,
    string OriginalName);

/// <summary>
/// Зафиксированный вход единого сценария прикрепления/замены файлов материала (одиночного и пакетного).
/// Фиксирует сессию, объект, библиотеку, область, материал, порядок входов и ожидаемую цель замены до первого <c>await</c>.
/// </summary>
public sealed record AttachmentRequest(
    Guid SessionId,
    Guid ObjectId,
    Guid LibraryStoreId,
    MaterialDocumentScope Scope,
    Guid MaterialId,
    IReadOnlyList<string> SourcePaths,
    AttachmentReplacementTarget? Replacement = null,
    Guid? BatchId = null,
    int ChunkSize = RecognitionLimits.MaxFiles)
{
    internal AttachmentInputItem? Input { get; init; }

    public void Validate()
    {
        if (SessionId == Guid.Empty)
            throw new ArgumentException("Идентификатор сессии обязателен.", nameof(SessionId));
        if (!Enum.IsDefined(Scope))
            throw new ArgumentOutOfRangeException(nameof(Scope), "Неизвестная область документа материала.");
        if (MaterialId == Guid.Empty)
            throw new ArgumentException("Идентификатор целевого материала обязателен.", nameof(MaterialId));
        if (SourcePaths is null)
            throw new ArgumentNullException(nameof(SourcePaths));
        if (ChunkSize is < 1 or > RecognitionLimits.MaxFiles)
            throw new ArgumentOutOfRangeException(nameof(ChunkSize),
                $"Размер чанка должен быть от 1 до {RecognitionLimits.MaxFiles}.");
        if (Replacement is not null)
        {
            if (Replacement.DocumentId == Guid.Empty)
                throw new ArgumentException("Идентификатор заменяемого документа обязателен.", nameof(Replacement));
            if (SourcePaths.Count != 1)
                throw new ArgumentException("Замена вложения допускает ровно один входной файл.", nameof(SourcePaths));
        }
    }

    /// <summary>
    /// Делит <see cref="SourcePaths"/> на последовательные чанки размером не более <see cref="ChunkSize"/> (по умолчанию 100),
    /// сохраняя сквозную нумерацию <c>1..N</c> без потери хвоста.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<AttachmentInputItem>> PlanChunks()
    {
        Validate();
        if (SourcePaths.Count == 0)
            return Array.Empty<IReadOnlyList<AttachmentInputItem>>();

        var chunks = new List<IReadOnlyList<AttachmentInputItem>>();
        int chunkIndex = 0;
        for (int offset = 0; offset < SourcePaths.Count; offset += ChunkSize)
        {
            chunkIndex++;
            int count = Math.Min(ChunkSize, SourcePaths.Count - offset);
            var chunk = new AttachmentInputItem[count];
            for (int i = 0; i < count; i++)
            {
                string path = SourcePaths[offset + i] ?? string.Empty;
                chunk[i] = new AttachmentInputItem(
                    offset + i + 1,
                    chunkIndex,
                    path,
                    MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path));
            }
            chunks.Add(Array.AsReadOnly(chunk));
        }

        return Array.AsReadOnly(chunks.ToArray());
    }
}

public enum MaterialAttachmentBindOutcome
{
    Attached = 0,
    Duplicate,
    TargetInvalid,
    Failed
}

public sealed record MaterialAttachmentBindResult(
    MaterialAttachmentBindOutcome Outcome,
    Guid? DocumentId = null,
    Guid? VersionId = null,
    string? ManagedPdfPath = null,
    string? BaselineFingerprint = null,
    string? ExistingDocumentSummary = null,
    string? SafeDetail = null,
    string? VerifiedPdfSha256 = null);

/// <summary>Узкий порт импорта подготовленного PDF в управляемое хранилище и привязки к материалу.</summary>
public interface IMaterialAttachmentStore
{
    bool IsTargetContextValid(AttachmentRequest request);

    Task<MaterialAttachmentBindResult> ImportAndAttachAsync(
        AttachmentRequest request,
        Guid batchId,
        Guid jobId,
        PreparedMaterialPdf prepared,
        CancellationToken cancellationToken = default);
}

/// <summary>Прикреплённый документ чанка, ожидающий подтверждения сохранения/черновика и последующего анализа.</summary>
public sealed record MaterialAttachedItem(
    int SequenceNumber,
    int ChunkIndex,
    Guid JobId,
    Guid DocumentId,
    Guid VersionId,
    string ManagedPdfPath,
    string OriginalName,
    string PdfVersionName,
    string SourceSha256,
    string PdfSha256,
    bool WasConverted,
    int PageCount,
    string? BaselineFingerprint = null);

/// <summary>Подтверждённое состояние долговечности конкретного документа на диске.</summary>
public enum MaterialPersistenceState
{
    None = 0,
    ConfirmedSaved,
    ConfirmedDraft,
    Unconfirmed
}

/// <summary>Типизированная классификация отказа подтверждения сохранения рабочего набора или черновика.</summary>
public enum MaterialPersistenceFailureKind
{
    None = 0,
    UnrelatedValidationBlocked,
    RevisionConflict,
    SaveFailed,
    SaveException,
    DraftNotVerified,
    DraftException,
    ProofMismatch,
    DuplicateOriginalNotPersisted
}

/// <summary>Доказательство сохранения или восстанавливаемого черновика для конкретного документа и версии.</summary>
public sealed record MaterialDocumentPersistenceProof(
    Guid DocumentId,
    Guid VersionId,
    string VerifiedPdfSha256,
    MaterialPersistenceState State,
    bool FolderCopyWarning = false,
    string? SafeReason = null);

public enum MaterialWorkingSetSaveStatus
{
    Saved = 0,
    NoChanges,
    UnrelatedValidationBlocked,
    RevisionConflict,
    Failed
}

public sealed record MaterialWorkingSetSaveResult(
    MaterialWorkingSetSaveStatus Status,
    IReadOnlyDictionary<Guid, MaterialDocumentPersistenceProof> PerDocumentProof,
    IReadOnlyList<string>? FolderProjectionWarnings = null,
    string? SafeReason = null);

/// <summary>Типизированный результат записи и перечитывания черновика (вместо void-автосохранения).</summary>
public sealed record MaterialWorkingSetDraftResult(
    bool IsVerified,
    Guid? DraftId,
    string? DraftStamp,
    IReadOnlyDictionary<Guid, MaterialDocumentPersistenceProof> PerDocumentProof,
    string? SafeReason = null);

/// <summary>Узкие порты штатного сохранения рабочего набора и проверяемого черновика.</summary>
public interface IMaterialWorkingSetPersistence
{
    Task<MaterialWorkingSetSaveResult> SaveWorkingSetAsync(
        AttachmentRequest request,
        IReadOnlyList<MaterialAttachedItem> attachedItems,
        CancellationToken cancellationToken = default);

    Task<MaterialWorkingSetDraftResult> WriteVerifiedDraftAsync(
        AttachmentRequest request,
        IReadOnlyList<MaterialAttachedItem> attachedItems,
        CancellationToken cancellationToken = default);
}

public enum MaterialAnalysisChannel
{
    None = 0,
    Local,
    Api,
    Cache
}

/// <summary>Взаимоисключающие исходы анализа для каждой из N строк отчёта.</summary>
public enum MaterialAnalysisOutcome
{
    NotRun = 0,
    Full,
    Partial,
    NeedsReview,
    Error,
    Cancelled,
    Unknown
}

public enum MaterialFieldsSaveOutcome
{
    NotApplicable = 0,
    Saved,
    DeferredToDraft,
    BlockedOrFailed
}

public enum MaterialRowAction
{
    None = 0,
    OpenHistory,
    SaveAndApply,
    RetryPreparation,
    RetryAnalysis,
    RepairFolderCopy,
    ViewDuplicate
}

public sealed record MaterialDocumentAnalysisRequest(
    Guid BatchId,
    Guid JobId,
    Guid ObjectId,
    Guid LibraryStoreId,
    MaterialDocumentScope Scope,
    Guid MaterialId,
    Guid DocumentId,
    Guid VersionId,
    string ManagedPdfPath,
    string PdfSha256,
    string SourceSha256,
    MaterialPersistenceState PersistenceState,
    AiAccessSnapshot PolicySnapshot,
    bool AllowApiForThisItem,
    Action? OnApiTransportStarted = null,
    Func<bool>? CanDispatch = null);

public sealed record MaterialDocumentAnalysisResult(
    MaterialAnalysisOutcome Outcome,
    MaterialAnalysisChannel Channel,
    MaterialFieldsSaveOutcome FieldsSaveOutcome,
    bool ApiRequestSent = false,
    bool StopRemainingApiRequests = false,
    CloudFailure? ApiStopReason = null,
    string? SafeDetail = null,
    MaterialRowAction SuggestedAction = MaterialRowAction.None,
    AutomaticRecognitionEntry? Entry = null);

/// <summary>Узкий порт анализа одного подтверждённого документа по его управляемому PDF.</summary>
public interface IMaterialDocumentAnalyzer
{
    Task<MaterialDocumentAnalysisResult> AnalyzeAsync(
        MaterialDocumentAnalysisRequest request,
        CancellationToken cancellationToken = default);
}

public enum MaterialAttachmentStage
{
    NotStarted = 0,
    Preparing,
    Importing,
    ConfirmingPersistence,
    Analyzing,
    Completed
}

/// <summary>Взаимоисключающие исходы импорта для каждой из N строк отчёта.</summary>
public enum MaterialImportOutcome
{
    Saved = 0,
    Draft,
    Duplicate,
    Failed,
    CancelledOrNotStarted
}

public enum MaterialAttachmentBatchStatus
{
    Completed = 0,
    Warning,
    Failed,
    Cancelled
}

public sealed record MaterialAttachmentProgress(
    MaterialAttachmentStage Stage,
    int CurrentIndex,
    int TotalCount,
    int ChunkIndex,
    int ChunkCount,
    string? CurrentOriginalName = null);

public sealed record MaterialAttachmentRowReport(
    int SequenceNumber,
    int ChunkIndex,
    Guid? JobId,
    string OriginalName,
    string? PdfVersionName,
    string? SourceSha256,
    string? PdfSha256,
    bool WasConverted,
    int? PageCount,
    Guid? DocumentId,
    Guid? VersionId,
    MaterialAttachmentStage Stage,
    MaterialImportOutcome ImportOutcome,
    MaterialPersistenceState PersistenceState,
    MaterialAnalysisChannel AnalysisChannel,
    MaterialAnalysisOutcome AnalysisOutcome,
    MaterialFieldsSaveOutcome FieldsSaveOutcome,
    bool ApiRequestSent,
    bool HasFolderProjectionWarning,
    MaterialPdfPreparationFailureKind PreparationFailure,
    string? SafeReason,
    MaterialRowAction AvailableAction,
    MaterialPersistenceFailureKind PersistenceFailure = MaterialPersistenceFailureKind.None);

/// <summary>
/// Структурированная сводка пакетного/одиночного прикрепления.
/// Гарантирует инвариант ровно <c>N</c> строк, равенство суммы взаимоисключающих исходов импорта <c>N</c>,
/// равенство суммы исходов анализа <c>N</c> и отдельный учёт числа API-запросов (<see cref="ApiPostCount"/>).
/// </summary>
public sealed class MaterialAttachmentBatchReport
{
    public MaterialAttachmentBatchReport(
        Guid batchId,
        Guid sessionId,
        Guid objectId,
        Guid libraryStoreId,
        MaterialDocumentScope scope,
        Guid materialId,
        AiAccessSnapshot policySnapshot,
        MaterialAttachmentBatchStatus status,
        int chunkCount,
        IReadOnlyList<MaterialAttachmentRowReport> rows,
        IReadOnlyList<string> folderProjectionWarnings,
        bool apiStoppedEarly,
        CloudFailure? apiStopReason)
    {
        BatchId = batchId;
        SessionId = sessionId;
        ObjectId = objectId;
        LibraryStoreId = libraryStoreId;
        Scope = scope;
        MaterialId = materialId;
        PolicySnapshot = policySnapshot ?? throw new ArgumentNullException(nameof(policySnapshot));
        Status = status;
        ChunkCount = chunkCount;
        Rows = Array.AsReadOnly(rows.ToArray());
        FolderProjectionWarnings = Array.AsReadOnly(folderProjectionWarnings.ToArray());
        ApiStoppedEarly = apiStoppedEarly;
        ApiStopReason = apiStopReason;

        SavedCount = Rows.Count(r => r.ImportOutcome == MaterialImportOutcome.Saved);
        DraftCount = Rows.Count(r => r.ImportOutcome == MaterialImportOutcome.Draft);
        DuplicateCount = Rows.Count(r => r.ImportOutcome == MaterialImportOutcome.Duplicate);
        FailedCount = Rows.Count(r => r.ImportOutcome == MaterialImportOutcome.Failed);
        CancelledOrNotStartedCount = Rows.Count(r => r.ImportOutcome == MaterialImportOutcome.CancelledOrNotStarted);

        AnalysisFullCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.Full);
        AnalysisPartialCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.Partial);
        AnalysisNeedsReviewCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.NeedsReview);
        AnalysisErrorCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.Error);
        AnalysisCancelledCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.Cancelled);
        AnalysisUnknownCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.Unknown);
        AnalysisNotRunCount = Rows.Count(r => r.AnalysisOutcome == MaterialAnalysisOutcome.NotRun);

        ApiPostCount = Rows.Count(r => r.ApiRequestSent);

        Issues = Array.AsReadOnly(BuildIssues());
        Summary = BuildSummary();
    }

    public Guid BatchId { get; }
    public Guid SessionId { get; }
    public Guid ObjectId { get; }
    public Guid LibraryStoreId { get; }
    public MaterialDocumentScope Scope { get; }
    public Guid MaterialId { get; }
    public AiAccessSnapshot PolicySnapshot { get; }
    public MaterialAttachmentBatchStatus Status { get; }
    public int ChunkCount { get; }
    public IReadOnlyList<MaterialAttachmentRowReport> Rows { get; }
    public IReadOnlyList<string> FolderProjectionWarnings { get; }
    public bool ApiStoppedEarly { get; }
    public CloudFailure? ApiStopReason { get; }

    public int TotalCount => Rows.Count;
    public int SavedCount { get; }
    public int DraftCount { get; }
    public int DuplicateCount { get; }
    public int FailedCount { get; }
    public int CancelledOrNotStartedCount { get; }

    public int AnalysisFullCount { get; }
    public int AnalysisPartialCount { get; }
    public int AnalysisNeedsReviewCount { get; }
    public int AnalysisErrorCount { get; }
    public int AnalysisCancelledCount { get; }
    public int AnalysisUnknownCount { get; }
    public int AnalysisNotRunCount { get; }

    public int ApiPostCount { get; }
    public bool AlwaysShowReport => TotalCount > 0;
    public string Summary { get; }
    public IReadOnlyList<string> Issues { get; }

    private string[] BuildIssues()
    {
        var list = new List<string>();
        foreach (var row in Rows)
        {
            if (row.ImportOutcome == MaterialImportOutcome.Failed ||
                row.PersistenceState == MaterialPersistenceState.Unconfirmed ||
                row.AnalysisOutcome is MaterialAnalysisOutcome.Partial or MaterialAnalysisOutcome.Error or MaterialAnalysisOutcome.Unknown or MaterialAnalysisOutcome.NeedsReview ||
                row.FieldsSaveOutcome is MaterialFieldsSaveOutcome.BlockedOrFailed)
            {
                string detail = string.IsNullOrWhiteSpace(row.SafeReason)
                    ? DefaultIssueDetail(row)
                    : row.SafeReason;
                list.Add($"{row.SequenceNumber} · {row.OriginalName}: {detail}");
            }
        }

        foreach (string warning in FolderProjectionWarnings)
        {
            if (!string.IsNullOrWhiteSpace(warning))
                list.Add(warning.Trim());
        }

        return list.ToArray();
    }

    private static string DefaultIssueDetail(MaterialAttachmentRowReport row) =>
        row.AnalysisOutcome switch
        {
            MaterialAnalysisOutcome.Partial => "Частичное распознавание; требуется проверка реквизитов.",
            MaterialAnalysisOutcome.NeedsReview => "Требуется проверка результатов распознавания.",
            MaterialAnalysisOutcome.Unknown => "Исход анализа неизвестен; проверьте историю.",
            MaterialAnalysisOutcome.Error => "Ошибка анализа документа.",
            _ => row.ImportOutcome.ToString()
        };

    private string BuildSummary() =>
        $"Всего: {TotalCount}. Сохранено: {SavedCount}. В черновике: {DraftCount}. " +
        $"Дубликатов: {DuplicateCount}. Ошибок: {FailedCount}. Не начато/отменено: {CancelledOrNotStartedCount}. " +
        $"Запросов API: {ApiPostCount}.";
}

/// <summary>
/// Единый координатор прикрепления, нормализации PDF, подтверждения сохранения/черновика и анализа материалов.
/// Не зависит от WPF, SQLite, HTTP и секретов; все решения о допуске, чанках ≤100, политике и сводке N строк находятся в net10.0.
/// </summary>
public sealed partial class MaterialAttachmentWorkflow(
    IMaterialPdfPreparer preparer,
    IMaterialAttachmentStore store,
    IMaterialWorkingSetPersistence persistence,
    IMaterialDocumentAnalyzer analyzer,
    IAiAccess aiAccess)
{
    private readonly IMaterialPdfPreparer _preparer = preparer ?? throw new ArgumentNullException(nameof(preparer));
    private readonly IMaterialAttachmentStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IMaterialWorkingSetPersistence _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
    private readonly IMaterialDocumentAnalyzer _analyzer = analyzer ?? throw new ArgumentNullException(nameof(analyzer));
    private readonly IAiAccess _aiAccess = aiAccess ?? throw new ArgumentNullException(nameof(aiAccess));

    public MaterialAttachmentWorkflow(IMaterialPdfPreparer preparer, MaterialAttachmentSession editor,
        IMaterialDocumentAnalyzer analyzer, IAiAccess aiAccess) : this(preparer, editor, editor, analyzer, aiAccess) { }

    public async Task<MaterialAttachmentBatchReport> ExecuteAsync(
        AttachmentRequest request,
        IProgress<MaterialAttachmentProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        request = request with { SourcePaths = Array.AsReadOnly(request.SourcePaths.ToArray()) };

        Guid batchId = request.BatchId is { } explicitId && explicitId != Guid.Empty
            ? explicitId
            : Guid.NewGuid();

        // Снимок политики захватывается синхронно до первого await: включение API в середине локальной партии не отправляет её в сеть.
        var (initialSnapshot, policyUnavailable) = TryCaptureInitialSnapshot();
        var chunks = request.PlanChunks();

        if (chunks.Count == 0)
        {
            return new MaterialAttachmentBatchReport(
                batchId, request.SessionId, request.ObjectId, request.LibraryStoreId, request.Scope, request.MaterialId,
                initialSnapshot,
                policyUnavailable ? MaterialAttachmentBatchStatus.Warning : MaterialAttachmentBatchStatus.Completed,
                chunkCount: 0,
                rows: Array.Empty<MaterialAttachmentRowReport>(),
                folderProjectionWarnings: Array.Empty<string>(),
                apiStoppedEarly: policyUnavailable,
                apiStopReason: policyUnavailable ? (CloudFailure?)CloudFailure.Configuration : null);
        }

        int totalCount = request.SourcePaths.Count;
        var rows = new MaterialAttachmentRowReport?[totalCount];
        var folderWarnings = new List<string>();
        bool apiStoppedEarly = policyUnavailable;
        CloudFailure? apiStopReason = policyUnavailable ? (CloudFailure?)CloudFailure.Configuration : null;
        bool wasCancelled = false;

        var initialTargetCheck = TryCheckTargetContext(request);
        if (!initialTargetCheck.IsValid)
        {
            foreach (var chunk in chunks)
            {
                foreach (var item in chunk)
                {
                    rows[item.SequenceNumber - 1] = TargetFailure(item, initialTargetCheck);
                }
            }

            return BuildReport(batchId, request, initialSnapshot, chunks.Count, rows, folderWarnings,
                apiStoppedEarly, apiStopReason, wasCancelled: false);
        }

        using var run = _store is MaterialAttachmentSession editor
            ? new RecognitionRun(this, editor, request, batchId, initialSnapshot) : null;
        if (run is { Ready: false })
        {
            foreach (var item in chunks.SelectMany(chunk => chunk))
                rows[item.SequenceNumber - 1] = FailedRow(item, null, item.OriginalName, null, null, null, false,
                    null, MaterialAttachmentStage.Importing, "Журнал недоступен или занят. Восстановление не гарантировано.");
            return BuildReport(batchId, request, initialSnapshot, chunks.Count, rows, folderWarnings, true,
                CloudFailure.Unavailable, false);
        }
        var confirmedForAnalysis = new List<(MaterialAttachedItem Attached, MaterialDocumentPersistenceProof Proof)>();
        var batchAttachedKeys = new HashSet<BatchOriginalKey>();
        var batchAttachedDocIds = new HashSet<Guid>();
        var batchAttachedPdfShas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchOriginalOutcomes = new Dictionary<BatchOriginalKey, OriginalPersistenceOutcome>();
        var attachedInChunk = new List<MaterialAttachedItem>();
        var sameBatchDuplicatesInChunk = new List<PendingDuplicate>();

        // Фазы 1–2: подготовка, импорт и подтверждение сохранения/черновика для ВСЕХ чанков партии до начала анализа и первого POST.
        for (int chunkPos = 0; chunkPos < chunks.Count; chunkPos++)
        {
            var chunk = chunks[chunkPos];
            int chunkNumber = chunkPos + 1;

            if ((cancellationToken.IsCancellationRequested || wasCancelled) && attachedInChunk.Count == 0)
            {
                wasCancelled = true;
                FillCancelledTail(chunks, chunkPos, 0, rows);
                break;
            }

            // Фаза 1: подготовка и локальный импорт всех годных оригиналов чанка.
            for (int i = 0; i < chunk.Count; i++)
            {
                var item = chunk[i];

                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    FillCancelledTail(chunks, chunkPos, i, rows);
                    break;
                }

                var itemTargetCheck = TryCheckTargetContext(request);
                if (!itemTargetCheck.IsValid)
                {
                    rows[item.SequenceNumber - 1] = TargetFailure(item, itemTargetCheck);
                    continue;
                }

                progress?.Report(new MaterialAttachmentProgress(
                    MaterialAttachmentStage.Preparing, item.SequenceNumber, totalCount, chunkNumber, chunks.Count, item.OriginalName));

                MaterialPdfPreparationResult prepResult;
                try
                {
                    prepResult = await _preparer.PrepareAsync(item.SourcePath, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    FillCancelledTail(chunks, chunkPos, i, rows);
                    break;
                }
                catch (Exception ex) when (!IsCriticalException(ex))
                {
                    rows[item.SequenceNumber - 1] = FailedRow(
                        item,
                        jobId: null,
                        item.OriginalName,
                        pdfVersionName: null,
                        sourceSha256: null,
                        pdfSha256: null,
                        wasConverted: false,
                        pageCount: null,
                        MaterialAttachmentStage.Preparing,
                        ClassifyPreparationException(ex));
                    continue;
                }

                try
                {
                    if (!prepResult.IsSuccess || prepResult.Prepared is not { } prepared)
                    {
                        if (prepResult.FailureKind == MaterialPdfPreparationFailureKind.Cancelled &&
                            cancellationToken.IsCancellationRequested)
                        {
                            wasCancelled = true;
                            FillCancelledTail(chunks, chunkPos, i, rows);
                            break;
                        }

                        rows[item.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                            item.SequenceNumber,
                            item.ChunkIndex,
                            JobId: null,
                            prepResult.OriginalName,
                            PdfVersionName: null,
                            prepResult.SourceSha256,
                            PdfSha256: null,
                            WasConverted: false,
                            PageCount: null,
                            DocumentId: null,
                            VersionId: null,
                            MaterialAttachmentStage.Preparing,
                            MaterialImportOutcome.Failed,
                            MaterialPersistenceState.None,
                            MaterialAnalysisChannel.None,
                            MaterialAnalysisOutcome.NotRun,
                            MaterialFieldsSaveOutcome.NotApplicable,
                            ApiRequestSent: false,
                            HasFolderProjectionWarning: false,
                            prepResult.FailureKind,
                            prepResult.FailureMessage ?? "Не удалось подготовить файл.",
                            MaterialRowAction.RetryPreparation);
                        continue;
                    }

                    progress?.Report(new MaterialAttachmentProgress(
                        MaterialAttachmentStage.Importing, item.SequenceNumber, totalCount, chunkNumber, chunks.Count, prepared.OriginalName));

                    Guid jobId = run?.Items[item.SequenceNumber - 1].JobId ?? Guid.NewGuid();
                    MaterialAttachmentBindResult bind;
                    try
                    {
                        if (run is not null && prepared.WasConverted)
                            prepared = run.ReuseConversion(prepared);
                        bind = await _store.ImportAndAttachAsync(request with { Input = item },
                            batchId, jobId, prepared, cancellationToken);
                        if (bind.Outcome == MaterialAttachmentBindOutcome.Attached && bind.SafeDetail is { } warning)
                            folderWarnings.Add(warning);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        FillCancelledTail(chunks, chunkPos, i, rows);
                        break;
                    }
                    catch (Exception ex) when (!IsCriticalException(ex))
                    {
                        rows[item.SequenceNumber - 1] = FailedRow(
                            item,
                            jobId,
                            prepared.OriginalName,
                            prepared.VersionFileName,
                            prepared.SourceSha256,
                            prepared.PdfSha256,
                            prepared.WasConverted,
                            prepared.PageCount,
                            MaterialAttachmentStage.Importing,
                            ClassifyImportException(ex));
                        continue;
                    }

                    switch (bind.Outcome)
                    {
                        case MaterialAttachmentBindOutcome.Duplicate:
                            bool hasFullProof = HasConfirmedDuplicateProof(prepared, bind);
                            var sameBatchKey = hasFullProof
                                ? CreateBatchOriginalKey(bind.DocumentId!.Value, bind.VersionId!.Value, prepared.PdfSha256)
                                : default;
                            bool matchesCurrentBatchTriple = hasFullProof && batchAttachedKeys.Contains(sameBatchKey);
                            if (hasFullProof && !matchesCurrentBatchTriple && run is not null &&
                                !run.SavedDuplicate(jobId, bind.DocumentId!.Value, bind.VersionId!.Value, prepared.PdfSha256))
                            {
                                rows[item.SequenceNumber - 1] = BuildUnconfirmedDuplicateRow(item, prepared, bind);
                                break;
                            }

                            if (matchesCurrentBatchTriple)
                            {
                                sameBatchDuplicatesInChunk.Add(new PendingDuplicate(
                                    item,
                                    sameBatchKey,
                                    prepared.OriginalName,
                                    prepared.VersionFileName,
                                    prepared.SourceSha256,
                                    prepared.PdfSha256,
                                    prepared.WasConverted,
                                    prepared.PageCount,
                                    bind.DocumentId,
                                    bind.VersionId,
                                    bind.ExistingDocumentSummary,
                                    bind.SafeDetail));
                            }
                            else
                            {
                                bool referencesCurrentBatch =
                                    (bind.DocumentId is { } dupDocId && dupDocId != Guid.Empty && batchAttachedDocIds.Contains(dupDocId)) ||
                                    batchAttachedPdfShas.Contains(prepared.PdfSha256);

                                rows[item.SequenceNumber - 1] = referencesCurrentBatch
                                    ? BuildUnconfirmedDuplicateRow(item, prepared, bind)
                                    : BuildPriorBatchDuplicateRow(item, prepared, bind);
                            }
                            break;

                        case MaterialAttachmentBindOutcome.Attached:
                            if (bind.DocumentId is not { } docId || docId == Guid.Empty ||
                                bind.VersionId is not { } verId || verId == Guid.Empty ||
                                bind.VerifiedPdfSha256 is { } actual && !string.Equals(actual, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase) ||
                                string.IsNullOrWhiteSpace(bind.ManagedPdfPath) ||
                                string.Equals(bind.ManagedPdfPath, prepared.PdfPath, StringComparison.OrdinalIgnoreCase))
                            {
                                rows[item.SequenceNumber - 1] = FailedRow(
                                    item, jobId, prepared.OriginalName, prepared.VersionFileName,
                                    prepared.SourceSha256, prepared.PdfSha256, prepared.WasConverted, prepared.PageCount,
                                    MaterialAttachmentStage.Importing,
                                    "Хранилище не подтвердило постоянный путь и версию PDF.");
                            }
                            else
                            {
                                attachedInChunk.Add(new MaterialAttachedItem(
                                    item.SequenceNumber,
                                    item.ChunkIndex,
                                    jobId,
                                    docId,
                                    verId,
                                    bind.ManagedPdfPath,
                                    prepared.OriginalName,
                                    prepared.VersionFileName,
                                    prepared.SourceSha256,
                                    prepared.PdfSha256,
                                    prepared.WasConverted,
                                    prepared.PageCount,
                                    bind.BaselineFingerprint));
                                batchAttachedKeys.Add(CreateBatchOriginalKey(docId, verId, prepared.PdfSha256));
                                batchAttachedDocIds.Add(docId);
                                batchAttachedPdfShas.Add(prepared.PdfSha256);
                            }
                            break;

                        default:
                            rows[item.SequenceNumber - 1] = FailedRow(
                                item, jobId, prepared.OriginalName, prepared.VersionFileName,
                                prepared.SourceSha256, prepared.PdfSha256, prepared.WasConverted, prepared.PageCount,
                                MaterialAttachmentStage.Importing,
                                bind.SafeDetail ?? "Не удалось прикрепить подготовленный PDF к материалу.");
                            break;
                    }
                }
                finally
                {
                    TryDisposePreparedResult(prepResult);
                }
            }

            // One editor has one draft stamp. A later chunk must not invalidate earlier proofs.
            if (run is not null && !wasCancelled && chunkPos + 1 < chunks.Count) continue;

            // Фаза 2: подтверждение сохранения рабочего набора (или проверяемого черновика при несвязанной ошибке ввода).
            // Даже при отмене во время Фазы 1 уже прикреплённые в чанке оригиналы доводятся до непротиворечивого состояния на диске.
            var persistedProofs = new Dictionary<BatchOriginalKey, MaterialDocumentPersistenceProof>();
            var chunkFailureKind = MaterialPersistenceFailureKind.None;
            string? persistenceFailureReason = null;

            if (attachedInChunk.Count > 0)
            {
                progress?.Report(new MaterialAttachmentProgress(
                    MaterialAttachmentStage.ConfirmingPersistence,
                    attachedInChunk[^1].SequenceNumber,
                    totalCount,
                    chunkNumber,
                    chunks.Count));

                MaterialWorkingSetSaveResult? saveResult = null;
                try
                {
                    saveResult = await _persistence.SaveWorkingSetAsync(request, attachedInChunk, CancellationToken.None);
                }
                catch (Exception ex) when (!IsCriticalException(ex))
                {
                    chunkFailureKind = MaterialPersistenceFailureKind.SaveException;
                    persistenceFailureReason = ClassifySaveException(ex);
                }

                if (saveResult is not null)
                {
                    if (saveResult.FolderProjectionWarnings is { Count: > 0 })
                        folderWarnings.AddRange(saveResult.FolderProjectionWarnings);

                    persistenceFailureReason = saveResult.SafeReason;

                    if (saveResult.PerDocumentProof is not null)
                    {
                        foreach (var attached in attachedInChunk)
                        {
                            if (saveResult.PerDocumentProof.TryGetValue(attached.DocumentId, out var proof) &&
                                MatchesProof(attached, proof, MaterialPersistenceState.ConfirmedSaved))
                            {
                                persistedProofs[CreateBatchOriginalKey(attached)] = proof;
                            }
                        }
                    }

                    chunkFailureKind = saveResult.Status switch
                    {
                        MaterialWorkingSetSaveStatus.Saved or MaterialWorkingSetSaveStatus.NoChanges =>
                            MaterialPersistenceFailureKind.ProofMismatch,
                        MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked =>
                            MaterialPersistenceFailureKind.UnrelatedValidationBlocked,
                        MaterialWorkingSetSaveStatus.RevisionConflict =>
                            MaterialPersistenceFailureKind.RevisionConflict,
                        _ => MaterialPersistenceFailureKind.SaveFailed
                    };

                    if (saveResult.Status == MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked)
                    {
                        var remainingForDraft = attachedInChunk
                            .Where(item => !persistedProofs.ContainsKey(CreateBatchOriginalKey(item)))
                            .ToArray();

                        if (remainingForDraft.Length > 0)
                        {
                            MaterialWorkingSetDraftResult? draftResult = null;
                            try
                            {
                                draftResult = await _persistence.WriteVerifiedDraftAsync(request, remainingForDraft, CancellationToken.None);
                            }
                            catch (Exception ex) when (!IsCriticalException(ex))
                            {
                                chunkFailureKind = MaterialPersistenceFailureKind.DraftException;
                                persistenceFailureReason = ClassifyDraftException(ex);
                            }

                            if (draftResult is not null)
                            {
                                if (draftResult.IsVerified && draftResult.DraftId is { } draftId && draftId != Guid.Empty &&
                                    !string.IsNullOrWhiteSpace(draftResult.DraftStamp) && draftResult.PerDocumentProof is not null)
                                {
                                    foreach (var attached in remainingForDraft)
                                    {
                                        if (draftResult.PerDocumentProof.TryGetValue(attached.DocumentId, out var proof) &&
                                            MatchesProof(attached, proof, MaterialPersistenceState.ConfirmedDraft))
                                        {
                                            persistedProofs[CreateBatchOriginalKey(attached)] = proof;
                                        }
                                    }

                                    if (remainingForDraft.Any(item => !persistedProofs.ContainsKey(CreateBatchOriginalKey(item))))
                                    {
                                        chunkFailureKind = MaterialPersistenceFailureKind.ProofMismatch;
                                        if (!string.IsNullOrWhiteSpace(draftResult.SafeReason))
                                            persistenceFailureReason = draftResult.SafeReason;
                                    }
                                }
                                else
                                {
                                    chunkFailureKind = MaterialPersistenceFailureKind.DraftNotVerified;
                                    if (!string.IsNullOrWhiteSpace(draftResult.SafeReason))
                                        persistenceFailureReason = draftResult.SafeReason;
                                }
                            }
                        }
                    }
                }

                foreach (var attached in attachedInChunk)
                {
                    var originalKey = CreateBatchOriginalKey(attached);
                    if (persistedProofs.TryGetValue(originalKey, out var proof))
                    {
                        var outcome = new OriginalPersistenceOutcome(proof.State, MaterialPersistenceFailureKind.None, proof.SafeReason);
                        batchOriginalOutcomes[originalKey] = outcome;
                        confirmedForAnalysis.Add((attached, proof));
                        if (run is not null)
                            rows[attached.SequenceNumber - 1] = new(attached.SequenceNumber, attached.ChunkIndex,
                                attached.JobId, attached.OriginalName, attached.PdfVersionName, attached.SourceSha256,
                                attached.PdfSha256, attached.WasConverted, attached.PageCount, attached.DocumentId,
                                attached.VersionId, MaterialAttachmentStage.ConfirmingPersistence,
                                proof.State == MaterialPersistenceState.ConfirmedSaved ? MaterialImportOutcome.Saved : MaterialImportOutcome.Draft,
                                proof.State, MaterialAnalysisChannel.None, MaterialAnalysisOutcome.NotRun,
                                MaterialFieldsSaveOutcome.NotApplicable, false, proof.FolderCopyWarning,
                                MaterialPdfPreparationFailureKind.None, null, MaterialRowAction.RetryAnalysis);
                    }
                    else
                    {
                        var effectiveFailure = chunkFailureKind == MaterialPersistenceFailureKind.None
                            ? MaterialPersistenceFailureKind.SaveFailed
                            : chunkFailureKind;
                        string effectiveReason = string.IsNullOrWhiteSpace(persistenceFailureReason)
                            ? DefaultPersistenceFailureReason(effectiveFailure)
                            : persistenceFailureReason;

                        var outcome = new OriginalPersistenceOutcome(MaterialPersistenceState.Unconfirmed, effectiveFailure, effectiveReason);
                        batchOriginalOutcomes[originalKey] = outcome;

                        rows[attached.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                            attached.SequenceNumber,
                            attached.ChunkIndex,
                            attached.JobId,
                            attached.OriginalName,
                            attached.PdfVersionName,
                            attached.SourceSha256,
                            attached.PdfSha256,
                            attached.WasConverted,
                            attached.PageCount,
                            attached.DocumentId,
                            attached.VersionId,
                            MaterialAttachmentStage.ConfirmingPersistence,
                            MaterialImportOutcome.Failed,
                            MaterialPersistenceState.Unconfirmed,
                            MaterialAnalysisChannel.None,
                            MaterialAnalysisOutcome.NotRun,
                            MaterialFieldsSaveOutcome.NotApplicable,
                            ApiRequestSent: false,
                            HasFolderProjectionWarning: false,
                            MaterialPdfPreparationFailureKind.None,
                            effectiveReason,
                            MaterialRowAction.SaveAndApply,
                            effectiveFailure);
                    }
                }
            }

            // Разрешить дубли оригиналов из этой же партии по фактическому подтверждению оригинала (полная тройка DocumentId+VersionId+SHA).
            foreach (var duplicate in sameBatchDuplicatesInChunk)
            {
                var originalOutcome = batchOriginalOutcomes.TryGetValue(duplicate.OriginalKey, out var byTriple)
                    ? byTriple
                    : new OriginalPersistenceOutcome(
                        MaterialPersistenceState.Unconfirmed,
                        MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted,
                        DefaultPersistenceFailureReason(MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted));

                rows[duplicate.Item.SequenceNumber - 1] = BuildSameBatchDuplicateRow(duplicate, originalOutcome);
            }
            attachedInChunk.Clear();
            sameBatchDuplicatesInChunk.Clear();

            if (wasCancelled)
                break;
        }

        // Make failed inputs and duplicates visible even if the process stops during analysis.
        run?.SaveReports(rows, folderWarnings);
        // Фаза 3: анализ только подтверждённых документов (Saved или Draft) после импорта и сохранения всей партии.
        foreach (var (attached, proof) in confirmedForAnalysis)
        {
            var importOutcome = proof.State == MaterialPersistenceState.ConfirmedSaved
                ? MaterialImportOutcome.Saved
                : MaterialImportOutcome.Draft;

            if (wasCancelled || cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                rows[attached.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                    attached.SequenceNumber,
                    attached.ChunkIndex,
                    attached.JobId,
                    attached.OriginalName,
                    attached.PdfVersionName,
                    attached.SourceSha256,
                    attached.PdfSha256,
                    attached.WasConverted,
                    attached.PageCount,
                    attached.DocumentId,
                    attached.VersionId,
                    MaterialAttachmentStage.Analyzing,
                    importOutcome,
                    proof.State,
                    MaterialAnalysisChannel.None,
                    MaterialAnalysisOutcome.Cancelled,
                    proof.State == MaterialPersistenceState.ConfirmedDraft
                        ? MaterialFieldsSaveOutcome.DeferredToDraft
                        : MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: false,
                    proof.FolderCopyWarning,
                    MaterialPdfPreparationFailureKind.None,
                    "Прикреплено, ожидает анализа (отменено до отправки).",
                    MaterialRowAction.RetryAnalysis);
                continue;
            }

            progress?.Report(new MaterialAttachmentProgress(
                MaterialAttachmentStage.Analyzing, attached.SequenceNumber, totalCount, attached.ChunkIndex, chunks.Count, attached.OriginalName));

            bool allowApi = initialSnapshot.Allows(AiPurpose.MaterialRecognition) && !apiStoppedEarly;
            if (allowApi)
            {
                var currentCheck = TryCheckPolicyCurrent(initialSnapshot, AiPurpose.MaterialRecognition);
                if (!currentCheck.IsCurrent)
                {
                    apiStoppedEarly = true;
                    apiStopReason = currentCheck.StopReason;
                    allowApi = false;
                }
            }

            int apiTransportStarted = 0;
            var analysisRequest = new MaterialDocumentAnalysisRequest(
                batchId,
                attached.JobId,
                request.ObjectId,
                request.LibraryStoreId,
                request.Scope,
                request.MaterialId,
                attached.DocumentId,
                attached.VersionId,
                attached.ManagedPdfPath,
                attached.PdfSha256,
                attached.SourceSha256,
                proof.State,
                initialSnapshot,
                allowApi,
                allowApi ? () => Interlocked.Exchange(ref apiTransportStarted, 1) : null);

            MaterialDocumentAnalysisResult analysis;
            try
            {
                analysis = run is null
                    ? await _analyzer.AnalyzeAsync(analysisRequest, cancellationToken)
                    : await run.ProcessAsync(analysisRequest, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                bool transportStarted = Volatile.Read(ref apiTransportStarted) != 0;
                rows[attached.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                    attached.SequenceNumber,
                    attached.ChunkIndex,
                    attached.JobId,
                    attached.OriginalName,
                    attached.PdfVersionName,
                    attached.SourceSha256,
                    attached.PdfSha256,
                    attached.WasConverted,
                    attached.PageCount,
                    attached.DocumentId,
                    attached.VersionId,
                    MaterialAttachmentStage.Analyzing,
                    importOutcome,
                    proof.State,
                    transportStarted ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.None,
                    transportStarted ? MaterialAnalysisOutcome.Unknown : MaterialAnalysisOutcome.Cancelled,
                    proof.State == MaterialPersistenceState.ConfirmedDraft
                        ? MaterialFieldsSaveOutcome.DeferredToDraft
                        : MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: transportStarted,
                    proof.FolderCopyWarning,
                    MaterialPdfPreparationFailureKind.None,
                    transportStarted
                        ? "Анализ отменён после начала отправки API-запроса; исход на стороне провайдера неизвестен. Проверьте историю перед повтором."
                        : "Анализ отменён.",
                    transportStarted ? MaterialRowAction.OpenHistory : MaterialRowAction.RetryAnalysis);
                continue;
            }
            catch (Exception ex) when (!IsCriticalException(ex))
            {
                bool transportStarted = Volatile.Read(ref apiTransportStarted) != 0;
                rows[attached.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                    attached.SequenceNumber,
                    attached.ChunkIndex,
                    attached.JobId,
                    attached.OriginalName,
                    attached.PdfVersionName,
                    attached.SourceSha256,
                    attached.PdfSha256,
                    attached.WasConverted,
                    attached.PageCount,
                    attached.DocumentId,
                    attached.VersionId,
                    MaterialAttachmentStage.Analyzing,
                    importOutcome,
                    proof.State,
                    transportStarted ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.None,
                    transportStarted ? MaterialAnalysisOutcome.Unknown : MaterialAnalysisOutcome.Error,
                    proof.State == MaterialPersistenceState.ConfirmedDraft
                        ? MaterialFieldsSaveOutcome.DeferredToDraft
                        : MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: transportStarted,
                    proof.FolderCopyWarning,
                    MaterialPdfPreparationFailureKind.None,
                    ClassifyAnalysisException(ex, transportStarted),
                    transportStarted ? MaterialRowAction.OpenHistory : MaterialRowAction.RetryAnalysis);
                continue;
            }

            if (analysis.StopRemainingApiRequests)
            {
                apiStoppedEarly = true;
                apiStopReason ??= analysis.ApiStopReason;
            }

            if (analysis.Outcome == MaterialAnalysisOutcome.Cancelled && cancellationToken.IsCancellationRequested)
                wasCancelled = true;

            bool effectiveApiRequestSent = analysis.ApiRequestSent || Volatile.Read(ref apiTransportStarted) != 0;
            bool cancelledAfterPost = effectiveApiRequestSent && analysis.Outcome == MaterialAnalysisOutcome.Cancelled;
            var effectiveOutcome = cancelledAfterPost
                ? MaterialAnalysisOutcome.Unknown
                : analysis.Outcome;
            var effectiveChannel = effectiveApiRequestSent && analysis.Channel == MaterialAnalysisChannel.None
                ? MaterialAnalysisChannel.Api
                : analysis.Channel;

            // Для документа в черновике поля не могут считаться записанными в штатную сохранённую карточку.
            var fieldsSave = proof.State == MaterialPersistenceState.ConfirmedDraft &&
                analysis.FieldsSaveOutcome == MaterialFieldsSaveOutcome.Saved
                    ? MaterialFieldsSaveOutcome.DeferredToDraft
                    : analysis.FieldsSaveOutcome;

            var action = cancelledAfterPost
                ? MaterialRowAction.OpenHistory
                : analysis.SuggestedAction != MaterialRowAction.None
                    ? analysis.SuggestedAction
                    : proof.FolderCopyWarning
                        ? MaterialRowAction.RepairFolderCopy
                        : proof.State == MaterialPersistenceState.ConfirmedDraft
                            ? MaterialRowAction.SaveAndApply
                            : MaterialRowAction.OpenHistory;

            string? safeReason = cancelledAfterPost
                ? "Анализ отменён после начала отправки API-запроса; исход на стороне провайдера неизвестен. Проверьте историю перед повтором."
                : analysis.SafeDetail ?? proof.SafeReason;

            rows[attached.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                attached.SequenceNumber,
                attached.ChunkIndex,
                attached.JobId,
                attached.OriginalName,
                attached.PdfVersionName,
                attached.SourceSha256,
                attached.PdfSha256,
                attached.WasConverted,
                attached.PageCount,
                attached.DocumentId,
                attached.VersionId,
                MaterialAttachmentStage.Completed,
                importOutcome,
                proof.State,
                effectiveChannel,
                effectiveOutcome,
                fieldsSave,
                effectiveApiRequestSent,
                proof.FolderCopyWarning,
                MaterialPdfPreparationFailureKind.None,
                safeReason,
                action);
            run?.SaveReports(rows, folderWarnings, attached.SequenceNumber);
        }

        run?.SaveReports(rows, folderWarnings);
        return BuildReport(batchId, request, initialSnapshot, chunks.Count, rows, folderWarnings,
            apiStoppedEarly, apiStopReason, wasCancelled);
    }

    private readonly record struct BatchOriginalKey(
        Guid DocumentId,
        Guid VersionId,
        string PdfSha256);

    private sealed record PendingDuplicate(
        AttachmentInputItem Item,
        BatchOriginalKey OriginalKey,
        string OriginalName,
        string VersionFileName,
        string SourceSha256,
        string PdfSha256,
        bool WasConverted,
        int PageCount,
        Guid? DocumentId,
        Guid? VersionId,
        string? ExistingDocumentSummary,
        string? SafeDetail);

    private readonly record struct OriginalPersistenceOutcome(
        MaterialPersistenceState State,
        MaterialPersistenceFailureKind Failure,
        string? Reason);

    private static MaterialAttachmentRowReport BuildSameBatchDuplicateRow(
        PendingDuplicate duplicate,
        OriginalPersistenceOutcome originalOutcome)
    {
        if (originalOutcome.State == MaterialPersistenceState.ConfirmedSaved)
        {
            return new MaterialAttachmentRowReport(
                duplicate.Item.SequenceNumber,
                duplicate.Item.ChunkIndex,
                JobId: null,
                duplicate.OriginalName,
                duplicate.VersionFileName,
                duplicate.SourceSha256,
                duplicate.PdfSha256,
                duplicate.WasConverted,
                duplicate.PageCount,
                duplicate.DocumentId,
                duplicate.VersionId,
                MaterialAttachmentStage.Completed,
                MaterialImportOutcome.Duplicate,
                MaterialPersistenceState.ConfirmedSaved,
                MaterialAnalysisChannel.None,
                MaterialAnalysisOutcome.NotRun,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: false,
                HasFolderProjectionWarning: false,
                MaterialPdfPreparationFailureKind.None,
                string.IsNullOrWhiteSpace(duplicate.ExistingDocumentSummary)
                    ? duplicate.SafeDetail ?? "Оригинал уже прикреплён к этому материалу."
                    : $"Дубликат существующего документа: {duplicate.ExistingDocumentSummary}",
                MaterialRowAction.ViewDuplicate,
                MaterialPersistenceFailureKind.None);
        }

        if (originalOutcome.State == MaterialPersistenceState.ConfirmedDraft)
        {
            return new MaterialAttachmentRowReport(
                duplicate.Item.SequenceNumber,
                duplicate.Item.ChunkIndex,
                JobId: null,
                duplicate.OriginalName,
                duplicate.VersionFileName,
                duplicate.SourceSha256,
                duplicate.PdfSha256,
                duplicate.WasConverted,
                duplicate.PageCount,
                duplicate.DocumentId,
                duplicate.VersionId,
                MaterialAttachmentStage.Completed,
                MaterialImportOutcome.Duplicate,
                MaterialPersistenceState.ConfirmedDraft,
                MaterialAnalysisChannel.None,
                MaterialAnalysisOutcome.NotRun,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: false,
                HasFolderProjectionWarning: false,
                MaterialPdfPreparationFailureKind.None,
                string.IsNullOrWhiteSpace(duplicate.ExistingDocumentSummary)
                    ? "Дубликат документа из этой партии (сохранён в черновике)."
                    : $"Дубликат документа в черновике: {duplicate.ExistingDocumentSummary}",
                MaterialRowAction.SaveAndApply,
                MaterialPersistenceFailureKind.None);
        }

        return new MaterialAttachmentRowReport(
            duplicate.Item.SequenceNumber,
            duplicate.Item.ChunkIndex,
            JobId: null,
            duplicate.OriginalName,
            duplicate.VersionFileName,
            duplicate.SourceSha256,
            duplicate.PdfSha256,
            duplicate.WasConverted,
            duplicate.PageCount,
            duplicate.DocumentId,
            duplicate.VersionId,
            MaterialAttachmentStage.ConfirmingPersistence,
            MaterialImportOutcome.Duplicate,
            MaterialPersistenceState.Unconfirmed,
            MaterialAnalysisChannel.None,
            MaterialAnalysisOutcome.NotRun,
            MaterialFieldsSaveOutcome.NotApplicable,
            ApiRequestSent: false,
            HasFolderProjectionWarning: false,
            MaterialPdfPreparationFailureKind.None,
            DefaultPersistenceFailureReason(MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted),
            MaterialRowAction.SaveAndApply,
            MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted);
    }

    private static MaterialAttachmentRowReport BuildPriorBatchDuplicateRow(
        AttachmentInputItem item,
        PreparedMaterialPdf prepared,
        MaterialAttachmentBindResult bind)
    {
        if (HasConfirmedDuplicateProof(prepared, bind))
        {
            return new MaterialAttachmentRowReport(
                item.SequenceNumber,
                item.ChunkIndex,
                JobId: null,
                prepared.OriginalName,
                prepared.VersionFileName,
                prepared.SourceSha256,
                prepared.PdfSha256,
                prepared.WasConverted,
                prepared.PageCount,
                bind.DocumentId,
                bind.VersionId,
                MaterialAttachmentStage.Completed,
                MaterialImportOutcome.Duplicate,
                MaterialPersistenceState.ConfirmedSaved,
                MaterialAnalysisChannel.None,
                MaterialAnalysisOutcome.NotRun,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: false,
                HasFolderProjectionWarning: false,
                MaterialPdfPreparationFailureKind.None,
                string.IsNullOrWhiteSpace(bind.ExistingDocumentSummary)
                    ? bind.SafeDetail ?? "Оригинал уже прикреплён к этому материалу."
                    : $"Дубликат существующего документа: {bind.ExistingDocumentSummary}",
                MaterialRowAction.ViewDuplicate,
                MaterialPersistenceFailureKind.None);
        }

        return BuildUnconfirmedDuplicateRow(item, prepared, bind);
    }

    internal static MaterialAttachmentRowReport BuildUnconfirmedDuplicateRow(
        AttachmentInputItem item,
        PreparedMaterialPdf prepared,
        MaterialAttachmentBindResult bind)
    {
        Guid? safeDocId = bind.DocumentId is { } d && d != Guid.Empty ? d : null;
        Guid? safeVerId = bind.VersionId is { } v && v != Guid.Empty ? v : null;

        return new MaterialAttachmentRowReport(
            item.SequenceNumber,
            item.ChunkIndex,
            JobId: null,
            prepared.OriginalName,
            prepared.VersionFileName,
            prepared.SourceSha256,
            prepared.PdfSha256,
            prepared.WasConverted,
            prepared.PageCount,
            safeDocId,
            safeVerId,
            MaterialAttachmentStage.ConfirmingPersistence,
            MaterialImportOutcome.Duplicate,
            MaterialPersistenceState.Unconfirmed,
            MaterialAnalysisChannel.None,
            MaterialAnalysisOutcome.NotRun,
            MaterialFieldsSaveOutcome.NotApplicable,
            ApiRequestSent: false,
            HasFolderProjectionWarning: false,
            MaterialPdfPreparationFailureKind.None,
            string.IsNullOrWhiteSpace(bind.SafeDetail)
                ? "Дубликат не подтверждён хранилищем (отсутствует документ, версия или совпадение SHA-256 PDF). Требуется сохранение и проверка."
                : bind.SafeDetail,
            MaterialRowAction.SaveAndApply,
            MaterialPersistenceFailureKind.ProofMismatch);
    }

    private (AiAccessSnapshot Snapshot, bool PolicyUnavailable) TryCaptureInitialSnapshot()
    {
        try
        {
            var snapshot = _aiAccess.GetSnapshot();
            if (snapshot is not null)
                return (snapshot, false);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            // Ошибка чтения политики ИИ изолируется: запрещаем API и продолжаем локальный путь с полным отчётом.
        }

        return (
            AiAccessSnapshot.Unavailable(
                AiAccessUnavailableReason.PolicyCorrupted,
                "Политика доступа к ИИ недоступна; сетевые отправки заблокированы."),
            true);
    }

    private (bool IsCurrent, CloudFailure? StopReason) TryCheckPolicyCurrent(
        AiAccessSnapshot snapshot,
        AiPurpose purpose)
    {
        try
        {
            if (_aiAccess.IsCurrent(snapshot, purpose))
                return (true, null);

            return (false, CloudFailure.ConsentRevoked);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return (false, CloudFailure.Configuration);
        }
    }

    private readonly record struct TargetCheck(bool IsValid, string? Reason = null, bool Conflict = false);

    private static MaterialAttachmentRowReport TargetFailure(AttachmentInputItem item, TargetCheck check)
    {
        var row = FailedRow(item, null, item.OriginalName, null, null, null, false, null,
            MaterialAttachmentStage.Preparing, check.Reason ?? "Целевой материал, сессия или заменяемый документ недоступны.");
        return check.Conflict ? row with
        {
            PersistenceState = MaterialPersistenceState.Unconfirmed,
            PersistenceFailure = MaterialPersistenceFailureKind.RevisionConflict
        } : row;
    }

    private TargetCheck TryCheckTargetContext(AttachmentRequest request)
    {
        try
        {
            return new(_store.IsTargetContextValid(request));
        }
        catch (SaveConflictException)
        {
            return new(false, DefaultPersistenceFailureReason(MaterialPersistenceFailureKind.RevisionConflict), true);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return new(false, "Не удалось проверить целевой материал или сессию перед прикреплением.");
        }
    }

    private static BatchOriginalKey CreateBatchOriginalKey(MaterialAttachedItem item) =>
        CreateBatchOriginalKey(item.DocumentId, item.VersionId, item.PdfSha256);

    private static BatchOriginalKey CreateBatchOriginalKey(Guid documentId, Guid versionId, string pdfSha256) =>
        new(documentId, versionId, pdfSha256.Trim().ToUpperInvariant());

    private static void TryDisposePreparedResult(MaterialPdfPreparationResult prepResult)
    {
        try
        {
            prepResult.Dispose();
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            // Ошибка освобождения временного PDF изолируется, чтобы не нарушать инвариант N строк партии.
        }
    }

    private static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool HasConfirmedDuplicateProof(
        PreparedMaterialPdf prepared,
        MaterialAttachmentBindResult bind) =>
        bind.DocumentId is { } docId && docId != Guid.Empty &&
        bind.VersionId is { } verId && verId != Guid.Empty &&
        IsSha256Hex(prepared.PdfSha256) &&
        IsSha256Hex(bind.VerifiedPdfSha256) &&
        string.Equals(bind.VerifiedPdfSha256, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase);

    private static bool IsCriticalException(Exception ex) =>
        ex is OutOfMemoryException or AccessViolationException;

    private static string ClassifyPreparationException(Exception ex) => ex switch
    {
        OperationCanceledException =>
            "Подготовка файла была прервана до завершения. Повторите подготовку.",
        IOException or UnauthorizedAccessException =>
            "Ошибка чтения или доступа при подготовке файла. Повторите подготовку.",
        _ =>
            "Сбой подготовки файла к импорту. Повторите подготовку."
    };

    private static string ClassifyImportException(Exception ex) => ex switch
    {
        OperationCanceledException =>
            "Импорт подготовленного PDF был прерван до завершения.",
        IOException or UnauthorizedAccessException =>
            "Ошибка доступа при импорте PDF в хранилище.",
        _ =>
            "Сбой импорта подготовленного PDF в хранилище."
    };

    private static string ClassifyAnalysisException(Exception ex, bool transportStarted)
    {
        if (transportStarted)
        {
            return ex switch
            {
                OperationCanceledException =>
                    "Анализ был прерван после начала отправки API-запроса; исход на стороне провайдера неизвестен. Проверьте историю перед повтором.",
                _ =>
                    "Сбой анализа после начала отправки API-запроса; исход на стороне провайдера неизвестен. Проверьте историю перед повтором."
            };
        }

        return ex switch
        {
            OperationCanceledException =>
                "Анализ документа был прерван до отправки. Можно повторить анализ.",
            IOException or UnauthorizedAccessException =>
                "Ошибка чтения файла при анализе документа. Можно повторить анализ.",
            _ =>
                "Сбой анализа документа. Можно повторить анализ."
        };
    }

    private static string ClassifySaveException(Exception ex) => ex switch
    {
        OperationCanceledException =>
            "Сохранение рабочего набора было прервано; исход сохранения неизвестен. Требуется сохранение и проверка.",
        IOException or UnauthorizedAccessException =>
            "Ошибка доступа при сохранении рабочего набора; исход сохранения неизвестен. Требуется сохранение и проверка.",
        _ =>
            "Сбой сохранения рабочего набора; исход сохранения неизвестен. Требуется сохранение и проверка."
    };

    private static string ClassifyDraftException(Exception ex) => ex switch
    {
        OperationCanceledException =>
            "Запись черновика была прервана; подтверждение сохранения отсутствует. Требуется сохранение и проверка.",
        IOException or UnauthorizedAccessException =>
            "Ошибка доступа при записи черновика; подтверждение сохранения отсутствует. Требуется сохранение и проверка.",
        _ =>
            "Сбой записи черновика; подтверждение сохранения отсутствует. Требуется сохранение и проверка."
    };

    private static string DefaultPersistenceFailureReason(MaterialPersistenceFailureKind failureKind) => failureKind switch
    {
        MaterialPersistenceFailureKind.RevisionConflict =>
            "Конфликт ревизии рабочего набора. Требуется обновление и повторное сохранение перед анализом.",
        MaterialPersistenceFailureKind.UnrelatedValidationBlocked =>
            "Сохранение рабочего набора заблокировано несвязанной ошибкой ввода. Требуется проверка черновика.",
        MaterialPersistenceFailureKind.DraftNotVerified =>
            "Черновик не прошёл проверку зависимостей. Требуется сохранение и проверка перед анализом.",
        MaterialPersistenceFailureKind.ProofMismatch =>
            "Хранилище не подтвердило версию или контрольную сумму PDF. Требуется проверка перед анализом.",
        MaterialPersistenceFailureKind.SaveException =>
            "Сбой сохранения рабочего набора; исход сохранения неизвестен. Требуется сохранение и проверка.",
        MaterialPersistenceFailureKind.DraftException =>
            "Сбой записи черновика; подтверждение сохранения отсутствует. Требуется сохранение и проверка.",
        MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted =>
            "Дубликат документа из этой партии, сохранение которого не подтверждено.",
        _ =>
            "Требуется сохранение и проверка документа перед анализом."
    };

    private static bool MatchesProof(
        MaterialAttachedItem item,
        MaterialDocumentPersistenceProof proof,
        MaterialPersistenceState expectedState) =>
        proof.State == expectedState &&
        proof.DocumentId == item.DocumentId &&
        proof.VersionId == item.VersionId &&
        IsSha256Hex(item.PdfSha256) &&
        IsSha256Hex(proof.VerifiedPdfSha256) &&
        string.Equals(proof.VerifiedPdfSha256, item.PdfSha256, StringComparison.OrdinalIgnoreCase);

    private static void FillCancelledTail(
        IReadOnlyList<IReadOnlyList<AttachmentInputItem>> chunks,
        int startChunkPos,
        int startItemIndex,
        MaterialAttachmentRowReport?[] rows)
    {
        for (int c = startChunkPos; c < chunks.Count; c++)
        {
            var chunk = chunks[c];
            int first = c == startChunkPos ? startItemIndex : 0;
            for (int i = first; i < chunk.Count; i++)
            {
                var item = chunk[i];
                if (rows[item.SequenceNumber - 1] is not null) continue;
                rows[item.SequenceNumber - 1] = new MaterialAttachmentRowReport(
                    item.SequenceNumber,
                    item.ChunkIndex,
                    JobId: null,
                    item.OriginalName,
                    PdfVersionName: null,
                    SourceSha256: null,
                    PdfSha256: null,
                    WasConverted: false,
                    PageCount: null,
                    DocumentId: null,
                    VersionId: null,
                    MaterialAttachmentStage.NotStarted,
                    MaterialImportOutcome.CancelledOrNotStarted,
                    MaterialPersistenceState.None,
                    MaterialAnalysisChannel.None,
                    MaterialAnalysisOutcome.NotRun,
                    MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: false,
                    HasFolderProjectionWarning: false,
                    MaterialPdfPreparationFailureKind.Cancelled,
                    "Не начато (операция отменена).",
                    MaterialRowAction.None);
            }
        }
    }

    private static MaterialAttachmentRowReport FailedRow(
        AttachmentInputItem item,
        Guid? jobId,
        string originalName,
        string? pdfVersionName,
        string? sourceSha256,
        string? pdfSha256,
        bool wasConverted,
        int? pageCount,
        MaterialAttachmentStage stage,
        string safeReason) =>
        new(
            item.SequenceNumber,
            item.ChunkIndex,
            jobId,
            originalName,
            pdfVersionName,
            sourceSha256,
            pdfSha256,
            wasConverted,
            pageCount,
            DocumentId: null,
            VersionId: null,
            stage,
            MaterialImportOutcome.Failed,
            MaterialPersistenceState.None,
            MaterialAnalysisChannel.None,
            MaterialAnalysisOutcome.NotRun,
            MaterialFieldsSaveOutcome.NotApplicable,
            ApiRequestSent: false,
            HasFolderProjectionWarning: false,
            MaterialPdfPreparationFailureKind.None,
            safeReason,
            MaterialRowAction.RetryPreparation);

    private static MaterialAttachmentBatchReport BuildReport(
        Guid batchId,
        AttachmentRequest request,
        AiAccessSnapshot policySnapshot,
        int chunkCount,
        MaterialAttachmentRowReport?[] rows,
        IReadOnlyList<string> folderWarnings,
        bool apiStoppedEarly,
        CloudFailure? apiStopReason,
        bool wasCancelled)
    {
        var finalized = new MaterialAttachmentRowReport[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            finalized[i] = rows[i] ?? throw new InvalidOperationException($"Нарушен инвариант сводки: отсутствует строка {i + 1}.");
        }

        var status = DetermineStatus(finalized, folderWarnings, apiStoppedEarly, wasCancelled);
        return new MaterialAttachmentBatchReport(
            batchId,
            request.SessionId,
            request.ObjectId,
            request.LibraryStoreId,
            request.Scope,
            request.MaterialId,
            policySnapshot,
            status,
            chunkCount,
            finalized,
            folderWarnings,
            apiStoppedEarly,
            apiStopReason);
    }

    private static MaterialAttachmentBatchStatus DetermineStatus(
        IReadOnlyList<MaterialAttachmentRowReport> rows,
        IReadOnlyList<string> folderWarnings,
        bool apiStoppedEarly,
        bool wasCancelled)
    {
        if (wasCancelled || rows.Any(r =>
            r.ImportOutcome == MaterialImportOutcome.CancelledOrNotStarted ||
            r.AnalysisOutcome == MaterialAnalysisOutcome.Cancelled))
        {
            return MaterialAttachmentBatchStatus.Cancelled;
        }

        if (rows.Count > 0 && rows.All(r =>
            r.ImportOutcome == MaterialImportOutcome.Failed ||
            r.PersistenceState == MaterialPersistenceState.Unconfirmed))
        {
            return MaterialAttachmentBatchStatus.Failed;
        }

        bool hasUnresolved =
            apiStoppedEarly ||
            folderWarnings.Count > 0 ||
            rows.Any(r =>
                r.ImportOutcome is MaterialImportOutcome.Failed or MaterialImportOutcome.Draft ||
                r.PersistenceState is MaterialPersistenceState.Unconfirmed or MaterialPersistenceState.ConfirmedDraft ||
                r.HasFolderProjectionWarning ||
                r.AnalysisOutcome is MaterialAnalysisOutcome.Partial or MaterialAnalysisOutcome.NeedsReview or MaterialAnalysisOutcome.Error or MaterialAnalysisOutcome.Unknown ||
                r.FieldsSaveOutcome is MaterialFieldsSaveOutcome.DeferredToDraft or MaterialFieldsSaveOutcome.BlockedOrFailed);

        return hasUnresolved ? MaterialAttachmentBatchStatus.Warning : MaterialAttachmentBatchStatus.Completed;
    }
}
