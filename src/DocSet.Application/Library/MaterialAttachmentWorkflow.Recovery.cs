using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record MaterialRecoveryRow(Guid JobId, MaterialRecognitionProgress Progress,
    string? Reason = null, MaterialDocumentAnalysisResult? Analysis = null);

public sealed partial class MaterialAttachmentWorkflow
{
    /// <summary>Resume only the named batch in the open editor. No source path is reopened from the journal.</summary>
    public Task<IReadOnlyList<MaterialRecoveryRow>> ResumeMaterialRecognitionAsync(
        AttachmentRequest context, Guid batchId, CancellationToken cancellationToken = default) =>
        ResumeMaterialRecognitionAsync(context, batchId, jobId: null, cancellationToken);

    /// <summary>Resume only the named batch (and optionally a single JobId inside it) in the open editor. No source path is reopened from the journal.</summary>
    public async Task<IReadOnlyList<MaterialRecoveryRow>> ResumeMaterialRecognitionAsync(
        AttachmentRequest context, Guid batchId, Guid? jobId, CancellationToken cancellationToken = default)
    {
        if (jobId is { } id && id == Guid.Empty)
            throw new ArgumentException("Идентификатор задания не может быть пустым.", nameof(jobId));
        if (_store is not MaterialAttachmentSession editor || !editor.Current(context))
            throw new InvalidOperationException("Сессия восстановления недоступна.");
        var snapshot = TryCaptureInitialSnapshot().Snapshot;
        using var run = new RecognitionRun(this, editor, context, batchId, snapshot, resume: true);
        if (!run.Ready) return [new(jobId ?? batchId, MaterialRecognitionProgress.NeedsReview, "Пакет недоступен или занят.")];
        return await run.ResumeAsync(jobId, cancellationToken);
    }

    private sealed class RecognitionRun : IDisposable
    {
        private readonly MaterialAttachmentWorkflow workflow;
        private readonly MaterialAttachmentSession editor;
        private readonly AttachmentRequest request;
        private readonly IMaterialRecognitionJournal journal;
        private readonly IDisposable? lease;
        private readonly bool ownsEditor;
        private readonly MaterialRecognitionBatch batch = null!;
        private readonly AiAccessSnapshot snapshot;
        private bool stopSave;
        private bool stopApi;
        private Dictionary<string, MaterialRecognitionTarget>? conversions;
        public bool Ready { get; }
        public MaterialRecognitionItem[] Items => batch.Items!;

        private static string? RouteFingerprint(AiAccessSnapshot policy) =>
            !policy.Allows(AiPurpose.MaterialRecognition) ? null : Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    new { policy.ProfileId, policy.Route })));

        public RecognitionRun(MaterialAttachmentWorkflow workflow, MaterialAttachmentSession editor,
            AttachmentRequest request, Guid id, AiAccessSnapshot snapshot, bool resume = false)
        {
            this.workflow = workflow;
            this.editor = editor;
            this.request = request;
            this.snapshot = snapshot;
            journal = editor.Journal;
            ownsEditor = editor.TryBegin();
            if (!ownsEditor) return;
            try
            {
                lease = journal.TryOwnBatch(id);
                if (lease is null) return;
                if (resume)
                {
                    batch = journal.ReadBatches().Single(b => b.Id == id && b.ObjectId == request.ObjectId &&
                        b.LibraryStoreId == request.LibraryStoreId && (b.ContractVersion == 1 || b.Scope == request.Scope));
                    stopApi = batch.ContractVersion != 2 || batch.PolicyRevision != snapshot.PolicyRevision ||
                        batch.RouteFingerprint is null || batch.RouteFingerprint != RouteFingerprint(snapshot);
                }
                else
                {
                    batch = new(id, request.ObjectId, request.LibraryStoreId, DateTimeOffset.UtcNow, [], 2,
                        Scope: request.Scope, PolicyRevision: snapshot.Allows(AiPurpose.MaterialRecognition) ? snapshot.PolicyRevision : null,
                        RouteFingerprint: RouteFingerprint(snapshot),
                        Items: request.PlanChunks().SelectMany(c => c).Select(item =>
                            new MaterialRecognitionItem(Guid.NewGuid(), item.SequenceNumber, request.MaterialId, item.OriginalName)).ToArray());
                    journal.SaveBatch(batch);
                    foreach (var item in Items)
                    {
                        try { journal.SaveCheckpoint(new(item.JobId, MaterialRecognitionProgress.Cancelled, BatchId: id)); }
                        catch (Exception e) when (!IsCriticalException(e)) { stopApi = true; }
                    }
                }
                Ready = true;
            }
            catch (Exception e) when (!IsCriticalException(e)) { Ready = false; }
        }

        public void Dispose()
        {
            try { lease?.Dispose(); }
            finally { if (ownsEditor) editor.End(); }
        }

        public bool SavedDuplicate(Guid job, Guid documentId, Guid versionId, string hash)
        {
            try
            {
                return editor.Verify(request, new(job, request.MaterialId, documentId, versionId, hash, "")) is not null;
            }
            catch (Exception e) when (!IsCriticalException(e)) { return false; }
        }

        public PreparedMaterialPdf ReuseConversion(PreparedMaterialPdf prepared)
        {
            if (conversions is null)
            {
                conversions = new(StringComparer.OrdinalIgnoreCase);
                foreach (var previous in journal.ReadBatches().Where(b => b.ContractVersion == 2 &&
                    b.Scope == request.Scope && b.ObjectId == request.ObjectId && b.LibraryStoreId == request.LibraryStoreId))
                foreach (var target in previous.Targets.Where(t => t.MaterialId == request.MaterialId))
                {
                    var state = journal.ReadCheckpoint(target.JobId);
                    if (state.SourceSha256 is { } source && state.ConverterVersion is not null)
                        conversions[source] = target;
                }
            }
            if (!conversions.TryGetValue(prepared.SourceSha256, out var saved) || saved.Sha256 == prepared.PdfSha256 ||
                editor.Capture(request, saved) is not { } original) return prepared;
            if (editor.Verify(request, saved) is null)
                throw new InvalidDataException("Сохранённая версия преобразования не подтверждена.");
            var previousRow = journal.ReadCheckpoint(saved.JobId);
            return new(original.Path, prepared.VersionFileName, prepared.OriginalName, prepared.SourceSha256,
                saved.Sha256, new FileInfo(original.Path).Length, 1, true, previousRow.ConverterVersion);
        }

        public void SaveReports(MaterialAttachmentRowReport?[] rows, List<string> warnings, int? sequence = null)
        {
            foreach (var item in sequence is { } number ? new[] { Items[number - 1] } : Items)
            {
                int index = item.SequenceNumber - 1;
                if (rows[index] is not { } report) continue;
                rows[index] = report = report with { JobId = item.JobId };
                try
                {
                    var state = journal.ReadCheckpoint(item.JobId);
                    if (state.BatchId != batch.Id) throw new InvalidDataException();
                    var progress = state.Progress;
                    if (state.Import is null && state.Target is null)
                    {
                        // Same-batch duplicates inherit the verified original's proof only after Save.
                        progress = report.ImportOutcome switch
                        {
                            MaterialImportOutcome.Failed => MaterialRecognitionProgress.Failed,
                            MaterialImportOutcome.Duplicate => report.PersistenceState == MaterialPersistenceState.ConfirmedSaved
                                ? MaterialRecognitionProgress.Finished : MaterialRecognitionProgress.Unbound,
                            _ => progress
                        };
                    }
                    var safe = report with { SafeReason = null };
                    if (state.Report != safe || state.Progress != progress)
                        journal.SaveCheckpoint(state with { Report = safe, Progress = progress });
                }
                catch (Exception e) when (!IsCriticalException(e))
                {
                    stopApi = true;
                    string warning = $"Строка {item.SequenceNumber}: восстановление из журнала не гарантировано.";
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                }
            }
        }

        public async Task<IReadOnlyList<MaterialRecoveryRow>> ResumeAsync(Guid? jobId, CancellationToken token)
        {
            var results = new List<MaterialRecoveryRow>();
            var items = batch.Items ?? batch.Targets.Select((t, i) =>
                new MaterialRecognitionItem(t.JobId, i + 1, t.MaterialId, t.OriginalName ?? "document")).ToArray();
            if (batch.ContractVersion == 1)
                foreach (var import in (batch.PendingImports ?? []).Where(p =>
                    p.MaterialId == request.MaterialId && (jobId is null || p.Id == jobId.Value)))
                    results.Add(new(import.Id, MaterialRecognitionProgress.Unbound, "Проверьте исходный файл и его SHA-256."));
            foreach (var item in items.Where(i =>
                i.MaterialId == request.MaterialId && (jobId is null || i.JobId == jobId.Value)))
            {
                if (token.IsCancellationRequested) break;
                try
                {
                    var state = journal.ReadCheckpoint(item.JobId);
                    if (state.BatchId != (batch.ContractVersion == 2 ? batch.Id : (Guid?)null))
                        throw new InvalidDataException();
                    if (batch.ContractVersion == 2 && state.Target is null && state.Import is null &&
                        (state.Report?.ImportOutcome == MaterialImportOutcome.Duplicate || state.Progress == MaterialRecognitionProgress.Finished))
                    {
                        results.Add(ReconcileDuplicate(item, state));
                        continue;
                    }
                    if (state.Progress is not (MaterialRecognitionProgress.Pending or MaterialRecognitionProgress.Processing
                        or MaterialRecognitionProgress.Applying or MaterialRecognitionProgress.ResultReady))
                    {
                        results.Add(new(item.JobId, state.Progress));
                        continue;
                    }
                    var target = batch.Targets.SingleOrDefault(t => t.JobId == item.JobId);
                    if (target is null && state.Import is { } intent && batch.PendingImports?.Contains(intent) == true)
                        target = Reconcile(state, intent);
                    if (target is null || target.MaterialId != request.MaterialId || editor.Capture(request, target) is not { } original)
                    {
                        results.Add(new(item.JobId, MaterialRecognitionProgress.Unbound,
                            "Проверьте сохранение, черновик или повторно выберите исходник с тем же SHA-256."));
                        continue;
                    }
                    var saved = editor.Verify(request, target) is not null;
                    if (!saved && (editor.ReadDraft(state) is not { } draft || editor.Verify(request, target, draft) is null))
                    {
                        results.Add(new(item.JobId, MaterialRecognitionProgress.Unbound, "Сохранение не подтверждено."));
                        continue;
                    }
                    bool api = !stopApi && snapshot.Allows(AiPurpose.MaterialRecognition) &&
                        workflow.TryCheckPolicyCurrent(snapshot, AiPurpose.MaterialRecognition).IsCurrent;
                    var analysis = await ProcessAsync(new(batch.Id, item.JobId, request.ObjectId, request.LibraryStoreId,
                        request.Scope, request.MaterialId, target.DocumentId, target.VersionId, original.Path, target.Sha256,
                        state.SourceSha256 ?? target.Sha256, saved ? MaterialPersistenceState.ConfirmedSaved :
                            MaterialPersistenceState.ConfirmedDraft, api ? snapshot : AiAccessSnapshot.LocalOnly(), api), token);
                    var final = journal.ReadCheckpoint(item.JobId);
                    if (final.Report is { } report)
                        journal.SaveCheckpoint(final with { Report = report with
                        {
                            PersistenceState = saved ? MaterialPersistenceState.ConfirmedSaved : MaterialPersistenceState.ConfirmedDraft,
                            ImportOutcome = saved ? MaterialImportOutcome.Saved : MaterialImportOutcome.Draft,
                            AnalysisOutcome = analysis.Outcome, AnalysisChannel = analysis.Channel, FieldsSaveOutcome = analysis.FieldsSaveOutcome,
                            ApiRequestSent = report.ApiRequestSent || analysis.ApiRequestSent, AvailableAction = analysis.SuggestedAction
                        } });
                    results.Add(new(item.JobId, final.Progress, analysis.SafeDetail, analysis));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception e) when (!IsCriticalException(e))
                {
                    results.Add(new(item.JobId, MaterialRecognitionProgress.NeedsReview, "Проверьте журнал и версию документа."));
                }
            }
            return results;
        }

        // A duplicate is only a reference. Never turn it into another recognition job.
        private MaterialRecoveryRow ReconcileDuplicate(MaterialRecognitionItem item, MaterialRecognitionCheckpoint state)
        {
            if (state.Report is not { ImportOutcome: MaterialImportOutcome.Duplicate, DocumentId: { } document,
                    VersionId: { } version, PdfSha256: { } hash } duplicate ||
                duplicate.SequenceNumber != item.SequenceNumber || duplicate.OriginalName != item.OriginalName)
                return new(item.JobId, MaterialRecognitionProgress.Unbound, "Ссылка на оригинал дубля не подтверждена.");

            if (state.Progress == MaterialRecognitionProgress.Finished &&
                duplicate.PersistenceState == MaterialPersistenceState.ConfirmedSaved)
                return new(item.JobId, MaterialRecognitionProgress.Finished);
            if (!SavedDuplicate(item.JobId, document, version, hash))
                return new(item.JobId, MaterialRecognitionProgress.Unbound, "Оригинал дубля не подтверждён.");

            journal.SaveCheckpoint(state with { Progress = MaterialRecognitionProgress.Finished,
                Report = duplicate with { PersistenceState = MaterialPersistenceState.ConfirmedSaved,
                    Stage = MaterialAttachmentStage.Completed, AvailableAction = MaterialRowAction.ViewDuplicate,
                    PersistenceFailure = MaterialPersistenceFailureKind.None } });
            return new(item.JobId, MaterialRecognitionProgress.Finished);
        }

        private MaterialRecognitionTarget? Reconcile(MaterialRecognitionCheckpoint state, MaterialRecognitionImport intent)
        {
            if (intent.IntendedDocumentId is not { } id || intent.MaterialId != request.MaterialId) return null;
            var doc = editor.Data.EditableDocuments(request.Scope, request.MaterialId)?.SingleOrDefault(d => d.Id == id);
            if (doc is null || doc.FileHash != intent.Sha256 ||
                editor.Data.CaptureRecognitionOriginal(doc)?.Version is not { } version) return null;
            var target = new MaterialRecognitionTarget(intent.Id, intent.MaterialId, id, version, intent.Sha256,
                AttachedMaterialDocument.Fingerprint(doc), intent.OriginalName);
            if (editor.Verify(request, target) != target.Baseline &&
                (editor.ReadDraft(state) is not { } draft || editor.Verify(request, target, draft) != target.Baseline)) return null;
            journal.SaveCheckpoint(state with { Import = null, Target = target });
            return target;
        }

        public async Task<MaterialDocumentAnalysisResult> ProcessAsync(MaterialDocumentAnalysisRequest input, CancellationToken token)
        {
            using var owner = journal.TryOwnDocument(input.VersionId);
            if (owner is null) return Review("Версия занята другой сессией.");
            var state = journal.ReadCheckpoint(input.JobId);
            var target = batch.ContractVersion == 1 ? batch.Targets.Single(t => t.JobId == input.JobId) : state.Target;
            if (state.BatchId != (batch.ContractVersion == 2 ? batch.Id : (Guid?)null) ||
                target is null || target.DocumentId != input.DocumentId || target.VersionId != input.VersionId ||
                target.Sha256 != input.PdfSha256 || editor.Capture(request, target) is not { } original ||
                original.Path != input.ManagedPdfPath) return Review("Привязка задания не подтверждена.");
            bool draft = input.PersistenceState == MaterialPersistenceState.ConfirmedDraft;
            bool BaselineCurrent() => AttachedMaterialDocument.Fingerprint(original.Document) == target.Baseline &&
                (draft ? editor.ReadDraft(state) is { } copy && editor.Verify(request, target, copy) == target.Baseline
                       : editor.Verify(request, target) == target.Baseline);
            bool PolicyCurrent() => !stopApi && input.AllowApiForThisItem &&
                workflow.TryCheckPolicyCurrent(snapshot, AiPurpose.MaterialRecognition).IsCurrent;
            bool CanDispatch() => !token.IsCancellationRequested && PolicyCurrent() && BaselineCurrent() &&
                journal.ReadCheckpoint(input.JobId) is { Progress: MaterialRecognitionProgress.Processing } active &&
                active.BatchId == state.BatchId && active.Target == state.Target && active.Attempts == state.Attempts;

            void Update(MaterialRecognitionCheckpoint next)
            {
                try { journal.SaveCheckpoint(next); }
                catch { stopApi = true; throw; }
                state = next;
            }

            void Record(AutomaticRecognitionEntry entry)
            {
                try { journal.RecordAutomatic(entry); }
                catch { stopApi = true; throw; }
            }

            MaterialDocumentAnalysisResult Fail(string reason)
            {
                Update(state with { Progress = MaterialRecognitionProgress.NeedsReview });
                return Review(reason);
            }

            bool Matches(AutomaticRecognitionEntry answer) => answer.Id != Guid.Empty && answer.JobId == target.JobId &&
                answer.MatchesTarget(original) && (batch.ContractVersion == 1 || answer.ObjectId == original.ObjectId);
            var history = journal.ReadAutomatic(target.DocumentId).Where(e => e.JobId == input.JobId).ToArray();
            var answers = history.Where(e => e.Status != AutomaticRecognitionStatus.Pending &&
                (state.ResultId is null || state.ResultId == e.Id)).ToArray();
            if (answers.Length > 1 || answers.Any(e => !Matches(e))) return Fail("Ответ не соответствует заданию.");
            AutomaticRecognitionEntry? answer = answers.SingleOrDefault();
            if (state.Progress == MaterialRecognitionProgress.Processing && answer is null &&
                history is [{ RequestKey: { } key, Cloud: { } reservation } pending] && Matches(pending) &&
                editor.Attempts?.ReadAutomaticAttempt(key) is
                    { State: AutomaticCloudState.Succeeded, Answer: { Ambiguous: false } cached } attempt &&
                attempt.Operation.Id == reservation.Id && attempt.RequestKey == key)
            {
                // A transport receipt alone cannot establish that the fields passed local verification.
                Record(pending with { Fields = cached.Fields, Cloud = attempt.Operation,
                    MayApplyFields = false, Status = AutomaticRecognitionStatus.Review,
                    Detail = "Ответ восстановлен из журнала попыток. Требуется проверка." });
                Update(state with { ResultId = pending.Id, Progress = MaterialRecognitionProgress.NeedsReview });
                return Review("Проверьте восстановленный ответ.");
            }
            if (state.Progress == MaterialRecognitionProgress.Applying)
            {
                if (draft || answer is null || state.ResultId != answer.Id || state.AppliedFingerprint is not { } fingerprint ||
                    answer.TechnicalResult is not (RecognitionTechnicalResult.NotRequested or RecognitionTechnicalResult.Received) ||
                    fingerprint == target.Baseline || editor.Verify(request, target) != fingerprint ||
                    AttachedMaterialDocument.Fingerprint(original.Document) != fingerprint)
                    return Fail("Прерванную запись нужно сверить с карточкой.");
                answer = answer with { Applied = true, AppliedFields = (answer.AppliedFields ?? [])
                    .Concat(state.ApplicationFields ?? []).Distinct().ToArray(), PendingFields = [] };
                Record(answer);
                Update(state with { Progress = answer.Status == AutomaticRecognitionStatus.Review || answer.WriteBlocks is { Count: > 0 }
                    ? MaterialRecognitionProgress.NeedsReview : MaterialRecognitionProgress.Finished });
                return FromEntry(answer, MaterialFieldsSaveOutcome.Saved);
            }
            if (!BaselineCurrent()) return Fail("Версия, реквизиты или подтверждение сохранения изменились.");
            MaterialDocumentAnalysisResult result;
            if (answer is null)
            {
                if (state.Progress != MaterialRecognitionProgress.Pending || state.ResultId is not null ||
                    state.Attempts != 0 || history.Length > 0 || state.Report?.ApiRequestSent == true)
                    return Fail("Исход предыдущей попытки неизвестен.");
                token.ThrowIfCancellationRequested();
                Update(state with { Progress = MaterialRecognitionProgress.Processing, Attempts = 1 });
                bool api = PolicyCurrent();
                try
                {
                    result = await workflow._analyzer.AnalyzeAsync(input with
                    {
                        AllowApiForThisItem = api, CanDispatch = CanDispatch,
                        PolicySnapshot = api ? snapshot : AiAccessSnapshot.LocalOnly(),
                        OnApiTransportStarted = api ? () =>
                        {
                            if (!CanDispatch()) throw new InvalidOperationException("Допуск к отправке изменился.");
                            input.OnApiTransportStarted?.Invoke();
                        } : null
                    }, token);
                }
                catch (Exception e) when (!IsCriticalException(e))
                {
                    // A provider can have durably recorded a response before cancellation.
                    if (!journal.ReadAutomatic(target.DocumentId).Any(entry => entry.JobId == input.JobId && entry.Status != AutomaticRecognitionStatus.Pending))
                        Update(state with { Progress = MaterialRecognitionProgress.NeedsReview });
                    throw;
                }
                if (result.Entry?.Cloud?.Failure is CloudFailure.Unauthorized or CloudFailure.Billing or
                    CloudFailure.ConsentRevoked or CloudFailure.Configuration or CloudFailure.MissingKey or
                    CloudFailure.RateLimit or CloudFailure.BudgetUnavailable)
                    result = result with { StopRemainingApiRequests = true, ApiStopReason = result.Entry.Cloud.Failure };
                stopApi |= result.StopRemainingApiRequests;
                answer = result.Entry;
                if (answer is null || !Matches(answer))
                {
                    Update(state with { Progress = MaterialRecognitionProgress.NeedsReview });
                    return result with { Outcome = result.Outcome == MaterialAnalysisOutcome.Full ? MaterialAnalysisOutcome.NeedsReview : result.Outcome,
                        FieldsSaveOutcome = MaterialFieldsSaveOutcome.NotApplicable, SuggestedAction = MaterialRowAction.OpenHistory };
                }
                if (journal.ReadAutomatic(target.DocumentId).Any(previous =>
                    previous.Id == answer.Id && (!Matches(previous) || previous.Applied)))
                    return Fail("Идентификатор ответа уже используется.") with { ApiRequestSent = result.ApiRequestSent };
                Record(answer);
            }
            else result = FromEntry(answer, MaterialFieldsSaveOutcome.NotApplicable);
            Update(state with { ResultId = answer.Id, Progress = MaterialRecognitionProgress.ResultReady });
            if (answer.Applied || answer.PendingFields is { Count: > 0 } ||
                answer.TechnicalResult is not (RecognitionTechnicalResult.NotRequested or RecognitionTechnicalResult.Received) ||
                answer.Status is AutomaticRecognitionStatus.Ambiguous or AutomaticRecognitionStatus.Pending ||
                (answer.Cloud is not null || result.ApiRequestSent || state.Report?.ApiRequestSent == true) && !PolicyCurrent())
            {
                Update(state with { Progress = MaterialRecognitionProgress.NeedsReview });
                return result with { Outcome = answer.TechnicalResult switch
                    {
                        RecognitionTechnicalResult.Uncertain => MaterialAnalysisOutcome.Unknown,
                        RecognitionTechnicalResult.Cancelled => MaterialAnalysisOutcome.Cancelled,
                        RecognitionTechnicalResult.InvalidResponse or RecognitionTechnicalResult.ApiError or
                            RecognitionTechnicalResult.LocalError => MaterialAnalysisOutcome.Error,
                        _ => MaterialAnalysisOutcome.NeedsReview
                    }, FieldsSaveOutcome = MaterialFieldsSaveOutcome.NotApplicable,
                    SuggestedAction = MaterialRowAction.OpenHistory };
            }
            if (draft || stopSave || token.IsCancellationRequested)
                return result with { FieldsSaveOutcome = draft ? MaterialFieldsSaveOutcome.DeferredToDraft : MaterialFieldsSaveOutcome.BlockedOrFailed,
                    SuggestedAction = MaterialRowAction.SaveAndApply };
            if (!BaselineCurrent() || !editor.Data.IsCurrentRecognitionOriginal(original))
                return Fail("Карточка изменилась во время анализа.") with { ApiRequestSent = result.ApiRequestSent };

            var before = original.Document.Snapshot();
            Update(state with { Progress = MaterialRecognitionProgress.Applying });
            bool changed = editor.Data.ApplyAutomaticRequisites(original, answer, out var fields, out var blocks);
            var applied = fields.ToArray();
            var fingerprintAfter = AttachedMaterialDocument.Fingerprint(original.Document);
            var conflicts = (answer.Conflicts ?? []).Concat(Conflicts(before, answer)).Distinct().ToArray();
            answer = answer with { WriteBlocks = (answer.WriteBlocks ?? []).Concat(blocks).Distinct().ToArray(),
                PendingFields = applied, Conflicts = conflicts, Status = conflicts.Length > 0 ? AutomaticRecognitionStatus.Review :
                    original.Document.CompletenessWarning is not null && answer.Status == AutomaticRecognitionStatus.Recognized
                        ? AutomaticRecognitionStatus.Partial : answer.Status };
            Record(answer);
            Update(state with { AppliedFingerprint = fingerprintAfter, ApplicationFields = applied });
            bool saved = false;
            if (changed)
            {
                try { editor.Save(); }
                catch (Exception e) when (!IsCriticalException(e)) { stopSave = true; }
                saved = editor.Verify(request, target) == fingerprintAfter;
                if (!saved)
                {
                    stopSave = true;
                    return result with { FieldsSaveOutcome = MaterialFieldsSaveOutcome.BlockedOrFailed,
                        SuggestedAction = MaterialRowAction.SaveAndApply, SafeDetail = "Ответ сохранён. Запись реквизитов не подтверждена." };
                }
                editor.Data.KeepSavedRecognitionUndo(original, before);
            }
            answer = answer with { Applied = saved, AppliedFields = applied, PendingFields = [] };
            Record(answer);
            bool review = !saved || answer.Status == AutomaticRecognitionStatus.Review || blocks.Count > 0;
            Update(state with { Progress = review ? MaterialRecognitionProgress.NeedsReview : MaterialRecognitionProgress.Finished });
            return result with { Entry = answer, Outcome = review ? MaterialAnalysisOutcome.NeedsReview :
                    answer.Status == AutomaticRecognitionStatus.Partial ? MaterialAnalysisOutcome.Partial : result.Outcome,
                FieldsSaveOutcome = saved ? MaterialFieldsSaveOutcome.Saved : MaterialFieldsSaveOutcome.NotApplicable };
        }

        private static IEnumerable<RecognitionConflict> Conflicts(MaterialDocument before, AutomaticRecognitionEntry entry)
        {
            if (!entry.MayApplyFields) yield break;
            foreach (var field in entry.Fields.Where(f => f.Verification == Verification.FormatValid))
            {
                string? current = field.Field switch
                {
                    Requisite.Type when before.Kind != ObjectData.PendingDocumentKind => before.Kind,
                    Requisite.Number => before.Number,
                    Requisite.PageCount => before.SheetCount?.ToString(),
                    _ => null
                };
                if (!string.IsNullOrEmpty(current) && field.Value is { } proposed &&
                    !string.Equals(current, proposed, StringComparison.OrdinalIgnoreCase))
                    yield return new(field.Field, current, proposed);
                var previous = field.Field switch
                {
                    Requisite.Date => before.Dates.DocumentDate,
                    Requisite.ValidFrom => before.Dates.ValidFrom,
                    Requisite.Expiration => before.Dates.ValidUntil,
                    _ => null
                };
                if (previous is not null && field.StructuredDate is { } date &&
                    (previous.Value != date.Value || previous.State != date.State || previous.Meaning != date.Meaning))
                    yield return new(field.Field, previous.Original, date.Original);
            }
        }

        private static MaterialDocumentAnalysisResult Review(string reason) =>
            new(MaterialAnalysisOutcome.NeedsReview, MaterialAnalysisChannel.None, MaterialFieldsSaveOutcome.NotApplicable,
                SafeDetail: reason, SuggestedAction: MaterialRowAction.OpenHistory);

        private static MaterialDocumentAnalysisResult FromEntry(AutomaticRecognitionEntry entry, MaterialFieldsSaveOutcome fields) =>
            new(entry.Status == AutomaticRecognitionStatus.Recognized ? MaterialAnalysisOutcome.Full :
                entry.Status == AutomaticRecognitionStatus.Partial ? MaterialAnalysisOutcome.Partial : MaterialAnalysisOutcome.NeedsReview,
                MaterialAnalysisChannel.Cache, fields, SuggestedAction: MaterialRowAction.OpenHistory, Entry: entry);
    }
}
