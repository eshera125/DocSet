using System.IO;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Recognition;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.ViewModels;

public sealed class MaterialAttachmentReportRowViewModel(
    MaterialAttachmentRowReport row,
    Guid? batchId = null,
    MaterialDocumentScope? scope = null,
    Guid? materialId = null)
{
    public MaterialAttachmentRowReport Row { get; } = row;
    public Guid? BatchId { get; } = batchId;
    public MaterialDocumentScope? Scope { get; } = scope;
    public Guid? MaterialId { get; } = materialId;
    public int SequenceNumber => Row.SequenceNumber;
    public string OriginalName => Row.OriginalName;
    public string FileDisplay =>
        Row.WasConverted && !string.IsNullOrWhiteSpace(Row.PdfVersionName)
            ? $"{Row.OriginalName} → {Row.PdfVersionName}"
            : Row.OriginalName;

    public string ImportOutcomeText => Row.ImportOutcome switch
    {
        MaterialImportOutcome.Saved => "Сохранён",
        MaterialImportOutcome.Draft => "В черновике",
        MaterialImportOutcome.Duplicate => "Дубликат",
        MaterialImportOutcome.Failed => "Не прикреплено",
        MaterialImportOutcome.CancelledOrNotStarted => "Не начато/отменено",
        _ => Row.ImportOutcome.ToString()
    };

    public string ChannelText => Row.AnalysisChannel switch
    {
        MaterialAnalysisChannel.Local => "Локально",
        MaterialAnalysisChannel.Api => "API",
        MaterialAnalysisChannel.Cache => "Кэш",
        _ => "Без отправки"
    };

    public string AnalysisOutcomeText => Row.AnalysisOutcome switch
    {
        MaterialAnalysisOutcome.Full => "Полностью",
        MaterialAnalysisOutcome.Partial => "Частично",
        MaterialAnalysisOutcome.NeedsReview => "Проверка",
        MaterialAnalysisOutcome.Error => "Ошибка",
        MaterialAnalysisOutcome.Cancelled => "Отменено",
        MaterialAnalysisOutcome.Unknown => "Неизвестно",
        _ => "Не запускался"
    };

    public string FieldsSaveText => Row.FieldsSaveOutcome switch
    {
        MaterialFieldsSaveOutcome.Saved => "Записаны",
        MaterialFieldsSaveOutcome.DeferredToDraft => "В черновике",
        MaterialFieldsSaveOutcome.BlockedOrFailed => "Не записаны",
        _ => "—"
    };

    public string SafeReason => !string.IsNullOrWhiteSpace(Row.SafeReason)
        ? Row.SafeReason!
        : Row.ImportOutcome switch
        {
            MaterialImportOutcome.Duplicate => "Оригинал уже прикреплён к материалу.",
            MaterialImportOutcome.Saved when Row.AnalysisOutcome == MaterialAnalysisOutcome.Full => "Оригинал сохранён, реквизиты распознаны.",
            MaterialImportOutcome.Saved when Row.AnalysisOutcome == MaterialAnalysisOutcome.Partial => "Оригинал сохранён, распознана часть реквизитов.",
            MaterialImportOutcome.Draft => "Оригинал в проверяемом черновике; нажмите Ctrl+S после исправления ввода.",
            _ => string.Empty
        };

    public string ActionLabel => Row.AvailableAction switch
    {
        MaterialRowAction.OpenHistory => "История",
        MaterialRowAction.SaveAndApply => "Сохранить и применить",
        MaterialRowAction.RetryPreparation => "Повторить",
        MaterialRowAction.RetryAnalysis => "Повторить анализ",
        MaterialRowAction.RepairFolderCopy => "Папка материала",
        MaterialRowAction.ViewDuplicate => "К документу",
        _ => string.Empty
    };

    public bool HasAction => Row.AvailableAction != MaterialRowAction.None;

    public string SummaryLine => string.Join(" · ", new[]
    {
        SequenceNumber.ToString(),
        FileDisplay,
        ImportOutcomeText,
        ChannelText,
        AnalysisOutcomeText,
        FieldsSaveText != "—" ? FieldsSaveText : string.Empty,
        SafeReason,
        ActionLabel
    }.Where(part => !string.IsNullOrWhiteSpace(part)));
}

public sealed partial class MaterialsViewModel
{
    private readonly List<MaterialAttachmentBatchReport> _attachmentReportHistory = [];
    private MaterialAttachmentBatchReport? _lastAttachmentReport;
    private IReadOnlyList<MaterialAttachmentReportRowViewModel> _lastAttachmentReportRows = [];
    private bool _isAttachmentReportVisible;
    private bool _isAttachmentReportExpanded;

    public MaterialAttachmentBatchReport? LastAttachmentReport
    {
        get => _lastAttachmentReport;
        private set => SetField(ref _lastAttachmentReport, value);
    }

    public IReadOnlyList<MaterialAttachmentReportRowViewModel> LastAttachmentReportRows
    {
        get => _lastAttachmentReportRows;
        private set => SetField(ref _lastAttachmentReportRows, value);
    }

    public IReadOnlyList<MaterialAttachmentBatchReport> AttachmentReportHistory => _attachmentReportHistory;

    public bool HasLastAttachmentReport => LastAttachmentReport is { TotalCount: > 0 };

    public bool HasAttachmentReportHistory => _attachmentReportHistory.Count > 0;

    public bool IsAttachmentReportVisible
    {
        get => _isAttachmentReportVisible;
        set
        {
            if (SetField(ref _isAttachmentReportVisible, value))
            {
                OnPropertyChanged(nameof(CanReopenAttachmentReport));
                DismissAttachmentReportCommand?.RaiseCanExecuteChanged();
                ReopenLastAttachmentReportCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsAttachmentReportExpanded
    {
        get => _isAttachmentReportExpanded;
        set
        {
            if (SetField(ref _isAttachmentReportExpanded, value))
                OnPropertyChanged(nameof(AttachmentReportToggleLabel));
        }
    }

    public bool CanReopenAttachmentReport => HasAttachmentReportHistory && !IsAttachmentReportVisible;

    public string AttachmentReportToggleLabel =>
        IsAttachmentReportExpanded
            ? "Свернуть строки"
            : $"Показать строки ({LastAttachmentReport?.TotalCount ?? 0})";

    public string AttachmentReportStatusLabel => LastAttachmentReport?.Status switch
    {
        MaterialAttachmentBatchStatus.Completed => "Готово",
        MaterialAttachmentBatchStatus.Warning => "Внимание",
        MaterialAttachmentBatchStatus.Failed => "Ошибка",
        MaterialAttachmentBatchStatus.Cancelled => "Отменено",
        _ => string.Empty
    };

    public StatusTone AttachmentReportTone => LastAttachmentReport?.Status switch
    {
        MaterialAttachmentBatchStatus.Completed => StatusTone.Success,
        MaterialAttachmentBatchStatus.Warning => StatusTone.Warning,
        MaterialAttachmentBatchStatus.Failed => StatusTone.Error,
        MaterialAttachmentBatchStatus.Cancelled => StatusTone.Neutral,
        _ => StatusTone.Neutral
    };

    public string AttachmentReportSummary => LastAttachmentReport?.Summary ?? string.Empty;

    public string AttachmentReportAnalysisBreakdown => LastAttachmentReport is not { } report
        ? string.Empty
        : $"Анализ — полностью: {report.AnalysisFullCount}, частично: {report.AnalysisPartialCount}, проверка: {report.AnalysisNeedsReviewCount}, ошибки: {report.AnalysisErrorCount}, отменено: {report.AnalysisCancelledCount}, неизвестно: {report.AnalysisUnknownCount}, не запускался: {report.AnalysisNotRunCount}.";

    public string AttachmentReportWarningsText => LastAttachmentReport is { FolderProjectionWarnings.Count: > 0 } report
        ? string.Join(" ", report.FolderProjectionWarnings)
        : string.Empty;

    public RelayCommand ToggleAttachmentReportDetailsCommand { get; private set; } = null!;
    public RelayCommand DismissAttachmentReportCommand { get; private set; } = null!;
    public RelayCommand ReopenLastAttachmentReportCommand { get; private set; } = null!;

    private void InitializeAttachmentReporting()
    {
        ToggleAttachmentReportDetailsCommand = new RelayCommand(
            () => IsAttachmentReportExpanded = !IsAttachmentReportExpanded,
            () => HasLastAttachmentReport);
        DismissAttachmentReportCommand = new RelayCommand(
            () => IsAttachmentReportVisible = false,
            () => IsAttachmentReportVisible);
        ReopenLastAttachmentReportCommand = new RelayCommand(
            () =>
            {
                if (LastAttachmentReport is null && _attachmentReportHistory.Count > 0)
                    SetActiveAttachmentReport(_attachmentReportHistory[0], expandDetails: true);
                else if (LastAttachmentReport is not null)
                    IsAttachmentReportVisible = true;
            },
            () => HasAttachmentReportHistory);
    }

    internal void PublishAttachmentReport(MaterialAttachmentBatchReport report, bool expandDetails)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.TotalCount > 0)
        {
            _attachmentReportHistory.Insert(0, report);
            if (_attachmentReportHistory.Count > 20)
                _attachmentReportHistory.RemoveRange(20, _attachmentReportHistory.Count - 20);
        }
        SetActiveAttachmentReport(report, expandDetails);
    }

    private void SetActiveAttachmentReport(MaterialAttachmentBatchReport report, bool expandDetails)
    {
        LastAttachmentReport = report;
        LastAttachmentReportRows = Array.AsReadOnly(report.Rows
            .Select(row => new MaterialAttachmentReportRowViewModel(row, report.BatchId, report.Scope, report.MaterialId))
            .ToArray());
        IsAttachmentReportVisible = report.AlwaysShowReport;
        IsAttachmentReportExpanded = expandDetails;
        OnPropertyChanged(nameof(HasLastAttachmentReport));
        OnPropertyChanged(nameof(HasAttachmentReportHistory));
        OnPropertyChanged(nameof(CanReopenAttachmentReport));
        OnPropertyChanged(nameof(AttachmentReportToggleLabel));
        OnPropertyChanged(nameof(AttachmentReportStatusLabel));
        OnPropertyChanged(nameof(AttachmentReportTone));
        OnPropertyChanged(nameof(AttachmentReportSummary));
        OnPropertyChanged(nameof(AttachmentReportAnalysisBreakdown));
        OnPropertyChanged(nameof(AttachmentReportWarningsText));
        ToggleAttachmentReportDetailsCommand?.RaiseCanExecuteChanged();
        DismissAttachmentReportCommand?.RaiseCanExecuteChanged();
        ReopenLastAttachmentReportCommand?.RaiseCanExecuteChanged();
    }

    internal Task<MaterialAttachmentBatchReport?> AttachFilesFromPickerAsync(
        IReadOnlyList<string> paths,
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null)
    {
        if (paths is null || paths.Count == 0)
            return Task.FromResult<MaterialAttachmentBatchReport?>(null);
        return AttachMaterialBatchCoreAsync(paths, profileStore, provider, preparer, expandDetails: paths.Count > 1);
    }

    internal Task<MaterialAttachmentBatchReport?> AttachMaterialBatchAsync(
        IReadOnlyList<string> paths,
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null) =>
        AttachMaterialBatchCoreAsync(paths, profileStore, provider, preparer, expandDetails: true);

    private async Task<MaterialAttachmentBatchReport?> AttachMaterialBatchCoreAsync(
        IReadOnlyList<string> paths,
        CloudProfileStore? profileStore,
        IAutomaticVisionProvider? provider,
        IMaterialPdfPreparer? preparer,
        bool expandDetails)
    {
        if (_data is not { Files: not null } data || _acts.Session is not { } session || _detached || IsAttachingMaterialBatch)
            return null;
        if (paths is null || paths.Count == 0)
            return null;

        bool shared = IsLibraryMode;
        var scope = shared ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object;
        string? root = shared ? data.LibraryFolder : data.ObjectFolder;
        Guid? targetMaterialId = shared
            ? data.CurrentCard?.Id
            : IsAllDocumentsMode
                ? AllObjectDocuments?.Current?.MaterialId ?? data.CurrentObjectMaterial?.Id
                : data.CurrentObjectMaterial?.Id;

        if (root is null || targetMaterialId is not { } materialId)
        {
            Message = "Выберите материал.";
            return null;
        }

        CommitAllWorkspaceEdits();
        var request = new AttachmentRequest(
            _editorSessionId,
            data.Catalog.Site.Id,
            session.Library.StoreId,
            scope,
            materialId,
            paths.ToArray());

        return await ExecuteAttachmentWorkflowAsync(
            request,
            lockBatchButton: true,
            expandReportDetails: expandDetails,
            profileStore: profileStore,
            provider: provider,
            preparer: preparer);
    }

    internal async Task SaveAndResumeRecognitionAsync(
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null,
        Guid? batchId = null,
        Guid? jobId = null)
    {
        if (!_acts.Save()) return;
        await ResumeMaterialRecognitionAsync(profileStore, provider, preparer, batchId, jobId);
    }

    internal async Task ResumeMaterialRecognitionAsync(
        CloudProfileStore? profileStore = null,
        IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null,
        Guid? batchId = null,
        Guid? jobId = null)
    {
        profileStore ??= new CloudProfileStore();
        if (_data is not { } data || _acts.Session is not { } session || _detached || IsAttachingMaterialBatch)
            return;
        if (batchId is { } bid && bid == Guid.Empty)
            return;
        if (jobId is { } jid && jid == Guid.Empty)
            return;

        CommitAllWorkspaceEdits();
        var pinnedAccess = CapturePinnedAiAccess(profileStore);
        using var cancellation = new CancellationTokenSource();
        using var operation = BeginRecognitionOperation("Возобновляется распознавание…", cancellation);
        _activeAttachmentCancellations.Add(cancellation);
        _batchOperation = operation;
        _attachmentBatch = cancellation;
        NotifyAttachmentStateChanged();

        int processed = 0, review = 0;
        var diagnostics = new List<string>();
        var effectivePreparer = MaterialPdfPreparerFactory.WrapOffThread(
            preparer ?? MaterialPdfPreparer ?? MaterialPdfPreparerFactory.CreateDefault());
        MaterialAttachmentBatchReport? lastResumeReport = null;

        try
        {
            var roots = new[]
            {
                (Root: data.ObjectFolder, Scope: MaterialDocumentScope.Object),
                (Root: data.LibraryFolder, Scope: MaterialDocumentScope.Shared)
            }
            .Where(item => !string.IsNullOrWhiteSpace(item.Root))
            .DistinctBy(item => item.Root, StringComparer.OrdinalIgnoreCase)
            .ToArray();

            bool targetedJobFound = false;
            foreach (var (root, scope) in roots)
            {
                if (targetedJobFound) break;
                cancellation.Token.ThrowIfCancellationRequested();
                if (_detached) return;

                var history = RecognitionStore(root!);
                var requests = RequestStore(data.LibraryFolder ?? root!);
                var batches = await Task.Run(history.ReadBatches, cancellation.Token);
                if (_detached) return;

                if (batchId is null && jobId is null)
                {
                    foreach (string diag in history.BatchDiagnostics)
                    {
                        review++;
                        if (diagnostics.Count < 10) diagnostics.Add(diag);
                    }
                }

                var matchingBatches = batches.Where(batch =>
                    batch.ObjectId == data.Catalog.Site.Id &&
                    batch.LibraryStoreId == session.Library.StoreId &&
                    (batch.ContractVersion == 1 || batch.Scope == scope) &&
                    (batchId is null || batch.Id == batchId.Value) &&
                    (jobId is null || BatchContainsJob(batch, jobId.Value))).ToArray();

                foreach (var batch in matchingBatches)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (_detached) return;

                    Guid[] materialIds = jobId is { } targetJobId
                        ? (batch.ContractVersion == 2
                            ? (batch.Items ?? []).Where(item => item.JobId == targetJobId).Select(item => item.MaterialId)
                            : batch.Targets.Where(target => target.JobId == targetJobId).Select(target => target.MaterialId)
                                .Concat((batch.PendingImports ?? []).Where(import => import.Id == targetJobId).Select(import => import.MaterialId)))
                            .Distinct().ToArray()
                        : (batch.ContractVersion == 2
                            ? (batch.Items ?? []).Select(item => item.MaterialId)
                            : batch.Targets.Select(target => target.MaterialId)
                                .Concat((batch.PendingImports ?? []).Select(import => import.MaterialId)))
                            .Distinct().ToArray();

                    foreach (Guid materialId in materialIds)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (_detached) return;

                        if (FindEditableDocuments(data, scope, materialId) is null)
                        {
                            review++;
                            if (diagnostics.Count < 10)
                                diagnostics.Add("Материал из прежней партии недоступен.");
                            continue;
                        }

                        var context = new AttachmentRequest(
                            _editorSessionId,
                            data.Catalog.Site.Id,
                            session.Library.StoreId,
                            scope,
                            materialId,
                            []);

                        var editor = new MaterialAttachmentSession(
                            _editorSessionId,
                            session,
                            data,
                            history,
                            isActive: () => !_detached && ReferenceEquals(_acts.Session, session) && ReferenceEquals(_data, data),
                            save: () => _acts.SaveWorkingSetForWorkflow(),
                            captureDraft: () => _acts.CaptureDraftContent()
                                ?? throw new InvalidOperationException("Черновик рабочего набора недоступен."),
                            attempts: requests);

                        var analyzer = new DesktopMaterialDocumentAnalyzer(
                            this, data, profileStore, provider, history, requests, cancellation);
                        var workflow = new MaterialAttachmentWorkflow(effectivePreparer, editor, analyzer, pinnedAccess);

                        var rows = await workflow.ResumeMaterialRecognitionAsync(context, batch.Id, jobId, cancellation.Token);
                        if (_detached) return;

                        // Ограничиваем обработку одним заданием, но сохраняем всю сводку материала.
                        var resumeItems = ResumeReportItems(batch, materialId);
                        var resumeReport = BuildResumeAttachmentReport(
                            data, session, scope, materialId, batch, history, rows, resumeItems,
                            cancellation.IsCancellationRequested, pinnedAccess.SafeSnapshot);
                        lastResumeReport = resumeReport;
                        PublishAttachmentReport(resumeReport, expandDetails: resumeReport.TotalCount > 1);

                        if (jobId is not null)
                            targetedJobFound = true;

                        foreach (var row in rows)
                        {
                            if (row.Progress == MaterialRecognitionProgress.Finished)
                            {
                                processed++;
                            }
                            else
                            {
                                review++;
                                if (!string.IsNullOrWhiteSpace(row.Reason) && diagnostics.Count < 10)
                                    diagnostics.Add(row.Reason);
                            }
                        }

                        BatchProgress = $"Возобновление распознавания. Обработано: {processed}. Требуют проверки: {review}.";
                        InvalidateRecognitionCache();
                        Inspector.Refresh();
                    }
                }
            }

            if (_detached) return;
            if (cancellation.IsCancellationRequested)
            {
                const string detail = "Возобновление распознавания отменено.";
                Message = detail;
                operation.Complete(BackgroundTaskState.Cancelled, detail);
                RefreshCommands();
                _acts.RefreshCounts();
                Inspector.Refresh();
                return;
            }

            Message = $"Возобновление завершено. Обработано: {processed}. Требуют проверки: {review}." +
                (diagnostics.Count == 0 ? "" : "\n" + string.Join("\n", diagnostics));
            operation.Complete(review > 0 || diagnostics.Count > 0 ? BackgroundTaskState.Warning : BackgroundTaskState.Completed, Message);
            RefreshCommands();
            _acts.RefreshCounts();
            Inspector.Refresh();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            const string detail = "Возобновление распознавания отменено.";
            if (!_detached) Message = detail;
            if (!_detached)
            {
                if (lastResumeReport is not null)
                {
                    if (lastResumeReport.Status != MaterialAttachmentBatchStatus.Cancelled)
                    {
                        var cancelledReport = WithResumeStatus(lastResumeReport, MaterialAttachmentBatchStatus.Cancelled);
                        PublishAttachmentReport(cancelledReport, expandDetails: cancelledReport.TotalCount > 1);
                    }
                }
            }
            operation.Complete(BackgroundTaskState.Cancelled, detail);
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            string detail = "Очередь распознавания недоступна. " + error.Message;
            if (!_detached) Message = detail;
            operation.Complete(BackgroundTaskState.Failed, detail);
        }
        finally
        {
            _activeAttachmentCancellations.Remove(cancellation);
            _batchOperation = null;
            _attachmentBatch = null;
            BatchProgress = "";
            NotifyAttachmentStateChanged();
        }
    }

    private static IReadOnlyList<(Guid JobId, int SequenceNumber, string OriginalName)> ResumeReportItems(
        MaterialRecognitionBatch batch, Guid materialId)
    {
        if (batch.ContractVersion == 2)
            return (batch.Items ?? [])
                .Where(item => item.MaterialId == materialId)
                .OrderBy(item => item.SequenceNumber)
                .Select(item => (item.JobId, item.SequenceNumber, item.OriginalName))
                .ToArray();

        var items = new List<(Guid JobId, int SequenceNumber, string OriginalName)>();
        int sequence = 0;
        foreach (var target in batch.Targets)
        {
            sequence++;
            if (target.MaterialId == materialId)
                items.Add((target.JobId, sequence, target.OriginalName ?? "document"));
        }
        foreach (var import in batch.PendingImports ?? [])
        {
            sequence++;
            if (import.MaterialId == materialId)
                items.Add((import.Id, sequence, import.OriginalName));
        }
        return items;
    }

    private MaterialAttachmentBatchReport BuildResumeAttachmentReport(
        ObjectData data,
        ObjectSession session,
        MaterialDocumentScope scope,
        Guid materialId,
        MaterialRecognitionBatch batch,
        JsonRecognitionStore history,
        IReadOnlyList<MaterialRecoveryRow> rows,
        IReadOnlyList<(Guid JobId, int SequenceNumber, string OriginalName)> items,
        bool cancelled,
        AiAccessSnapshot policySnapshot)
    {
        var byJob = rows.GroupBy(row => row.JobId).ToDictionary(group => group.Key, group => group.Last());
        var reportRows = new List<MaterialAttachmentRowReport>(items.Count);
        foreach (var item in items.OrderBy(entry => entry.SequenceNumber))
        {
            byJob.TryGetValue(item.JobId, out var recovery);
            MaterialRecognitionCheckpoint? state = null;
            try
            {
                state = history.ReadCheckpoint(item.JobId);
            }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error) || error is System.Text.Json.JsonException)
            {
            }

            var row = state?.Report ?? BuildFallbackResumeRow(item, recovery);
            row = row with
            {
                JobId = item.JobId,
                SafeReason = recovery?.Reason ?? row.SafeReason
            };
            if (recovery?.Analysis is { } analysis)
            {
                row = row with
                {
                    AnalysisOutcome = analysis.Outcome,
                    AnalysisChannel = analysis.Channel,
                    FieldsSaveOutcome = analysis.FieldsSaveOutcome,
                    ApiRequestSent = row.ApiRequestSent || analysis.ApiRequestSent,
                    AvailableAction = analysis.SuggestedAction != MaterialRowAction.None
                        ? analysis.SuggestedAction
                        : MaterialRowAction.OpenHistory
                };
            }
            else if (recovery?.Progress is MaterialRecognitionProgress.NeedsReview or MaterialRecognitionProgress.Unbound)
            {
                row = row with
                {
                    AnalysisOutcome = MaterialAnalysisOutcome.NeedsReview,
                    AvailableAction = recovery.Progress == MaterialRecognitionProgress.Unbound
                        ? MaterialRowAction.RetryPreparation : MaterialRowAction.OpenHistory
                };
            }
            reportRows.Add(row);
        }

        var status = cancelled ? MaterialAttachmentBatchStatus.Cancelled : DetermineResumeStatus(reportRows);
        int chunkCount = reportRows.Count == 0
            ? 0
            : (int)Math.Ceiling(reportRows.Count / (double)RecognitionLimits.MaxFiles);
        return new MaterialAttachmentBatchReport(
            batch.Id, _editorSessionId, data.Catalog.Site.Id, session.Library.StoreId,
            scope, materialId, policySnapshot, status, chunkCount,
            reportRows, [], apiStoppedEarly: false, apiStopReason: null);
    }

    private static MaterialAttachmentRowReport BuildFallbackResumeRow(
        (Guid JobId, int SequenceNumber, string OriginalName) item, MaterialRecoveryRow? recovery)
    {
        var progress = recovery?.Progress;
        var analysis = recovery?.Analysis;
        var importOutcome = progress switch
        {
            MaterialRecognitionProgress.Finished or MaterialRecognitionProgress.NeedsReview or
                MaterialRecognitionProgress.ResultReady or MaterialRecognitionProgress.Processing or
                MaterialRecognitionProgress.Applying => MaterialImportOutcome.Saved,
            MaterialRecognitionProgress.Cancelled => MaterialImportOutcome.CancelledOrNotStarted,
            _ => MaterialImportOutcome.Failed
        };
        var persistence = importOutcome == MaterialImportOutcome.Saved
            ? MaterialPersistenceState.ConfirmedSaved
            : MaterialPersistenceState.None;
        var analysisOutcome = analysis?.Outcome ?? (progress switch
        {
            MaterialRecognitionProgress.Finished => MaterialAnalysisOutcome.Full,
            MaterialRecognitionProgress.Cancelled => MaterialAnalysisOutcome.Cancelled,
            MaterialRecognitionProgress.NeedsReview or MaterialRecognitionProgress.Unbound => MaterialAnalysisOutcome.NeedsReview,
            MaterialRecognitionProgress.Failed or MaterialRecognitionProgress.Stale => MaterialAnalysisOutcome.Error,
            _ => MaterialAnalysisOutcome.Unknown
        });
        var action = analysis?.SuggestedAction is { } suggested && suggested != MaterialRowAction.None
            ? suggested
            : progress == MaterialRecognitionProgress.Unbound
                ? MaterialRowAction.RetryAnalysis
                : MaterialRowAction.OpenHistory;
        return new MaterialAttachmentRowReport(
            item.SequenceNumber, 1, item.JobId, item.OriginalName,
            PdfVersionName: null, SourceSha256: null, PdfSha256: null,
            WasConverted: false, PageCount: null, DocumentId: null, VersionId: null,
            MaterialAttachmentStage.Completed, importOutcome, persistence,
            analysis?.Channel ?? MaterialAnalysisChannel.None, analysisOutcome,
            analysis?.FieldsSaveOutcome ?? MaterialFieldsSaveOutcome.NotApplicable,
            analysis?.ApiRequestSent ?? false, HasFolderProjectionWarning: false,
            MaterialPdfPreparationFailureKind.None, recovery?.Reason, action);
    }

    private static MaterialAttachmentBatchStatus DetermineResumeStatus(IReadOnlyList<MaterialAttachmentRowReport> rows)
    {
        if (rows.Any(row =>
            row.ImportOutcome == MaterialImportOutcome.CancelledOrNotStarted ||
            row.AnalysisOutcome == MaterialAnalysisOutcome.Cancelled))
            return MaterialAttachmentBatchStatus.Cancelled;

        if (rows.Count > 0 && rows.All(row =>
            row.ImportOutcome == MaterialImportOutcome.Failed ||
            row.PersistenceState == MaterialPersistenceState.Unconfirmed))
            return MaterialAttachmentBatchStatus.Failed;

        bool hasUnresolved = rows.Any(row =>
            row.ImportOutcome is MaterialImportOutcome.Failed or MaterialImportOutcome.Draft or MaterialImportOutcome.CancelledOrNotStarted ||
            row.PersistenceState is MaterialPersistenceState.Unconfirmed or MaterialPersistenceState.ConfirmedDraft ||
            row.HasFolderProjectionWarning ||
            row.AnalysisOutcome is MaterialAnalysisOutcome.Partial or MaterialAnalysisOutcome.NeedsReview or
                MaterialAnalysisOutcome.Error or MaterialAnalysisOutcome.Unknown or MaterialAnalysisOutcome.Cancelled ||
            row.FieldsSaveOutcome is MaterialFieldsSaveOutcome.DeferredToDraft or MaterialFieldsSaveOutcome.BlockedOrFailed);
        return hasUnresolved ? MaterialAttachmentBatchStatus.Warning : MaterialAttachmentBatchStatus.Completed;
    }

    private static MaterialAttachmentBatchReport WithResumeStatus(
        MaterialAttachmentBatchReport report, MaterialAttachmentBatchStatus status) =>
        new(report.BatchId, report.SessionId, report.ObjectId, report.LibraryStoreId, report.Scope, report.MaterialId,
            report.PolicySnapshot, status, report.ChunkCount, report.Rows, report.FolderProjectionWarnings,
            report.ApiStoppedEarly, report.ApiStopReason);

    private static bool BatchContainsJob(MaterialRecognitionBatch batch, Guid jobId) =>
        batch.ContractVersion == 2
            ? (batch.Items ?? []).Any(item => item.JobId == jobId)
            : batch.Targets.Any(target => target.JobId == jobId) ||
              (batch.PendingImports ?? []).Any(import => import.Id == jobId);

    internal IReadOnlyList<MaterialExportItem> PlanSelectedMaterialExport()
    {
        if (_data is null) return [];
        Guid[] ids;
        if (IsLibraryMode)
        {
            var marked = Library!.MarkedItems();
            ids = marked.Count > 0
                ? marked.Select(card => card.Id).ToArray()
                : Library.SelectedRecords.Select(card => card.Id).ToArray();
        }
        else if (IsAllDocumentsMode && AllObjectDocuments is not null)
        {
            var marked = AllObjectDocuments.MarkedItems();
            ids = marked.Count > 0
                ? marked.Select(e => e.MaterialId).Distinct().ToArray()
                : AllObjectDocuments.SelectedRecords.Select(e => e.MaterialId).Distinct().ToArray();
        }
        else
        {
            var marked = ObjectMaterials!.MarkedItems();
            ids = marked.Count > 0
                ? marked.Select(material => material.Id).ToArray()
                : ObjectMaterials.SelectedRecords.Select(material => material.Id).ToArray();
        }
        CommitMaterialFolderEdits();
        return _data.PlanMaterialExport(IsLibraryMode, ids);
    }
}
