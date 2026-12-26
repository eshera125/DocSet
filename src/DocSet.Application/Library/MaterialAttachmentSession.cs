using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

/// <summary>One open editor. Save and draft capture belong to its owner thread.</summary>
public sealed class MaterialAttachmentSession(
    Guid sessionId, ObjectSession session, ObjectData data, IMaterialRecognitionJournal journal,
    Func<bool> isActive, Func<MaterialWorkingSetSaveStatus> save, Func<DraftContent> captureDraft,
    IAutomaticAttemptStore? attempts = null)
    : IMaterialAttachmentStore, IMaterialWorkingSetPersistence
{
    private int busy;
    internal bool TryBegin() => Interlocked.CompareExchange(ref busy, 1, 0) == 0;
    internal void End() => Volatile.Write(ref busy, 0);

    internal IMaterialRecognitionJournal Journal => journal;
    internal ObjectData Data => data;
    internal IAutomaticAttemptStore? Attempts => attempts;
    internal MaterialWorkingSetSaveStatus Save() => save();

    private bool MatchesSession(AttachmentRequest request) =>
        request.SessionId == sessionId && isActive() && ReferenceEquals(data.Catalog, session.Catalog) &&
        ReferenceEquals(data.Files, session.Files) && data.ObjectFolder == session.Location.Folder &&
        data.LibraryFolder == session.Library.Folder && request.ObjectId == session.Catalog.Site.Id &&
        request.LibraryStoreId == session.Library.StoreId &&
        data.EditableDocuments(request.Scope, request.MaterialId) is not null;

    internal bool Current(AttachmentRequest request) =>
        MatchesSession(request) && session.Library.HasCurrentRevision();

    public bool IsTargetContextValid(AttachmentRequest request)
    {
        if (!MatchesSession(request)) return false;
        if (!session.Library.HasCurrentRevision())
            throw new SaveConflictException("Библиотека изменилась в другой сессии.");
        data.CheckReplacement(request.Scope, request.MaterialId, request.Replacement);
        return true;
    }

    private string Root(AttachmentRequest request) =>
        request.Scope == MaterialDocumentScope.Shared ? session.Library.Folder : session.Location.Folder;

    public async Task<MaterialAttachmentBindResult> ImportAndAttachAsync(AttachmentRequest request,
        Guid batchId, Guid jobId, PreparedMaterialPdf prepared, CancellationToken cancellationToken = default)
    {
        var row = journal.ReadCheckpoint(jobId);
        if (row.BatchId != batchId || row.Progress != MaterialRecognitionProgress.Cancelled ||
            row.Target is not null || row.Import is not null || !IsTargetContextValid(request))
            throw new InvalidOperationException("Цель прикрепления изменилась.");
        var root = Root(request);
        if (request.Input is not { } input || input.OriginalName != prepared.OriginalName)
            throw new InvalidDataException("Подготовлен другой исходный файл.");
        var docs = data.EditableDocuments(request.Scope, request.MaterialId)!;
        var duplicate = docs.FirstOrDefault(doc => string.Equals(doc.FileHash, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase));
        var intended = request.Replacement?.DocumentId ?? Guid.NewGuid();
        row = row with { SourceSha256 = prepared.SourceSha256, PdfName = prepared.VersionFileName,
            ConverterVersion = prepared.ConverterVersion };
        if (duplicate is null)
        {
            row = row with { Progress = MaterialRecognitionProgress.Pending,
                Import = new(jobId, request.MaterialId, prepared.OriginalName, prepared.PdfSha256,
                    request.Replacement?.DocumentId, intended) };
            journal.SaveCheckpoint(row);
        }

        AttachedMaterialDocument? attached = null;
        MaterialRecognitionTarget target;
        bool bindingStarted = false;
        try
        {
            var stored = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = duplicate is null ? session.Files.Import(prepared.PdfPath, root) : null;
                if (file is not null && file.Hash != prepared.PdfSha256 ||
                    session.Files.HashImportSource(input.SourcePath, RecognitionLimits.MaxFileBytes, cancellationToken) != prepared.SourceSha256)
                    throw new InvalidDataException("Содержимое файла изменилось.");
                return file;
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsTargetContextValid(request)) throw new InvalidOperationException("Материал изменился.");
            bindingStarted = duplicate is null;
            attached = duplicate is null
                ? data.AttachRecognizableDocument(request.Scope, request.MaterialId, prepared, stored!, request.Replacement, intended)
                : data.CaptureRecognitionOriginal(duplicate);
            if (attached?.Version is not { } version || !data.IsCurrentRecognitionOriginal(attached) ||
                attached.MaterialId != request.MaterialId || attached.Document.Scope != request.Scope ||
                attached.Baseline.FileHash != prepared.PdfSha256 || session.Files.Hash(attached.Path) != prepared.PdfSha256)
                throw new InvalidDataException("Не подтверждена версия оригинала.");
            target = new(jobId, request.MaterialId, attached.Document.Id, version,
                prepared.PdfSha256, AttachedMaterialDocument.Fingerprint(attached.Baseline), prepared.OriginalName);
        }
        catch (Exception e) when (Recoverable(e))
        {
            // A failure after mutation must leave the exact intention available for reconciliation.
            if (attached is { AlreadyAttached: false } ||
                bindingStarted && docs.Any(d => d.Id == intended && d.FileHash == prepared.PdfSha256)) throw;
            journal.SaveCheckpoint(row with { Import = null, Progress = cancellationToken.IsCancellationRequested
                ? MaterialRecognitionProgress.Cancelled : MaterialRecognitionProgress.Failed });
            throw;
        }
        if (attached.AlreadyAttached)
        {
            var result = new MaterialAttachmentBindResult(MaterialAttachmentBindOutcome.Duplicate,
                target.DocumentId, target.VersionId, attached.Path,
                VerifiedPdfSha256: target.Sha256);
            var report = MaterialAttachmentWorkflow.BuildUnconfirmedDuplicateRow(input, prepared, result);
            journal.SaveCheckpoint(row with { Import = null, Progress = MaterialRecognitionProgress.Unbound,
                Report = report with { JobId = jobId, SafeReason = null } });
            return result;
        }
        // If publication fails the intention still identifies this exact document. Save the working set anyway.
        string? warning = null;
        try { journal.SaveCheckpoint(row with { Import = null, Target = target }); }
        catch (Exception e) when (Recoverable(e)) { warning = "Запись привязки не подтверждена. Проверьте журнал."; }
        return new(MaterialAttachmentBindOutcome.Attached, target.DocumentId, target.VersionId, attached.Path,
            target.Baseline, SafeDetail: warning, VerifiedPdfSha256: target.Sha256);
    }

    internal static bool Recoverable(Exception error) => error is not (OutOfMemoryException or AccessViolationException);

    public Task<MaterialWorkingSetSaveResult> SaveWorkingSetAsync(AttachmentRequest request,
        IReadOnlyList<MaterialAttachedItem> attachedItems, CancellationToken cancellationToken = default)
    {
        var status = MaterialWorkingSetSaveStatus.Failed;
        try { if (Current(request)) status = save(); }
        catch (SaveConflictException) { status = MaterialWorkingSetSaveStatus.RevisionConflict; }
        catch (Exception e) when (Recoverable(e)) { status = MaterialWorkingSetSaveStatus.Failed; }
        // Even a failed save can have committed the shared library.
        var proofs = Proofs(request, attachedItems, null);
        return Task.FromResult(new MaterialWorkingSetSaveResult(status, proofs,
            session.MaterialFolderIssues.Count > 0 ? ["Не удалось обновить копию в папке материала."] : []));
    }

    public Task<MaterialWorkingSetDraftResult> WriteVerifiedDraftAsync(AttachmentRequest request,
        IReadOnlyList<MaterialAttachedItem> attachedItems, CancellationToken cancellationToken = default)
    {
        if (!Current(request)) throw new SaveConflictException("Сессия изменилась.");
        var entry = session.WriteDraft(captureDraft()) ?? throw new IOException("Черновик недоступен.");
        var draft = session.VerifyWrittenDraft(entry.Id, entry.Stamp);
        var proofs = Proofs(request, attachedItems, draft);
        foreach (var item in attachedItems)
        {
            if (!proofs.ContainsKey(item.DocumentId)) continue;
            try
            {
                var state = journal.ReadCheckpoint(item.JobId);
                journal.SaveCheckpoint(state with { DraftId = entry.Id, DraftStamp = entry.Stamp });
            }
            catch (Exception e) when (Recoverable(e)) { proofs.Remove(item.DocumentId); }
        }
        return Task.FromResult(new MaterialWorkingSetDraftResult(true, entry.Id, entry.Stamp, proofs));
    }

    private Dictionary<Guid, MaterialDocumentPersistenceProof> Proofs(AttachmentRequest request,
        IReadOnlyList<MaterialAttachedItem> items, WorkingDraft? draft)
    {
        var proofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>();
        foreach (var item in items)
        {
            try
            {
                var target = new MaterialRecognitionTarget(item.JobId, request.MaterialId, item.DocumentId,
                    item.VersionId, item.PdfSha256, item.BaselineFingerprint!);
                if (Verify(request, target, draft) is null) continue;
                proofs[item.DocumentId] = new(item.DocumentId, item.VersionId, item.PdfSha256,
                    draft is null ? MaterialPersistenceState.ConfirmedSaved : MaterialPersistenceState.ConfirmedDraft,
                    FolderCopyWarning: session.MaterialFolderIssues.Count > 0);
            }
            catch (Exception e) when (Recoverable(e)) { /* An unreadable version cannot prove another row. */ }
        }
        return proofs;
    }

    internal WorkingDraft? ReadDraft(MaterialRecognitionCheckpoint state) =>
        state.DraftId is { } id && state.DraftStamp is { } stamp ? session.TryVerifyWrittenDraft(id, stamp) : null;

    internal AttachedMaterialDocument? Capture(AttachmentRequest request, MaterialRecognitionTarget target)
    {
        if (!Current(request) || target.MaterialId != request.MaterialId) return null;
        var document = data.EditableDocuments(request.Scope, request.MaterialId)?.SingleOrDefault(d => d.Id == target.DocumentId);
        return document?.Scope == request.Scope && document.FileHash == target.Sha256 &&
            data.CaptureRecognitionOriginal(document) is { } original && original.Version == target.VersionId &&
            data.IsCurrentRecognitionOriginal(original) ? original : null;
    }

    // Return only a fingerprint reread from durable storage, never the editable document's fingerprint.
    internal string? Verify(AttachmentRequest request, MaterialRecognitionTarget target, WorkingDraft? draft = null)
    {
        if (Capture(request, target) is not { } current || session.Files is not IVersionedDocumentFiles files) return null;
        bool shared = request.Scope == MaterialDocumentScope.Shared;
        var documents = shared
            ? (draft is null ? session.Library.Load().Materials.AsEnumerable() : draft.Content.Library.Materials)
                .SingleOrDefault(c => c.Id == request.MaterialId && !c.IsArchived)?.Documents
            : (draft?.Content.Catalog.ToCatalog() ?? session.Repository.LoadCatalog()).ObjectMaterial(request.MaterialId)?.Documents;
        var doc = documents?.SingleOrDefault(d => d.Id == target.DocumentId);
        if (doc is null || doc.Scope != request.Scope || doc.FileHash != target.Sha256 ||
            doc.FilePath != current.Document.FilePath || doc.FilePath is null) return null;

        var context = (shared ? "card:" : "material:") + request.MaterialId;
        var inventory = files.Inventory(current.Root);
        var record = inventory.Records.SingleOrDefault(r => r.Context == context && r.DocumentId == doc.Id);
        if (!inventory.Versions.Any(v => v.Id == target.VersionId && v.FileRecordId == record?.Id && v.Sha256 == target.Sha256) ||
            !inventory.Locations.Any(l => l.VersionId == target.VersionId && l.RelativePath == doc.FilePath))
            return null;
        if (draft is null)
        {
            if (!inventory.Links.Any(l => l.Context == context && l.DocumentId == doc.Id && l.VersionId == target.VersionId))
                return null;
        }
        else
        {
            var edits = shared ? draft.Content.Library.MaterialVersions ?? [] : draft.Content.MaterialVersions;
            if (!edits.Any(e => e.Context == context && e.DocumentId == doc.Id && e.VersionId == target.VersionId) ||
                !draft.Files.Any(f => f.Scope == (shared ? DraftStoreScope.Library : DraftStoreScope.Object) &&
                    f.Path == doc.FilePath && f.Sha256 == target.Sha256 && f.VersionId == target.VersionId))
                return null;
        }
        return files.Hash(current.Path) == target.Sha256 && session.Library.HasCurrentRevision()
            ? AttachedMaterialDocument.Fingerprint(doc) : null;
    }
}
