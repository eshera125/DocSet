using System.IO;
using System.Windows.Threading;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Documents.Pdf;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.ViewModels;

public sealed partial class MaterialsViewModel
{
    private readonly Guid _editorSessionId = Guid.NewGuid();
    private readonly Dictionary<Guid, CancellationTokenSource> _recognitionJobs = [];
    private readonly HashSet<CancellationTokenSource> _activeAttachmentCancellations = [];
    private static readonly SemaphoreSlim LocalAnalysis = new(2, 2);
    private CancellationTokenSource? _attachmentBatch;
    private int _activeSingleAttachments;
    private CancellationTokenSource? _singleAttachmentMutating;
    private MaterialRecognitionOperation? _batchOperation;
    private readonly HashSet<MaterialRecognitionOperation> _operations = [];
    private string _batchProgress = "";
    private bool _detached;

    internal IMaterialPdfPreparer? MaterialPdfPreparer { get; set; }

    public bool IsRecognizingDocument => _operations.Count > 0 || _recognitionJobs.Count > 0 || IsAttachingMaterialBatch;
    public bool IsAttachingMaterialBatch => _attachmentBatch is not null || _activeSingleAttachments > 0;
    public bool CanAttachMaterialFile => !IsAttachingMaterialBatch;
    internal bool CanAttachSingleMaterialFile => _attachmentBatch is null && _singleAttachmentMutating is null;
    public string BatchProgress
    {
        get => _batchProgress;
        private set
        {
            if (SetField(ref _batchProgress, value) && value.Length != 0)
                _batchOperation?.Report(value);
        }
    }
    internal bool HasCurrentRecognitionDocument => CurrentDocument is not null;

    internal static bool SupportsAutomaticRecognition(string path) =>
        MaterialAttachmentSourceExtensions.IsSupported(path);

    public void CancelAutomaticRecognition()
    {
        foreach (var operation in _operations.ToArray()) operation.Cancel();
        foreach (var active in _activeAttachmentCancellations.ToArray()) active.Cancel();
        _attachmentBatch?.Cancel();
        foreach (var job in _recognitionJobs.Values.ToArray()) job.Cancel();
    }

    internal event Action<MaterialRecognitionOperation>? RecognitionStarted;

    internal MaterialRecognitionOperation BeginRecognitionOperation(string detail, CancellationTokenSource cancellation)
    {
        var operation = new MaterialRecognitionOperation(detail, cancellation);
        _operations.Add(operation);
        operation.Finished += () =>
        {
            _operations.Remove(operation);
            OnPropertyChanged(nameof(IsRecognizingDocument));
        };
        RecognitionStarted?.Invoke(operation);
        OnPropertyChanged(nameof(IsRecognizingDocument));
        return operation;
    }

    private void NotifyAttachmentStateChanged()
    {
        OnPropertyChanged(nameof(CanAttachMaterialFile));
        OnPropertyChanged(nameof(IsAttachingMaterialBatch));
        OnPropertyChanged(nameof(IsRecognizingDocument));
        AttachFileCommand?.RaiseCanExecuteChanged();
        Inspector?.NotifyAttachmentAvailabilityChanged();
    }

    private void ReleaseSingleMutationLock(CancellationTokenSource token)
    {
        if (!ReferenceEquals(_singleAttachmentMutating, token))
            return;
        _singleAttachmentMutating = null;
        AttachFileCommand?.RaiseCanExecuteChanged();
    }

    internal IReadOnlyList<AutomaticRecognitionEntry> ReadAutomaticHistory()
    {
        if (_data is null || CurrentDocument is not { } doc) return [];
        string? root = IsLibraryMode ? _data.LibraryFolder : _data.ObjectFolder;
        return root is null ? [] : RecognitionStore(root).ReadAutomatic(doc.Id);
    }

    internal async Task<DocumentPageSelection?> LoadRecognitionReplayOriginalAsync(AutomaticRecognitionEntry entry)
    {
        if (_data is not { } data || CurrentDocument is not { } doc || doc.Id != entry.DocumentId ||
            data.CaptureRecognitionOriginal(doc) is not { } attachment) return null;
        return await LoadRecognitionReplayOriginalAsync(entry, attachment);
    }

    private static async Task<DocumentPageSelection?> LoadRecognitionReplayOriginalAsync(AutomaticRecognitionEntry entry,
        AttachedMaterialDocument attachment)
    {
        if (!entry.MatchesTarget(attachment)) return null;
        var selector = new DocumentPageSelector(new LocalPdfText(), new WindowsPageImages(), new TesseractImageOcr());
        var plan = await Task.Run(() => selector.PrepareAsync(attachment.Path, CancellationToken.None));
        return string.Equals(plan.Source.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase) ? plan : null;
    }

    internal Task<MaterialAttachmentBatchReport?> AttachFileFromDiskAsync(
        string path,
        MaterialDocument? replace = null,
        CloudProfileStore? profileStore = null,
        IMaterialPdfPreparer? preparer = null) =>
        AttachAndRecognizeAsync(path, replace, profileStore, provider: null, preparer: preparer);

    internal async Task<MaterialAttachmentBatchReport?> AttachAndRecognizeAsync(
        string path,
        MaterialDocument? replace = null,
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null)
    {
        if (_data is not { Files: not null } data || _acts.Session is not { } session || _detached || !CanAttachSingleMaterialFile)
            return null;

        bool shared = IsLibraryMode;
        if (replace is not null && !shared && replace.Scope == MaterialDocumentScope.Shared)
        {
            Message = "Снимок общего документа редактируется в общей библиотеке.";
            return null;
        }

        Guid? materialId = shared
            ? data.CurrentCard?.Id
            : replace is not null
                ? data.Catalog.ObjectMaterials.FirstOrDefault(m => m.Documents.Contains(replace))?.Id
                : IsAllDocumentsMode
                    ? AllObjectDocuments?.Current?.MaterialId ?? data.CurrentObjectMaterial?.Id
                    : data.CurrentObjectMaterial?.Id;

        if (materialId is not { } targetMaterialId)
        {
            Message = "Выберите материал.";
            return null;
        }

        var scope = shared ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object;
        CommitAllWorkspaceEdits();

        AttachmentReplacementTarget? replacement = null;
        if (replace is not null)
        {
            var currentOriginal = replace.FilePath is not null ? data.CaptureRecognitionOriginal(replace) : null;
            replacement = new AttachmentReplacementTarget(
                replace.Id,
                currentOriginal?.Version,
                replace.FilePath,
                replace.FileHash);
            _recognitionJobs.GetValueOrDefault(replace.Id)?.Cancel();
        }

        var request = new AttachmentRequest(
            _editorSessionId,
            data.Catalog.Site.Id,
            session.Library.StoreId,
            scope,
            targetMaterialId,
            [path],
            replacement);

        return await ExecuteAttachmentWorkflowAsync(
            request,
            lockBatchButton: false,
            expandReportDetails: false,
            profileStore: profileStore,
            provider: provider,
            preparer: preparer);
    }

    internal async Task<MaterialAttachmentBatchReport?> AddDocumentWithFileAsync(
        MaterialDocument requisites,
        string sourcePath,
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null)
    {
        ArgumentNullException.ThrowIfNull(requisites);
        if (_data is not { Files: not null } data || _acts.Session is not { } session || _detached || IsAttachingMaterialBatch)
            return null;
        if (string.IsNullOrWhiteSpace(requisites.Kind))
        {
            Message = "Укажите тип документа.";
            return null;
        }

        bool shared = IsLibraryMode;
        var scope = shared ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object;
        string? root = shared ? data.LibraryFolder : data.ObjectFolder;
        Guid? materialId = shared
            ? data.CurrentCard?.Id
            : IsAllDocumentsMode
                ? AllObjectDocuments?.Current?.MaterialId ?? data.CurrentObjectMaterial?.Id
                : data.CurrentObjectMaterial?.Id;
        if (root is null || materialId is not { } targetMaterialId)
        {
            Message = "Выберите материал.";
            return null;
        }

        CommitAllWorkspaceEdits();
        profileStore ??= new CloudProfileStore();
        // Захват снимка политики доступа к ИИ синхронно до первого await (TZ §4.1, §5.2):
        // включение API во время подготовки PDF не должно разрешать незапланированный POST.
        var pinnedAccess = CapturePinnedAiAccess(profileStore);
        var effectivePreparer = MaterialPdfPreparerFactory.WrapOffThread(
            preparer ?? MaterialPdfPreparer ?? MaterialPdfPreparerFactory.CreateDefault());
        var journal = RecognitionStore(root);

        using var prepCancellation = new CancellationTokenSource();
        using var prepOperation = BeginRecognitionOperation("Подготовка PDF документа…", prepCancellation);
        _activeAttachmentCancellations.Add(prepCancellation);
        _attachmentBatch = prepCancellation;
        _batchOperation = prepOperation;
        NotifyAttachmentStateChanged();

        MaterialAttachmentBatchReport CompleteCancelledPreparation(string? originalName = null)
        {
            const string cancelReason = "Добавление документа отменено.";
            string safeName = !string.IsNullOrWhiteSpace(originalName)
                ? originalName
                : MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(sourcePath);
            var cancelledRow = new MaterialAttachmentRowReport(
                SequenceNumber: 1,
                ChunkIndex: 1,
                JobId: null,
                safeName,
                PdfVersionName: null,
                SourceSha256: null,
                PdfSha256: null,
                WasConverted: false,
                PageCount: null,
                DocumentId: null,
                VersionId: null,
                MaterialAttachmentStage.Preparing,
                MaterialImportOutcome.CancelledOrNotStarted,
                MaterialPersistenceState.None,
                MaterialAnalysisChannel.None,
                MaterialAnalysisOutcome.Cancelled,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: false,
                HasFolderProjectionWarning: false,
                MaterialPdfPreparationFailureKind.Cancelled,
                cancelReason,
                MaterialRowAction.None);
            var cancelledReport = new MaterialAttachmentBatchReport(
                Guid.NewGuid(),
                _editorSessionId,
                data.Catalog.Site.Id,
                session.Library.StoreId,
                scope,
                targetMaterialId,
                pinnedAccess.SafeSnapshot,
                MaterialAttachmentBatchStatus.Cancelled,
                chunkCount: 1,
                rows: [cancelledRow],
                folderProjectionWarnings: [],
                apiStoppedEarly: false,
                apiStopReason: null);
            if (!_detached)
            {
                Message = cancelReason;
                PublishAttachmentReport(cancelledReport, expandDetails: false);
            }
            prepOperation.Complete(BackgroundTaskState.Cancelled, cancelReason);
            return cancelledReport;
        }

        MaterialAttachmentBatchReport CompleteTargetChangedPreparation(string originalName)
        {
            const string targetReason = "Целевой материал или сессия изменились.";
            var failedRow = new MaterialAttachmentRowReport(
                SequenceNumber: 1,
                ChunkIndex: 1,
                JobId: null,
                originalName,
                PdfVersionName: null,
                SourceSha256: null,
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
                MaterialPdfPreparationFailureKind.None,
                targetReason,
                MaterialRowAction.None);
            var failedReport = new MaterialAttachmentBatchReport(
                Guid.NewGuid(),
                _editorSessionId,
                data.Catalog.Site.Id,
                session.Library.StoreId,
                scope,
                targetMaterialId,
                pinnedAccess.SafeSnapshot,
                MaterialAttachmentBatchStatus.Failed,
                chunkCount: 1,
                rows: [failedRow],
                folderProjectionWarnings: [],
                apiStoppedEarly: false,
                apiStopReason: null);
            if (!_detached)
            {
                Message = targetReason;
                PublishAttachmentReport(failedReport, expandDetails: false);
            }
            prepOperation.Complete(BackgroundTaskState.Cancelled, targetReason);
            return failedReport;
        }

        MaterialPdfPreparationResult? prepResult = null;
        bool transferred = false;
        try
        {
            prepResult = await effectivePreparer.PrepareAsync(sourcePath, prepCancellation.Token);
            if (_detached || prepCancellation.IsCancellationRequested ||
                (!prepResult.IsSuccess && prepResult.FailureKind == MaterialPdfPreparationFailureKind.Cancelled))
            {
                return CompleteCancelledPreparation(prepResult.OriginalName);
            }

            if (!prepResult.IsSuccess || prepResult.Prepared is not { } prepared)
            {
                RecordPreparationFailureSafe(journal, targetMaterialId, prepResult.FailureKind);
                string reason = prepResult.FailureMessage ?? "Не удалось подготовить файл в PDF.";
                var failedRow = new MaterialAttachmentRowReport(
                    SequenceNumber: 1,
                    ChunkIndex: 1,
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
                    reason,
                    MaterialRowAction.RetryPreparation);
                var failedReport = new MaterialAttachmentBatchReport(
                    Guid.NewGuid(),
                    _editorSessionId,
                    data.Catalog.Site.Id,
                    session.Library.StoreId,
                    scope,
                    targetMaterialId,
                    pinnedAccess.SafeSnapshot,
                    MaterialAttachmentBatchStatus.Failed,
                    chunkCount: 1,
                    rows: [failedRow],
                    folderProjectionWarnings: [],
                    apiStoppedEarly: false,
                    apiStopReason: null);
                Message = "Не удалось прочитать исходный файл. " + reason;
                PublishAttachmentReport(failedReport, expandDetails: false);
                prepOperation.Complete(BackgroundTaskState.Failed, Message);
                return failedReport;
            }

            if (!ReferenceEquals(_acts.Session, session) || !ReferenceEquals(_data, data) ||
                FindEditableDocuments(data, scope, targetMaterialId) is not { } existingDocs)
            {
                return CompleteTargetChangedPreparation(prepared.OriginalName);
            }

            bool duplicateExists = existingDocs.Any(d =>
                string.Equals(d.FileHash, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase));

            var targetTable = shared ? data.CardDocuments : data.ObjectDocuments;
            MaterialDocument? created = null;
            AttachmentReplacementTarget? replacement = null;
            int historyEventCount = 0;
            EventHandler? historyChangedHandler = null;
            if (!duplicateExists)
            {
                historyChangedHandler = (_, _) => historyEventCount++;
                targetTable.History.Changed += historyChangedHandler;
                try
                {
                    created = AddMaterialDocumentForTarget(data, scope, targetMaterialId, requisites);
                }
                catch
                {
                    targetTable.History.Changed -= historyChangedHandler;
                    throw;
                }
                if (created is null)
                {
                    targetTable.History.Changed -= historyChangedHandler;
                    return CompleteTargetChangedPreparation(prepared.OriginalName);
                }
                replacement = new AttachmentReplacementTarget(created.Id, null, null, null);
            }

            using var oneShot = new PrePreparedMaterialPdfPreparer(prepResult);
            transferred = true;
            prepOperation.Complete(BackgroundTaskState.Completed, "PDF подготовлен.");

            // Передать владение _attachmentBatch в ExecuteAttachmentWorkflowAsync без промежуточного разблокирования UI.
            _activeAttachmentCancellations.Remove(prepCancellation);
            _batchOperation = null;
            _attachmentBatch = null;

            var request = new AttachmentRequest(
                _editorSessionId,
                data.Catalog.Site.Id,
                session.Library.StoreId,
                scope,
                targetMaterialId,
                [sourcePath],
                replacement);

            try
            {
                return await ExecuteAttachmentWorkflowAsync(
                    request,
                    lockBatchButton: true,
                    expandReportDetails: false,
                    profileStore: profileStore,
                    provider: provider,
                    preparer: oneShot,
                    pinnedAccess: pinnedAccess);
            }
            finally
            {
                if (historyChangedHandler is not null)
                    targetTable.History.Changed -= historyChangedHandler;
                if (created is not null && created.FilePath is null && !_detached &&
                    ReferenceEquals(_data, data) && ReferenceEquals(_acts.Session, session))
                {
                    RollbackUnattachedDocument(data, scope, targetMaterialId, created, historyEventCount != 1);
                }
                NotifyAttachmentStateChanged();
            }
        }
        catch (OperationCanceledException) when (prepCancellation.IsCancellationRequested || _detached)
        {
            return CompleteCancelledPreparation();
        }
        finally
        {
            if (!transferred)
            {
                prepResult?.Dispose();
                _activeAttachmentCancellations.Remove(prepCancellation);
                if (ReferenceEquals(_attachmentBatch, prepCancellation))
                {
                    _batchOperation = null;
                    _attachmentBatch = null;
                    NotifyAttachmentStateChanged();
                }
            }
        }
    }

    private MaterialDocument? AddMaterialDocumentForTarget(
        ObjectData data,
        MaterialDocumentScope scope,
        Guid targetMaterialId,
        MaterialDocument requisites)
    {
        if (scope == MaterialDocumentScope.Shared)
        {
            if (data.Catalog.Material(targetMaterialId) is not { IsArchived: false } targetCard)
                return null;
            var previousCard = data.CurrentCard;
            var previousDocId = CardDocuments?.Current?.Id;
            bool switched = !ReferenceEquals(previousCard, targetCard);
            if (switched)
            {
                CommitAllWorkspaceEdits();
                data.SelectCard(targetCard);
            }
            try
            {
                return data.AddMaterialDocument(scope, requisites.Kind, requisites, null);
            }
            finally
            {
                if (switched)
                {
                    data.SelectCard(previousCard);
                    if (previousDocId is { } id && CardDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == id) is { } row)
                        CardDocuments.SelectRow(row);
                }
            }
        }
        else
        {
            if (data.Catalog.ObjectMaterial(targetMaterialId) is not { } targetMaterial)
                return null;
            var previousMaterial = data.CurrentObjectMaterial;
            var previousDocId = ObjectDocuments?.Current?.Id;
            bool switched = !ReferenceEquals(previousMaterial, targetMaterial);
            if (switched)
            {
                CommitAllWorkspaceEdits();
                data.SelectObjectMaterial(targetMaterial);
            }
            try
            {
                return data.AddMaterialDocument(scope, requisites.Kind, requisites, null);
            }
            finally
            {
                if (switched)
                {
                    data.SelectObjectMaterial(previousMaterial);
                    if (previousDocId is { } id && ObjectDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == id) is { } row)
                        ObjectDocuments.SelectRow(row);
                }
            }
        }
    }

    private void RollbackUnattachedDocument(
        ObjectData data,
        MaterialDocumentScope scope,
        Guid targetMaterialId,
        MaterialDocument created,
        bool historyMutatedAfterCreate)
    {
        if (created.FilePath is not null)
            return;
        if (FindEditableDocuments(data, scope, targetMaterialId)?.Contains(created) != true)
            return;

        var table = scope == MaterialDocumentScope.Shared ? data.CardDocuments : data.ObjectDocuments;
        if (!historyMutatedAfterCreate &&
            table.History.CanUndo &&
            string.Equals(table.History.UndoDescription, "Добавление документа", StringComparison.Ordinal))
        {
            table.History.Undo();
            if (FindEditableDocuments(data, scope, targetMaterialId)?.Contains(created) != true)
                return;
        }

        // Адресное удаление только созданного документа в захваченной цели без отмены чужих правок в истории.
        if (scope == MaterialDocumentScope.Shared)
        {
            if (data.Catalog.Material(targetMaterialId) is not { IsArchived: false } targetCard)
                return;
            var previousCard = data.CurrentCard;
            var previousDocId = CardDocuments?.Current?.Id;
            bool switched = !ReferenceEquals(previousCard, targetCard);
            if (switched)
            {
                CommitAllWorkspaceEdits();
                data.SelectCard(targetCard);
            }
            try
            {
                if (table.RowOf(created) is { } row)
                    table.DeleteRows([row]);
            }
            finally
            {
                if (switched)
                {
                    data.SelectCard(previousCard);
                    if (previousDocId is { } id && CardDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == id) is { } prevRow)
                        CardDocuments.SelectRow(prevRow);
                }
            }
        }
        else
        {
            if (data.Catalog.ObjectMaterial(targetMaterialId) is not { } targetMaterial)
                return;
            var previousMaterial = data.CurrentObjectMaterial;
            var previousDocId = ObjectDocuments?.Current?.Id;
            bool switched = !ReferenceEquals(previousMaterial, targetMaterial);
            if (switched)
            {
                CommitAllWorkspaceEdits();
                data.SelectObjectMaterial(targetMaterial);
            }
            try
            {
                if (table.RowOf(created) is { } row)
                    table.DeleteRows([row]);
            }
            finally
            {
                if (switched)
                {
                    data.SelectObjectMaterial(previousMaterial);
                    if (previousDocId is { } id && ObjectDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == id) is { } prevRow)
                        ObjectDocuments.SelectRow(prevRow);
                }
            }
        }
    }

    private static PinnedSnapshotAiAccess CapturePinnedAiAccess(CloudProfileStore profileStore)
    {
        try
        {
            return new PinnedSnapshotAiAccess(profileStore.Access.GetSnapshot(), null, profileStore.Access);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or AccessViolationException))
        {
            return new PinnedSnapshotAiAccess(null, ex, profileStore.Access);
        }
    }

    private sealed class PinnedSnapshotAiAccess(
        AiAccessSnapshot? initialSnapshot,
        Exception? captureError,
        IAiAccess inner) : IAiAccess
    {
        public AiAccessSnapshot SafeSnapshot => initialSnapshot ?? AiAccessSnapshot.Unavailable(
            AiAccessUnavailableReason.PolicyCorrupted,
            "Политика доступа к ИИ недоступна; сетевые отправки заблокированы.");

        public AiAccessSnapshot GetSnapshot()
        {
            if (captureError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captureError).Throw();
            return initialSnapshot!;
        }

        public bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose) =>
            inner.IsCurrent(snapshot, purpose);
    }

    private async Task<MaterialAttachmentBatchReport?> ExecuteAttachmentWorkflowAsync(
        AttachmentRequest request,
        bool lockBatchButton,
        bool expandReportDetails,
        CloudProfileStore? profileStore,
        IAutomaticVisionProvider? provider,
        IMaterialPdfPreparer? preparer,
        IAiAccess? pinnedAccess = null)
    {
        if (_data is not { Files: not null } data || _acts.Session is not { } session || _detached)
            return null;
        if (lockBatchButton)
        {
            if (IsAttachingMaterialBatch)
                return null;
        }
        else if (!CanAttachSingleMaterialFile)
        {
            return null;
        }

        string? root = request.Scope == MaterialDocumentScope.Shared ? data.LibraryFolder : data.ObjectFolder;
        if (root is null)
        {
            Message = "Выберите материал.";
            return null;
        }

        profileStore ??= new CloudProfileStore();
        var journal = RecognitionStore(root);
        var requests = RequestStore(data.LibraryFolder ?? root);
        var effectivePreparer = new JournalingMaterialPdfPreparer(
            MaterialPdfPreparerFactory.WrapOffThread(preparer ?? MaterialPdfPreparer ?? MaterialPdfPreparerFactory.CreateDefault()),
            journal,
            request.MaterialId);

        using var cancellation = new CancellationTokenSource();
        string initialDetail = request.SourcePaths.Count > 1
            ? $"Подготовка файлов 0/{request.SourcePaths.Count}…"
            : "Проверка и прикрепление оригинала…";
        using var operation = BeginRecognitionOperation(initialDetail, cancellation);
        _activeAttachmentCancellations.Add(cancellation);
        if (lockBatchButton)
        {
            _batchOperation = operation;
            _attachmentBatch = cancellation;
            NotifyAttachmentStateChanged();
        }
        else
        {
            _activeSingleAttachments++;
            _singleAttachmentMutating = cancellation;
            NotifyAttachmentStateChanged();
        }

        var editor = new MaterialAttachmentSession(
            _editorSessionId,
            session,
            data,
            journal,
            isActive: () => !_detached && ReferenceEquals(_acts.Session, session) && ReferenceEquals(_data, data),
            save: () => _acts.SaveWorkingSetForWorkflow(),
            captureDraft: () => _acts.CaptureDraftContent()
                ?? throw new InvalidOperationException("Черновик рабочего набора недоступен."),
            attempts: requests);

        var analyzer = new DesktopMaterialDocumentAnalyzer(
            this, data, profileStore, provider, journal, requests, cancellation,
            onAnalysisStarted: lockBatchButton ? null : () => ReleaseSingleMutationLock(cancellation));
        var workflow = new MaterialAttachmentWorkflow(effectivePreparer, editor, analyzer, pinnedAccess ?? profileStore.Access);

        var progress = new Progress<MaterialAttachmentProgress>(p =>
        {
            if (_detached) return;
            string formatted = FormatProgress(p);
            operation.Report(formatted);
            if (lockBatchButton || _attachmentBatch is null)
                BatchProgress = formatted;
            if (p.Stage is MaterialAttachmentStage.ConfirmingPersistence or MaterialAttachmentStage.Analyzing)
                Inspector.Refresh();
        });

        try
        {
            var report = await workflow.ExecuteAsync(request, progress, cancellation.Token);

            // Если операция была отменена или объект закрыт во время позднего ответа провайдера,
            // зафиксировать терминальный статус Cancelled в checkpoint, чтобы resume не применил ответ автоматически.
            if (cancellation.IsCancellationRequested || _detached)
            {
                MarkLateCancelledCheckpoints(journal, report);
            }

            if (!_detached)
            {
                var editableDocs = FindEditableDocuments(data, request.Scope, request.MaterialId);
                if (editableDocs is not null)
                {
                    foreach (var row in report.Rows)
                    {
                        if (row.DocumentId is { } docId &&
                            editableDocs.FirstOrDefault(d => d.Id == docId) is { } doc)
                        {
                            OnRecognitionEntryRecorded(doc);
                        }
                    }

                    if (request.SourcePaths.Count == 1 && report.Rows[0].DocumentId is { } singleDocId &&
                        IsSameTargetView(request.Scope, request.MaterialId))
                    {
                        SelectDocumentByIdInActiveTable(singleDocId);
                    }
                }

                Message = BuildUserMessage(report);
                PublishAttachmentReport(report, expandDetails: expandReportDetails);
                RefreshCommands();
                _acts.RefreshCounts();
                Inspector.Refresh();
            }

            operation.Complete(ToBackgroundTaskState(report.Status), BuildUserMessage(report));
            return report;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            const string detail = "Прикрепление и распознавание отменены.";
            if (!_detached) Message = detail;
            operation.Complete(BackgroundTaskState.Cancelled, detail);
            return null;
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            string detail = "Ошибка обработки. " + error.Message;
            if (!_detached) Message = detail;
            operation.Complete(BackgroundTaskState.Failed, detail);
            return null;
        }
        finally
        {
            _activeAttachmentCancellations.Remove(cancellation);
            if (lockBatchButton)
            {
                _batchOperation = null;
                _attachmentBatch = null;
                if (!IsAttachingMaterialBatch)
                    BatchProgress = "";
                NotifyAttachmentStateChanged();
            }
            else
            {
                if (ReferenceEquals(_singleAttachmentMutating, cancellation))
                    _singleAttachmentMutating = null;
                if (_activeSingleAttachments > 0)
                    _activeSingleAttachments--;
                if (!IsAttachingMaterialBatch)
                    BatchProgress = "";
                NotifyAttachmentStateChanged();
            }
        }
    }

    private static void MarkLateCancelledCheckpoints(JsonRecognitionStore journal, MaterialAttachmentBatchReport report)
    {
        foreach (var row in report.Rows)
        {
            if (row.JobId is not { } jobId || row.PersistenceState == MaterialPersistenceState.ConfirmedDraft)
                continue;
            try
            {
                var state = journal.ReadCheckpoint(jobId);
                if (state.Progress == MaterialRecognitionProgress.ResultReady)
                    journal.SaveCheckpoint(state with { Progress = MaterialRecognitionProgress.Cancelled });
            }
            catch (Exception ex) when (CloudProfilesDialog.IsSettingsError(ex) || ex is System.Text.Json.JsonException)
            {
                // Не нарушать завершение отмены из-за недоступности журнала.
            }
        }
    }

    private bool IsSameTargetView(MaterialDocumentScope scope, Guid materialId) =>
        scope == MaterialDocumentScope.Shared
            ? IsLibraryMode && _data?.CurrentCard?.Id == materialId
            : !IsLibraryMode && (IsAllDocumentsMode || _data?.CurrentObjectMaterial?.Id == materialId);

    private static string FormatProgress(MaterialAttachmentProgress p)
    {
        string stage = p.Stage switch
        {
            MaterialAttachmentStage.Preparing => "Подготовка",
            MaterialAttachmentStage.Importing => "Импорт",
            MaterialAttachmentStage.ConfirmingPersistence => "Сохранение",
            MaterialAttachmentStage.Analyzing => "Анализ",
            _ => "Обработка"
        };
        string suffix = string.IsNullOrWhiteSpace(p.CurrentOriginalName) ? "" : $" · {p.CurrentOriginalName}";
        return $"{stage} {p.CurrentIndex}/{p.TotalCount}{suffix}";
    }

    private static string BuildUserMessage(MaterialAttachmentBatchReport report)
    {
        if (report.TotalCount == 1)
        {
            var row = report.Rows[0];
            if (row.ImportOutcome == MaterialImportOutcome.Failed && row.Stage == MaterialAttachmentStage.Preparing)
                return "Не удалось прочитать исходный файл. " + (row.SafeReason ?? "Файл недоступен или повреждён.");
            if (row.ImportOutcome == MaterialImportOutcome.Duplicate && row.PersistenceState == MaterialPersistenceState.ConfirmedSaved)
                return "Этот оригинал уже прикреплён к материалу.";
            if (row.ImportOutcome == MaterialImportOutcome.Failed)
                return row.SafeReason ?? "Не удалось прикрепить документ.";
            if (!string.IsNullOrWhiteSpace(row.SafeReason))
                return row.SafeReason;
        }

        string apiNotice = report.ApiStoppedEarly && report.ApiStopReason is { } stop
            ? $" Облачная отправка остановлена: {new CloudRequestException(stop).Message}"
            : string.Empty;
        return report.Summary + apiNotice;
    }

    private static BackgroundTaskState ToBackgroundTaskState(MaterialAttachmentBatchStatus status) => status switch
    {
        MaterialAttachmentBatchStatus.Completed => BackgroundTaskState.Completed,
        MaterialAttachmentBatchStatus.Warning => BackgroundTaskState.Warning,
        MaterialAttachmentBatchStatus.Failed => BackgroundTaskState.Failed,
        MaterialAttachmentBatchStatus.Cancelled => BackgroundTaskState.Cancelled,
        _ => BackgroundTaskState.Warning
    };

    private static IReadOnlyList<MaterialDocument>? FindEditableDocuments(ObjectData data, MaterialDocumentScope scope, Guid materialId) =>
        scope switch
        {
            MaterialDocumentScope.Shared when data.Catalog.Material(materialId) is { IsArchived: false } card => card.Documents,
            MaterialDocumentScope.Object => data.Catalog.ObjectMaterial(materialId)?.Documents,
            _ => null
        };

    internal async Task ReanalyzeCurrentDocumentAsync(
        Func<IReadOnlyList<DocumentPageGroup>, DocumentPageGroup?> chooseGroup,
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null)
    {
        if (_data is not { } data || CurrentDocument is not { } doc || _detached || _recognitionJobs.ContainsKey(doc.Id))
            return;

        profileStore ??= new CloudProfileStore();
        // Захват снимка политики доступа к ИИ синхронно до первого await (TZ §5.2).
        var snapshot = profileStore.Access.GetSnapshot();
        bool allowApi = snapshot.Allows(AiPurpose.MaterialRecognition);

        CommitAllWorkspaceEdits();
        if (data.CaptureRecognitionOriginal(doc) is not { Version: not null } attachment ||
            !SupportsAutomaticRecognition(attachment.Path))
        {
            Message = "Выберите неизменённый оригинал PDF, JPEG или PNG.";
            return;
        }

        using var cancellation = new CancellationTokenSource();
        using var operation = BeginRecognitionOperation("Выполняется повторный анализ оригинала…", cancellation);
        var history = RecognitionStore(attachment.Root);
        var requests = RequestStore(data.LibraryFolder ?? attachment.Root);
        using var owner = history.TryOwnDocument(attachment.Version ?? attachment.Document.Id);
        if (owner is null)
        {
            const string busy = "Эта версия уже обрабатывается в другом экземпляре DocSet.";
            Message = busy;
            operation.Complete(BackgroundTaskState.Warning, busy);
            return;
        }

        _recognitionJobs[doc.Id] = cancellation;
        OnPropertyChanged(nameof(IsRecognizingDocument));
        var dispatcher = Dispatcher.CurrentDispatcher;
        data.Changed += RevokeIfOriginalChanged;

        try
        {
            var images = new WindowsPageImages();
            var pdf = new LocalPdfText();
            var ocr = new TesseractImageOcr();
            var selector = new DocumentPageSelector(pdf, images, ocr);

            await LocalAnalysis.WaitAsync(cancellation.Token);
            DocumentPageSelection plan;
            try
            {
                plan = await Task.Run(() => selector.PrepareAsync(attachment.Path, cancellation.Token), cancellation.Token);
            }
            finally
            {
                LocalAnalysis.Release();
            }

            RevokeIfOriginalChanged(null, EventArgs.Empty);
            if (!string.Equals(plan.Source.Sha256, attachment.Baseline.FileHash, StringComparison.OrdinalIgnoreCase))
                cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();

            int maxPages = allowApi ? snapshot.Route?.MaxPages ?? CloudProfile.PageLimit : CloudProfile.PageLimit;
            var eligible = plan.Groups.Where(candidate => plan.CloudRestriction(candidate, maxPages) is null).ToArray();
            DocumentPageGroup? group = null;
            if (eligible.Length > 0)
            {
                group = eligible.Length == 1 ? eligible[0] : chooseGroup(eligible);
                if (group is null)
                {
                    Message = "Обработка отменена.";
                    operation.Complete(BackgroundTaskState.Cancelled, Message);
                    return;
                }
            }

            using var http = allowApi && provider is null
                ? profileStore.CreateTransport(snapshot, AiPurpose.MaterialRecognition, capture: true)
                : null;
            ICloudVisionProvider[] providers = !allowApi ? [] : provider is not null ? [provider] : CloudProfilesDialog.Providers(http!);
            var cloud = new CloudRecognition(pdf, images, ocr, providers, history);
            var recognition = new AutomaticMaterialRecognition(selector, cloud);

            // Сначала проверяем совместимый сохранённый ответ без сетевой отправки (TZ §5.2).
            AutomaticRecognitionEntry entry;
            if (allowApi && group is not null && profileStore.Access.IsCurrent(snapshot, AiPurpose.MaterialRecognition))
            {
                var cached = await Task.Run(() => recognition.ReadPreparedAsync(
                    attachment, plan, snapshot, profileStore.Access, cancellation.Token, group, requests,
                    retry: false, record: _ => { }, cachedOnly: true), cancellation.Token);
                if (cached.Cloud is { Pending: false, Failure: null })
                {
                    entry = cached;
                }
                else
                {
                    Func<CloudRepeatApproval, CancellationToken, Task<bool>> confirmRepeat = async (repeat, pending) =>
                        await dispatcher.InvokeAsync(() => !pending.IsCancellationRequested &&
                            ConfirmAction?.Invoke(CloudProfileStore.DescribeRepeat(repeat)) == true);
                    entry = await Task.Run(() => recognition.ReadPreparedAsync(
                        attachment, plan, snapshot, profileStore.Access, cancellation.Token, group, requests,
                        retry: false, record: item => history.RecordAutomatic(item),
                        confirmAdditionalCharge: confirmRepeat), cancellation.Token);
                }
            }
            else
            {
                entry = await Task.Run(() => recognition.ReadPreparedAsync(
                    attachment, plan, AiAccessSnapshot.LocalOnly(), profileStore.Access, cancellation.Token, group, requests,
                    retry: false, record: item => history.RecordAutomatic(item)), cancellation.Token);
            }

            history.RecordAutomatic(entry);
            bool currentOriginal = !_detached && data.IsCurrentRecognitionOriginal(attachment);
            bool policyStillCurrent = entry.Cloud is null || profileStore.Access.IsCurrent(snapshot, AiPurpose.MaterialRecognition);
            if (currentOriginal && !cancellation.IsCancellationRequested && policyStillCurrent &&
                (doc.Scope != MaterialDocumentScope.Shared || _acts.Session?.Library.HasCurrentRevision() == true))
            {
                CommitAllWorkspaceEdits();
                var issue = ApplyEntry(data, attachment, entry, history);
                operation.Complete(RecognitionOutcome(entry, issue is not null), issue ?? entry.Detail);
                OnRecognitionEntryRecorded(doc);
            }
            else
            {
                if (entry.Status is not (AutomaticRecognitionStatus.Cancelled or AutomaticRecognitionStatus.Uncertain))
                {
                    entry = entry with
                    {
                        Detail = "Результат сохранён без применения. Проверьте политику доступа и версию оригинала.",
                        WriteBlocks = entry.Fields.Select(f => new RecognitionWriteBlock(f.Field,
                            "Обработка отменена или оригинал изменился.")).ToArray()
                    };
                    history.RecordAutomatic(entry);
                }
                OnRecognitionEntryRecorded(doc);
                if (!_detached && ReferenceEquals(CurrentDocument, doc))
                    Message = entry.Detail;
                operation.Complete(BackgroundTaskState.Warning, entry.Detail);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_detached) Message = "Распознавание отменено.";
            operation.Complete(BackgroundTaskState.Cancelled, "Распознавание отменено.");
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            string detail = "Ошибка обработки. " + error.Message;
            if (!_detached) Message = detail;
            operation.Complete(BackgroundTaskState.Failed, detail);
        }
        finally
        {
            data.Changed -= RevokeIfOriginalChanged;
            if (_recognitionJobs.GetValueOrDefault(doc.Id) == cancellation)
                _recognitionJobs.Remove(doc.Id);
            OnPropertyChanged(nameof(IsRecognizingDocument));
        }

        void RevokeIfOriginalChanged(object? sender, EventArgs args)
        {
            if (_detached || !data.IsCurrentRecognitionOriginal(attachment))
                cancellation.Cancel();
        }
    }

    internal async Task ApplySavedAutomaticRecognitionAsync(Guid? resultId = null, Requisite? selectedField = null)
    {
        if (_data is not { } data || CurrentDocument is not { } doc || _recognitionJobs.ContainsKey(doc.Id)) return;
        try
        {
            CommitAllWorkspaceEdits();
            var attachment = data.CaptureRecognitionOriginal(doc);
            var entry = attachment is null ? null : ReadAutomaticHistory()
                .Where(item => (resultId is null || item.Id == resultId) && item.MayApplyFields && item.MatchesTarget(attachment))
                .Select(item => ReadSavedAnswer(item, RequestStore(data.LibraryFolder ?? attachment.Root)))
                .FirstOrDefault(item => item is not null);
            if (attachment is null || entry is null || !data.IsCurrentRecognitionOriginal(attachment))
            {
                Message = "Для этой версии оригинала нет сохранённого результата, пригодного для записи.";
                return;
            }
            if (entry.Cloud is not null)
            {
                var plan = await LoadRecognitionReplayOriginalAsync(entry, attachment);
                var group = plan is { Groups.Count: 1 } ? plan.Groups[0] : null;
                if (plan is null || group is null || entry.Group is not { } previous ||
                    group.FirstPage != previous.FirstPage || group.LastPage != previous.LastPage ||
                    !AutomaticMaterialRecognition.HasSingleCardScope(plan, group) ||
                    _data != data || _detached ||
                    _recognitionJobs.ContainsKey(doc.Id) || !data.IsCurrentRecognitionOriginal(attachment))
                {
                    Message = "Не удалось подтвердить исходную версию и границы экземпляра для локального повтора.";
                    return;
                }
                var fields = CloudRecognition.VerifySavedFields(entry.Fields, plan, entry.Pages, previous.Kind);
                var kind = fields.FirstOrDefault(field => field.Field == Requisite.Type)?.Value is { } label
                    ? Enum.GetValues<RecognizedKind>().FirstOrDefault(candidate => RequisiteRules.Label(candidate) == label, group.Kind)
                    : group.Kind;
                entry = AutomaticMaterialRecognition.Evaluate(entry with { Fields = fields }, kind, plan);
            }
            CommitAllWorkspaceEdits();
            ApplyEntry(data, attachment, entry, RecognitionStore(attachment.Root), savePending: true, confirmedField: selectedField);
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            Message = "Ошибка применения сохранённого результата. " + error.Message;
        }
    }

    internal static BackgroundTaskState RecognitionOutcome(AutomaticRecognitionEntry entry, bool needsReview) =>
        (entry.Status, entry.TechnicalResult) switch
        {
            (AutomaticRecognitionStatus.Uncertain, _) => BackgroundTaskState.Warning,
            (AutomaticRecognitionStatus.Cancelled, _) or (_, RecognitionTechnicalResult.Cancelled) => BackgroundTaskState.Cancelled,
            (AutomaticRecognitionStatus.Error, _) or (_, RecognitionTechnicalResult.LocalError or RecognitionTechnicalResult.ApiError) =>
                BackgroundTaskState.Failed,
            (AutomaticRecognitionStatus.Recognized, RecognitionTechnicalResult.NotRequested or RecognitionTechnicalResult.Received)
                when !needsReview => BackgroundTaskState.Completed,
            _ => BackgroundTaskState.Warning
        };

    private string? ApplyEntry(ObjectData data, AttachedMaterialDocument attachment,
        AutomaticRecognitionEntry entry, JsonRecognitionStore history, bool savePending = false, Requisite? confirmedField = null,
        Action<string, IReadOnlyList<Requisite>>? beforeSave = null)
    {
        if (!entry.MatchesTarget(attachment)) return "Ответ относится к другой версии оригинала или карточке.";
        history.RecordAutomatic(entry);
        if (attachment.Document.Scope == MaterialDocumentScope.Shared && _acts.Session?.Library.HasCurrentRevision() != true)
            return "Общая библиотека изменилась в другой сессии. Ответ сохранён для проверки.";
        var before = attachment.Document.Snapshot();
        bool changed = data.ApplyAutomaticRequisites(attachment, entry, out var appliedFields, out var writeBlocks, confirmedField);
        var doc = attachment.Document;
        var conflicts = CollectInFlightConflicts(doc, entry);
        if (conflicts.Length > 0)
            entry = entry with
            {
                Status = AutomaticRecognitionStatus.Review, Conflicts = conflicts,
                Detail = "На проверке. Сравните текущие и предложенные значения в истории распознавания."
            };
        else if (entry.Status == AutomaticRecognitionStatus.Review &&
            (appliedFields.Count > 0 || entry.Applied && entry.AppliedFields is { Count: > 0 }))
            entry = entry with
            {
                Detail = string.Join(" ", new[] { "Реквизиты обработаны. Результат по каждому полю указан в истории.",
                    doc.CompletenessWarning }.OfType<string>())
            };
        else if (entry.Status == AutomaticRecognitionStatus.Recognized && doc.CompletenessWarning is { } missing)
            entry = entry with { Status = AutomaticRecognitionStatus.Partial, Detail = missing };
        if (changed) beforeSave?.Invoke(AttachedMaterialDocument.Fingerprint(doc), appliedFields);
        bool saved = (!changed && !savePending) || _acts.Save();
        // The compatibility save commits the recognized fields. Undo restores them as a new working-set edit.
        if (saved && changed) data.KeepSavedRecognitionUndo(attachment, before);
        var previous = entry.Applied ? entry.AppliedFields ?? [] : [];
        var pending = (entry.PendingFields ?? (!entry.Applied ? entry.AppliedFields : null) ?? [])
            .Where(MatchesCard).Concat(appliedFields).Distinct().ToArray();
        var written = saved ? previous.Concat(pending).Distinct().ToArray() : previous;
        var outcomes = (entry.WriteBlocks ?? []).Where(block => confirmedField is not null && block.Field != confirmedField)
            .Concat(writeBlocks).Where(block => !written.Contains(block.Field) || block.Field == confirmedField).ToArray();
        var confirmed = entry.UserConfirmedFields ?? [];
        if (saved && confirmedField is { } key && appliedFields.Contains(key))
            confirmed = confirmed.Append(key).Distinct().ToArray();
        entry = entry with { Applied = entry.Applied || saved && (changed || written.Count > 0), AppliedFields = written,
            PendingFields = saved ? [] : pending, WriteBlocks = outcomes, UserConfirmedFields = confirmed };
        history.RecordAutomatic(entry);
        OnRecognitionEntryRecorded(doc);
        if (ReferenceEquals(CurrentDocument, doc))
            Message = !saved ? "Ответ сохранён. Повторить запись можно из истории распознавания." :
                confirmedField is null ? entry.Detail :
                appliedFields.Contains(confirmedField.Value) ? "Выбранный реквизит сохранён." :
                writeBlocks.FirstOrDefault()?.Reason ?? "Выбранный реквизит не записан.";
        return !saved ? "Ответ сохранён. Повторить запись можно из истории распознавания." :
            entry.TechnicalResult is RecognitionTechnicalResult.Received or RecognitionTechnicalResult.NotRequested ? null : entry.Detail;

        bool MatchesCard(Requisite key)
        {
            var field = entry.Fields.FirstOrDefault(value => value.Field == key);
            if (field is null) return false;
            return key switch
            {
                Requisite.Type => string.Equals(doc.Kind, field.Value, StringComparison.OrdinalIgnoreCase),
                Requisite.Number => doc.Number == field.Value,
                Requisite.Date => doc.Dates.DocumentDate == field.StructuredDate,
                Requisite.ValidFrom => doc.Dates.ValidFrom == field.StructuredDate,
                Requisite.Expiration => doc.Dates.ValidUntil == field.StructuredDate,
                Requisite.PageCount => int.TryParse(field.Value, out int sheets) && doc.SheetCount == sheets,
                _ => false
            };
        }
    }

    private static RecognitionConflict[] CollectInFlightConflicts(MaterialDocument doc, AutomaticRecognitionEntry entry)
    {
        if (!entry.MayApplyFields) return [];
        return entry.Fields.Where(field => field.Verification == Verification.FormatValid)
            .Select(field => field.Field switch
            {
                Requisite.Type when doc.Kind.Length > 0 && doc.Kind != ObjectData.PendingDocumentKind &&
                    !string.Equals(field.Value, doc.Kind, StringComparison.OrdinalIgnoreCase) && field.Value is { } kind =>
                    new RecognitionConflict(field.Field, doc.Kind, kind),
                Requisite.Number when doc.Number.Length > 0 && field.Value is { } number && number != doc.Number =>
                    new RecognitionConflict(field.Field, doc.Number, number),
                Requisite.Date => CompareDate(doc.Dates.DocumentDate, field),
                Requisite.ValidFrom => CompareDate(doc.Dates.ValidFrom, field),
                Requisite.Expiration => CompareDate(doc.Dates.ValidUntil, field),
                _ => null
            })
            .OfType<RecognitionConflict>()
            .ToArray();

        static RecognitionConflict? CompareDate(MaterialDate? card, RecognizedField field) =>
            card is not null && field.StructuredDate is { } candidate &&
            (card.Value != candidate.Value || card.Meaning != candidate.Meaning || card.State != candidate.State)
                ? new(field.Field, DisplayDate(card), DisplayDate(candidate)) : null;

        static string DisplayDate(MaterialDate date) => date.Value is { } value
            ? $"{value} · {MaterialDocumentDates.DateMeaningLabel(date.Meaning)}" : date.Original;
    }

    private static AutomaticRecognitionEntry? ReadSavedAnswer(AutomaticRecognitionEntry entry, JsonRecognitionStore requests)
    {
        if (entry.Cloud is null && entry.TechnicalResult == RecognitionTechnicalResult.NotRequested ||
            entry.Status is AutomaticRecognitionStatus.Recognized or AutomaticRecognitionStatus.Partial or AutomaticRecognitionStatus.Review &&
            entry.Cloud is { Failure: null, Pending: false }) return entry;
        if (entry.RequestKey is null || requests.ReadAutomaticAttempt(entry.RequestKey) is not
            { State: AutomaticCloudState.Succeeded, Answer: { Ambiguous: false } answer } cached ||
            cached.Operation.Id != entry.Cloud?.Id) return null;
        return entry with
        {
            Cloud = cached.Operation, Fields = answer.Fields,
            Status = AutomaticRecognitionStatus.Review, Detail = "Ответ восстановлен из истории попытки."
        };
    }

    private static void RecordPreparationFailureSafe(JsonRecognitionStore journal, Guid materialId, MaterialPdfPreparationFailureKind kind)
    {
        if (kind is MaterialPdfPreparationFailureKind.None or MaterialPdfPreparationFailureKind.Cancelled)
            return;
        try
        {
            Exception error = kind switch
            {
                MaterialPdfPreparationFailureKind.SourceNotFound => new FileNotFoundException(),
                MaterialPdfPreparationFailureKind.SourceUnreadable => new IOException("Source unreadable"),
                _ => new InvalidDataException(kind.ToString())
            };
            journal.RecordAttachmentFailure(materialId, readingSource: true, error);
        }
        catch (Exception logError) when (CloudProfilesDialog.IsSettingsError(logError))
        {
            System.Diagnostics.Trace.TraceWarning("Не записана диагностика прикрепления ({0:X8}).", logError.HResult);
        }
    }

    private static JsonRecognitionStore RequestStore(string root) =>
        new(Path.Combine(root, ".docset", "automatic-requests"));

    private static JsonRecognitionStore RecognitionStore(string root) =>
        new(Path.Combine(root, ".docset", "recognition"));

    private sealed class JournalingMaterialPdfPreparer(
        IMaterialPdfPreparer inner,
        JsonRecognitionStore journal,
        Guid materialId) : IMaterialPdfPreparer
    {
        public async Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            var result = await inner.PrepareAsync(sourcePath, cancellationToken);
            if (!result.IsSuccess)
                RecordPreparationFailureSafe(journal, materialId, result.FailureKind);
            return result;
        }
    }

    private sealed class PrePreparedMaterialPdfPreparer(MaterialPdfPreparationResult prePrepared) : IMaterialPdfPreparer, IDisposable
    {
        private int _used;

        public Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _used, 1) != 0)
                throw new InvalidOperationException("Предварительно подготовленный PDF уже использован.");
            return Task.FromResult(prePrepared);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _used, 1) == 0)
                prePrepared.Dispose();
        }
    }

    private sealed class DispatchNotifyingProvider(IAutomaticVisionProvider inner, Action onStart) : IAutomaticVisionProvider
    {
        public CloudProviderKind Kind => inner.Kind;

        public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
            inner.ExtractAsync(profile, input, cancellationToken);

        public Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken)
        {
            onStart();
            return inner.ExtractRequisitesAsync(profile, input, cancellationToken);
        }
    }

    private sealed class DesktopMaterialDocumentAnalyzer(
        MaterialsViewModel owner,
        ObjectData data,
        CloudProfileStore profileStore,
        IAutomaticVisionProvider? customProvider,
        JsonRecognitionStore history,
        JsonRecognitionStore requests,
        CancellationTokenSource outerCancellation,
        Action? onAnalysisStarted = null) : IMaterialDocumentAnalyzer
    {
        public async Task<MaterialDocumentAnalysisResult> AnalyzeAsync(
            MaterialDocumentAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            onAnalysisStarted?.Invoke();
            var doc = FindEditableDocuments(data, request.Scope, request.MaterialId)
                ?.SingleOrDefault(d => d.Id == request.DocumentId);
            var attachment = doc is null ? null : data.CaptureRecognitionOriginal(doc);
            if (doc is null || attachment is null || attachment.Version != request.VersionId ||
                !string.Equals(attachment.Baseline.FileHash, request.PdfSha256, StringComparison.OrdinalIgnoreCase) ||
                !data.IsCurrentRecognitionOriginal(attachment))
            {
                return new MaterialDocumentAnalysisResult(
                    MaterialAnalysisOutcome.NeedsReview,
                    MaterialAnalysisChannel.None,
                    MaterialFieldsSaveOutcome.NotApplicable,
                    SafeDetail: "Оригинал изменился или недоступен.",
                    SuggestedAction: MaterialRowAction.OpenHistory);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, outerCancellation.Token);
            owner._recognitionJobs[doc.Id] = linked;
            owner.OnPropertyChanged(nameof(IsRecognizingDocument));
            var dispatcher = Dispatcher.CurrentDispatcher;
            data.Changed += RevokeIfOriginalChanged;

            int apiDispatched = 0;
            bool allowApi = request.AllowApiForThisItem && request.PolicySnapshot.Allows(AiPurpose.MaterialRecognition);
            CloudProfile? profile = allowApi ? BuildProfileFromSnapshot(request.PolicySnapshot) : null;

            bool CanSend() =>
                !linked.IsCancellationRequested &&
                !owner._detached &&
                profileStore.Access.IsCurrent(request.PolicySnapshot, AiPurpose.MaterialRecognition) &&
                (request.CanDispatch?.Invoke() ?? true);

            void OnTransportStart()
            {
                if (!CanSend())
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                request.OnApiTransportStarted?.Invoke();
                Interlocked.Exchange(ref apiDispatched, 1);
            }

            try
            {
                var images = new WindowsPageImages();
                var pdf = new LocalPdfText();
                var ocr = new TesseractImageOcr();
                var selector = new DocumentPageSelector(pdf, images, ocr);

                await LocalAnalysis.WaitAsync(linked.Token);
                DocumentPageSelection plan;
                try
                {
                    plan = await Task.Run(() => selector.PrepareAsync(attachment.Path, linked.Token), linked.Token);
                }
                finally
                {
                    LocalAnalysis.Release();
                }

                RevokeIfOriginalChanged(null, EventArgs.Empty);
                if (!string.Equals(plan.Source.Sha256, attachment.Baseline.FileHash, StringComparison.OrdinalIgnoreCase))
                    linked.Cancel();
                linked.Token.ThrowIfCancellationRequested();

                using var http = allowApi && customProvider is null
                    ? profileStore.CreateTransport(request.PolicySnapshot, AiPurpose.MaterialRecognition, capture: true)
                    : null;

                ICloudVisionProvider[] providers = !allowApi
                    ? []
                    : customProvider is not null
                        ? [new DispatchNotifyingProvider(customProvider, OnTransportStart)]
                        : CloudProfilesDialog.Providers(http!)
                            .OfType<IAutomaticVisionProvider>()
                            .Select(item => (ICloudVisionProvider)new DispatchNotifyingProvider(item, OnTransportStart))
                            .ToArray();

                var cloud = new CloudRecognition(pdf, images, ocr, providers, history);
                var recognition = new AutomaticMaterialRecognition(selector, cloud);

                var entry = await Task.Run(() => recognition.ReadPreparedAsync(
                    attachment,
                    plan,
                    profile,
                    CanSend,
                    linked.Token,
                    group: null,
                    attempts: requests,
                    retry: false,
                    record: item =>
                    {
                        history.RecordAutomatic(item);
                        if (item is { Status: AutomaticRecognitionStatus.Pending, Cloud.Pending: true })
                            _ = dispatcher.InvokeAsync(() =>
                            {
                                if (!owner._detached && !linked.IsCancellationRequested &&
                                    ReferenceEquals(owner.CurrentDocument, attachment.Document))
                                    owner.Message = $"Выполняется облачный запрос. Листы {string.Join(", ", item.Pages)}.";
                            });
                    },
                    budgetGroupId: request.BatchId,
                    financialApproval: null,
                    confirmAdditionalCharge: null,
                    authorizedBatchMaximum: null,
                    jobId: request.JobId,
                    cachedOnly: false,
                    explicitOriginalConsent: false,
                    repeatApproval: null,
                    policyRevision: request.PolicySnapshot.PolicyRevision), linked.Token);

                bool cancelledOrDetached = linked.IsCancellationRequested || owner._detached ||
                    !data.IsCurrentRecognitionOriginal(attachment);

                if (cancelledOrDetached)
                {
                    if (entry.Status is not (AutomaticRecognitionStatus.Cancelled or AutomaticRecognitionStatus.Uncertain))
                    {
                        entry = entry with
                        {
                            Detail = "Результат сохранён без применения. Проверьте согласие, состояние обработки и версию оригинала.",
                            WriteBlocks = entry.Fields.Select(field => new RecognitionWriteBlock(field.Field,
                                "Обработка отменена или оригинал изменился.")).ToArray()
                        };
                    }
                }
                else if (entry.MayApplyFields &&
                    entry.TechnicalResult is RecognitionTechnicalResult.Received or RecognitionTechnicalResult.NotRequested)
                {
                    var conflicts = CollectInFlightConflicts(doc, entry);
                    if (conflicts.Length > 0)
                    {
                        entry = entry with
                        {
                            Status = AutomaticRecognitionStatus.Review,
                            Conflicts = (entry.Conflicts ?? []).Concat(conflicts).Distinct().ToArray(),
                            Detail = "На проверке. Сравните текущие и предложенные значения в истории распознавания."
                        };
                    }
                }

                bool sentApi = Volatile.Read(ref apiDispatched) != 0 || entry.Cloud?.Dispatched == true;
                var channel = sentApi
                    ? MaterialAnalysisChannel.Api
                    : entry.Cloud is not null
                        ? MaterialAnalysisChannel.Cache
                        : MaterialAnalysisChannel.Local;

                var outcome = MapAnalysisOutcome(entry);
                bool stopApi = entry.Cloud?.Failure is CloudFailure.Unauthorized or CloudFailure.Billing or
                    CloudFailure.ConsentRevoked or CloudFailure.Configuration or CloudFailure.MissingKey or
                    CloudFailure.RateLimit or CloudFailure.BudgetUnavailable;

                return new MaterialDocumentAnalysisResult(
                    outcome,
                    channel,
                    MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: sentApi,
                    StopRemainingApiRequests: stopApi,
                    ApiStopReason: stopApi ? entry.Cloud?.Failure : null,
                    SafeDetail: entry.Detail,
                    SuggestedAction: MaterialRowAction.OpenHistory,
                    Entry: entry);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                bool sentApi = Volatile.Read(ref apiDispatched) != 0;
                var entry = new AutomaticRecognitionEntry(
                    Guid.NewGuid(),
                    attachment.Document.Id,
                    attachment.MaterialId,
                    attachment.Version,
                    attachment.Baseline.FileHash!,
                    DateTimeOffset.UtcNow,
                    sentApi ? AutomaticRecognitionStatus.Uncertain : AutomaticRecognitionStatus.Cancelled,
                    sentApi
                        ? "Обработка отменена после начала отправки. Исход облачного запроса неизвестен."
                        : "Распознавание отменено.",
                    [],
                    [],
                    JobId: request.JobId,
                    ObjectId: attachment.ObjectId);
                return new MaterialDocumentAnalysisResult(
                    sentApi ? MaterialAnalysisOutcome.Unknown : MaterialAnalysisOutcome.Cancelled,
                    sentApi ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.None,
                    MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: sentApi,
                    SafeDetail: entry.Detail,
                    SuggestedAction: sentApi ? MaterialRowAction.OpenHistory : MaterialRowAction.RetryAnalysis,
                    Entry: entry);
            }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            {
                bool sentApi = Volatile.Read(ref apiDispatched) != 0;
                var entry = new AutomaticRecognitionEntry(
                    Guid.NewGuid(),
                    attachment.Document.Id,
                    attachment.MaterialId,
                    attachment.Version,
                    attachment.Baseline.FileHash!,
                    DateTimeOffset.UtcNow,
                    sentApi ? AutomaticRecognitionStatus.Uncertain : AutomaticRecognitionStatus.Error,
                    "Ошибка обработки. " + error.Message,
                    [],
                    [],
                    JobId: request.JobId,
                    ObjectId: attachment.ObjectId);
                return new MaterialDocumentAnalysisResult(
                    sentApi ? MaterialAnalysisOutcome.Unknown : MaterialAnalysisOutcome.Error,
                    sentApi ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.Local,
                    MaterialFieldsSaveOutcome.NotApplicable,
                    ApiRequestSent: sentApi,
                    SafeDetail: entry.Detail,
                    SuggestedAction: MaterialRowAction.OpenHistory,
                    Entry: entry);
            }
            finally
            {
                data.Changed -= RevokeIfOriginalChanged;
                if (owner._recognitionJobs.GetValueOrDefault(doc.Id) == linked)
                    owner._recognitionJobs.Remove(doc.Id);
                owner.OnPropertyChanged(nameof(IsRecognizingDocument));
            }

            void RevokeIfOriginalChanged(object? sender, EventArgs args)
            {
                if (owner._detached || !data.IsCurrentRecognitionOriginal(attachment))
                    linked.Cancel();
            }
        }

        private static CloudProfile BuildProfileFromSnapshot(AiAccessSnapshot snapshot)
        {
            var route = snapshot.Route!;
            return new CloudProfile(
                snapshot.ProfileId!.Value,
                snapshot.ProfileName ?? "Активный профиль",
                route.Provider,
                route.Endpoint,
                route.Model,
                route.OutputFormat,
                route.TokenParameter,
                route.MaxPages,
                route.MaxRequestMiB,
                route.MaxOutputTokens,
                Enabled: true,
                EnableThinking: route.EnableThinking);
        }

        private static MaterialAnalysisOutcome MapAnalysisOutcome(AutomaticRecognitionEntry entry)
        {
            if (entry.TechnicalResult == RecognitionTechnicalResult.Uncertain)
                return MaterialAnalysisOutcome.Unknown;
            if (entry.TechnicalResult == RecognitionTechnicalResult.Cancelled)
                return MaterialAnalysisOutcome.Cancelled;
            if (entry.TechnicalResult is RecognitionTechnicalResult.ApiError or RecognitionTechnicalResult.InvalidResponse or RecognitionTechnicalResult.LocalError)
                return MaterialAnalysisOutcome.Error;
            return entry.Status switch
            {
                AutomaticRecognitionStatus.Recognized => MaterialAnalysisOutcome.Full,
                AutomaticRecognitionStatus.Partial => MaterialAnalysisOutcome.Partial,
                AutomaticRecognitionStatus.Cancelled => MaterialAnalysisOutcome.Cancelled,
                AutomaticRecognitionStatus.Uncertain or AutomaticRecognitionStatus.Pending => MaterialAnalysisOutcome.Unknown,
                AutomaticRecognitionStatus.Error => MaterialAnalysisOutcome.Error,
                _ => MaterialAnalysisOutcome.NeedsReview
            };
        }
    }
}
