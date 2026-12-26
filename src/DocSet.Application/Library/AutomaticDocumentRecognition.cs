using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;
using System.Text.Json.Serialization;

namespace DocSet.Application.Library;

public sealed record AttachedMaterialDocument(MaterialDocument Document, MaterialDocument Baseline, Guid MaterialId,
    string Root, string Path, Guid? Version, bool AlreadyAttached, Guid? ObjectId = null)
{
    public static string Fingerprint(MaterialDocument document) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            document.Kind, document.Number, document.Dates, document.SheetCount,
            document.HasAttentionMark, document.AttentionNote
        })));
}

public enum RecognitionTechnicalResult { NotRequested, Received, InvalidResponse, ApiError, Cancelled, Uncertain, LocalError }
public enum RecognitionRequisitesState { Filled, Partial, Review, NotFound }
public sealed record RecognitionConflict(Requisite Field, string Current, string Proposed);
public sealed record RecognitionWriteBlock(Requisite Field, string Reason);

public sealed record AutomaticRecognitionEntry(Guid Id, Guid DocumentId, Guid MaterialId, Guid? VersionId, string Sha256,
    DateTimeOffset At, AutomaticRecognitionStatus Status, string Detail, IReadOnlyList<RecognizedField> Fields,
    IReadOnlyList<int> Pages, CloudOperation? Cloud = null, bool Applied = false,
    IReadOnlyList<RecognizedField>? LocalFields = null, IReadOnlyDictionary<int, string>? SelectionReasons = null,
    DocumentPageGroup? Group = null, bool MayApplyFields = false, IReadOnlyList<Requisite>? AppliedFields = null,
    string? RequestKey = null, bool? IndependentReview = null,
    IReadOnlyList<DocumentPageGroup>? Groups = null, IReadOnlyList<RecognitionConflict>? Conflicts = null,
    IReadOnlyList<RecognitionWriteBlock>? WriteBlocks = null, IReadOnlyList<Requisite>? PendingFields = null,
    IReadOnlyList<Requisite>? UserConfirmedFields = null, Guid? JobId = null, Guid? ObjectId = null)
{
    public bool MatchesTarget(AttachedMaterialDocument target) =>
        DocumentId == target.Document.Id && MaterialId == target.MaterialId && VersionId == target.Version &&
        (ObjectId is null || ObjectId == target.ObjectId) &&
        string.Equals(Sha256, target.Baseline.FileHash, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public RecognitionTechnicalResult TechnicalResult => (Cloud?.Failure, Status) switch
    {
        (CloudFailure.Cancelled, _) or (_, AutomaticRecognitionStatus.Cancelled) => RecognitionTechnicalResult.Cancelled,
        (_, AutomaticRecognitionStatus.Pending or AutomaticRecognitionStatus.Uncertain) => RecognitionTechnicalResult.Uncertain,
        (CloudFailure.InvalidResponse, _) => RecognitionTechnicalResult.InvalidResponse,
        (not null, _) => RecognitionTechnicalResult.ApiError,
        (null, AutomaticRecognitionStatus.Error) => RecognitionTechnicalResult.LocalError,
        _ => Cloud is null ? RecognitionTechnicalResult.NotRequested : RecognitionTechnicalResult.Received
    };

    [JsonIgnore]
    public RecognitionRequisitesState RequisitesState => Status switch
    {
        AutomaticRecognitionStatus.Recognized => RecognitionRequisitesState.Filled,
        AutomaticRecognitionStatus.Review or AutomaticRecognitionStatus.Ambiguous => RecognitionRequisitesState.Review,
        _ => Fields.Any(requisite => requisite.Field != Requisite.PageCount && requisite.Verification == Verification.FormatValid &&
            requisite.State is ValueState.Found or ValueState.Absent or ValueState.NotApplicable)
            ? RecognitionRequisitesState.Partial : RecognitionRequisitesState.NotFound
    };
}

public sealed partial class ObjectData
{
    public const string PendingDocumentKind = "Документ";

    public AttachedMaterialDocument AttachRecognizableDocument(MaterialDocumentScope scope, string source, string hash,
        MaterialDocument? replace = null) =>
        AttachRecognizableDocument(scope, source, hash, _currentCard, _currentObjectMaterial, replace);

    public AttachedMaterialDocument AttachRecognizableDocument(MaterialDocumentScope scope, Guid materialId, string source,
        StoredFile imported) =>
        AttachRecognizableDocument(scope, source, imported.Hash, Catalog.Material(materialId), Catalog.ObjectMaterial(materialId),
            imported: imported);

    internal IReadOnlyList<MaterialDocument>? EditableDocuments(MaterialDocumentScope scope, Guid materialId) =>
        scope switch
        {
            MaterialDocumentScope.Shared when Catalog.Material(materialId) is { IsArchived: false } card => card.Documents,
            MaterialDocumentScope.Object => Catalog.ObjectMaterial(materialId)?.Documents,
            _ => null
        };

    internal MaterialDocument? CheckReplacement(MaterialDocumentScope scope, Guid materialId, AttachmentReplacementTarget? expected)
    {
        if (expected is null) return null;
        var doc = EditableDocuments(scope, materialId)?.SingleOrDefault(d => d.Id == expected.DocumentId);
        if (doc is null || doc.Scope != scope || doc.FilePath != expected.ExpectedFilePath ||
            doc.FileHash != expected.ExpectedFileHash || (doc.FilePath is null) != (expected.ExpectedVersionId is null) ||
            CaptureRecognitionOriginal(doc)?.Version != expected.ExpectedVersionId ||
            doc.FilePath is not null && (FullPath(doc) is not { } path || Files!.Hash(path) != doc.FileHash))
            throw new InvalidOperationException("Заменяемый документ изменился.");
        return doc;
    }

    public AttachedMaterialDocument AttachRecognizableDocument(MaterialDocumentScope scope, Guid materialId,
        PreparedMaterialPdf prepared, StoredFile imported, AttachmentReplacementTarget? replacement = null,
        Guid? intendedDocumentId = null)
    {
        var docs = EditableDocuments(scope, materialId) ?? throw new InvalidOperationException("Материал недоступен.");
        var root = scope == MaterialDocumentScope.Shared ? LibraryFolder : ObjectFolder;
        if (root is null || Files?.Resolve(root, imported.RelativePath) is not { } path ||
            !imported.RelativePath.Replace('\\', '/').StartsWith("files/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, prepared.PdfPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(imported.Hash, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase) ||
            Files.Hash(path) != prepared.PdfSha256 || !MaterialAttachmentSourceExtensions.IsPdf(path) ||
            intendedDocumentId == Guid.Empty || replacement is null && docs.Any(d => d.Id == intendedDocumentId))
            throw new InvalidDataException("Управляемая версия PDF не подтверждена.");
        var replace = CheckReplacement(scope, materialId, replacement);
        if (docs.FirstOrDefault(d => d.FileHash == prepared.PdfSha256) is { } existing &&
            (CaptureRecognitionOriginal(existing) is not { Version: not null } original ||
                Files.Hash(original.Path) != prepared.PdfSha256))
            throw new InvalidDataException("Существующий оригинал требует восстановления.");
        return AttachRecognizableDocument(scope, prepared.VersionFileName, prepared.PdfSha256,
            Catalog.Material(materialId), Catalog.ObjectMaterial(materialId), replace, imported, intendedDocumentId);
    }

    private AttachedMaterialDocument AttachRecognizableDocument(MaterialDocumentScope scope, string source, string hash,
        Material? card, ObjectMaterial? owner, MaterialDocument? replace = null, StoredFile? imported = null,
        Guid? intendedDocumentId = null)
    {
        bool shared = scope == MaterialDocumentScope.Shared;
        var documents = shared ? card?.Documents : owner?.Documents;
        var root = shared ? LibraryFolder : ObjectFolder;
        if (documents is null || root is null || Files is not IVersionedDocumentFiles versions)
            throw new InvalidOperationException("Выберите материал и откройте его хранилище файлов.");
        if (replace is not null && !documents.Contains(replace))
            throw new InvalidOperationException("Выберите редактируемый документ этого материала.");
        Guid materialId = shared ? card!.Id : owner!.Id;
        string context = shared ? "card:" + materialId : MaterialFileContext(materialId);
        var duplicate = documents.FirstOrDefault(doc => doc.FilePath is not null &&
            string.Equals(doc.FileHash, hash, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null) return Capture(duplicate, true);

        MaterialDocument document;
        if (replace is null)
        {
            document = AddMaterialDocument(scope, PendingDocumentKind, null, source, hash, card, owner, imported, intendedDocumentId);
        }
        else
        {
            var stored = imported ?? ImportFile(source, root);
            if (!string.Equals(stored.Hash, hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Файл изменился после выбора.");
            stored = stored with { VersionId = versions.Register(root, context, replace.Id, stored, Path.GetFileName(source), bind: false).Id };
            var table = shared ? CardDocuments : ObjectDocuments;
            ChangeFile(replace, stored, table.History, () => OnFileChanged(replace),
                action => table.PushContextAction(materialId, action, shared ? card!.Documents : Catalog.AllDocumentsOf(owner!)));
            document = replace;
        }
        return Capture(document, false);

        AttachedMaterialDocument Capture(MaterialDocument doc, bool alreadyAttached)
        {
            string path = Files.Resolve(root, doc.FilePath) ?? throw new IOException("Путь оригинала недоступен.");
            return new(doc, doc.Snapshot(), materialId, root, path, CurrentVersion(versions, root, context, doc.Id),
                alreadyAttached, shared ? null : Catalog.Site.Id);
        }
    }

    public bool IsCurrentRecognitionOriginal(AttachedMaterialDocument attached)
    {
        var doc = attached.Document;
        bool shared = doc.Scope == MaterialDocumentScope.Shared;
        var documents = shared ? Catalog.Materials.SingleOrDefault(material => material.Id == attached.MaterialId)?.Documents :
            Catalog.ObjectMaterials.SingleOrDefault(material => material.Id == attached.MaterialId)?.Documents;
        if (documents?.Contains(doc) != true || doc.FileHash != attached.Baseline.FileHash ||
            doc.FilePath != attached.Baseline.FilePath) return false;
        var context = shared ? "card:" + attached.MaterialId : MaterialFileContext(attached.MaterialId);
        return Files is IVersionedDocumentFiles versions &&
            CurrentVersion(versions, attached.Root, context, doc.Id) == attached.Version;
    }

    public AttachedMaterialDocument? CaptureRecognitionOriginal(MaterialDocument doc)
    {
        bool shared = Catalog.Materials.Any(material => material.Documents.Contains(doc));
        var materialId = shared ? Catalog.Materials.Single(material => material.Documents.Contains(doc)).Id :
            Catalog.ObjectMaterials.SingleOrDefault(material => material.Documents.Contains(doc))?.Id;
        string? root = shared ? LibraryFolder : ObjectFolder;
        if (materialId is null || root is null || Files is not IVersionedDocumentFiles files ||
            files.Resolve(root, doc.FilePath) is not { } path) return null;
        string context = shared ? "card:" + materialId : MaterialFileContext(materialId.Value);
        return new(doc, doc.Snapshot(), materialId.Value, root, path, CurrentVersion(files, root, context, doc.Id), true,
            shared ? null : Catalog.Site.Id);
    }

    public bool ApplyAutomaticRequisites(AttachedMaterialDocument attached, AutomaticRecognitionEntry entry) =>
        ApplyAutomaticRequisites(attached, entry, out _);

    public bool ApplyAutomaticRequisites(AttachedMaterialDocument attached, AutomaticRecognitionEntry entry,
        out IReadOnlyList<Requisite> appliedFields) =>
        ApplyAutomaticRequisites(attached, entry, out appliedFields, out _);

    public bool ApplyAutomaticRequisites(AttachedMaterialDocument attached, AutomaticRecognitionEntry entry,
        out IReadOnlyList<Requisite> appliedFields, out IReadOnlyList<RecognitionWriteBlock> writeBlocks,
        Requisite? confirmedField = null)
    {
        var applied = new List<Requisite>();
        var blocked = new List<RecognitionWriteBlock>();
        appliedFields = applied;
        writeBlocks = blocked;
        var doc = attached.Document;
        if (attached.Version is null || !entry.MatchesTarget(attached) || !IsCurrentRecognitionOriginal(attached))
        {
            blocked.AddRange(entry.Fields.Select(field => new RecognitionWriteBlock(field.Field, "Версия оригинала изменилась.")));
            return false;
        }
        using var original = File.OpenRead(attached.Path);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
        if (!string.Equals(entry.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 оригинала изменился. Реквизиты сохранены в истории.");

        var baseline = attached.Baseline;
        var before = doc.Snapshot();
        var after = doc.Snapshot();
        string? kind = Candidate(Requisite.Type)?.Value;
        if (confirmedField is not null && confirmedField != Requisite.Type &&
            (doc.Kind.Length == 0 || doc.Kind == PendingDocumentKind)) kind = null;
        bool compatible = kind is not null && (doc.Kind.Length == 0 || doc.Kind == PendingDocumentKind ||
            string.Equals(doc.Kind, kind, StringComparison.OrdinalIgnoreCase));
        if (compatible)
        {
            if (Selected(Requisite.Type) && doc.Kind == baseline.Kind && (doc.Kind.Length == 0 || doc.Kind == PendingDocumentKind))
            {
                after.Kind = kind!;
                applied.Add(Requisite.Type);
            }
            if (Selected(Requisite.Number) && doc.Number.Length == 0 && doc.Number == baseline.Number &&
                Candidate(Requisite.Number)?.Value is { } number)
            {
                after.Number = number;
                applied.Add(Requisite.Number);
            }
            if (!doc.Dates.LegacyNeedsReview)
            {
                ApplyDate(MaterialDateSlot.Document, Requisite.Date);
                ApplyDate(MaterialDateSlot.From, Requisite.ValidFrom, doc.Dates.ValidUntil?.Value);
                ApplyDate(MaterialDateSlot.Until, Requisite.Expiration, after.Dates.ValidFrom?.Value);
            }
        }
        if (Selected(Requisite.PageCount) && doc.SheetCount is null && doc.SheetCount == baseline.SheetCount &&
            int.TryParse(entry.Fields.SingleOrDefault(field => field.Field == Requisite.PageCount &&
                field.State == ValueState.Found && field.Verification == Verification.FormatValid)?.Value, out int count) &&
            count is >= 1 and <= RecognitionLimits.MaxPagesPerFile)
        {
            after.SheetCount = count;
            applied.Add(Requisite.PageCount);
        }
        if (confirmedField is null &&
            (entry.Status is AutomaticRecognitionStatus.Ambiguous or AutomaticRecognitionStatus.Error or AutomaticRecognitionStatus.Uncertain ||
             entry.Status == AutomaticRecognitionStatus.Review && entry.IndependentReview != false ||
             applied.Any(key => entry.Fields.Any(field => field.Field == key &&
                field.LocalEvidence is LocalEvidence.NoConfirmation or LocalEvidence.OcrError))) &&
            !doc.HasAttentionMark && doc.AttentionNote.Length == 0 && doc.HasAttentionMark == baseline.HasAttentionMark &&
            doc.AttentionNote == baseline.AttentionNote)
        {
            after.HasAttentionMark = true;
            after.AttentionNote = entry.IndependentReview == true
                ? "Сверьте кандидаты и источники в истории распознавания."
                : entry.Detail[..Math.Min(entry.Detail.Length, 200)];
        }
        // Optional fields without a candidate are not rejected writes.
        foreach (var field in entry.Fields.Where(field => Selected(field.Field) && !applied.Contains(field.Field) &&
            field.State is not (ValueState.NotFound or ValueState.NotApplicable)))
            blocked.Add(new(field.Field, BlockReason(field)));
        if (applied.Count == 0 && before.HasAttentionMark == after.HasAttentionMark) return false;
        AddRecognitionHistory(attached, before, after, apply: true);
        return true;

        RecognizedField? Candidate(Requisite key)
        {
            if (!entry.MayApplyFields || entry.Group is not { } group ||
                entry.Status is not (AutomaticRecognitionStatus.Recognized or AutomaticRecognitionStatus.Partial or AutomaticRecognitionStatus.Review))
                return null;
            var matches = entry.Fields.Where(field => field.Field == key &&
                (field.Verification == Verification.FormatValid && field.LocalEvidence != LocalEvidence.Conflict ||
                 ExplicitlyConfirmed(field)) &&
                (field.State is ValueState.Found or ValueState.Absent or ValueState.NotApplicable || ExplicitlyConfirmed(field)) &&
                field.Source is { } source &&
                (entry.Cloud is null || source.Block is not null ||
                 field.LocalEvidence is LocalEvidence.NoConfirmation or LocalEvidence.OcrError ||
                 ExplicitlyConfirmed(field)) &&
                source.Quote.Length > 0 && source.Page >= group.FirstPage && source.Page <= group.LastPage &&
                entry.Pages.Contains(source.Page) && group.SelectedPages.Contains(source.Page)).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        bool ExplicitlyConfirmed(RecognizedField field) => confirmedField == field.Field &&
            (field.LocalEvidence == LocalEvidence.Conflict || AutomaticRequisiteSchema.CanConfirmDateFromOriginal(field));

        void ApplyDate(MaterialDateSlot slot, Requisite field, MaterialDateValue? opposite = null)
        {
            if (!Selected(field) || Candidate(field) is not { StructuredDate: { } date } candidate ||
                date.NeedsReview && candidate.LocalEvidence is not (LocalEvidence.NoConfirmation or LocalEvidence.OcrError) &&
                confirmedField != field) return;
            var current = doc.Dates.Get(slot);
            bool confirmingWrittenDate = confirmedField == field && entry.AppliedFields?.Contains(field) == true &&
                current == date && current.NeedsReview && current == baseline.Dates.Get(slot);
            if (!confirmingWrittenDate && (current is not null || baseline.Dates.Get(slot) is not null)) return;
            if (date.Value is { } value && opposite is not null &&
                (slot == MaterialDateSlot.From ? value.IsAfter(opposite) : opposite.IsAfter(value))) return;
            after.Dates = after.Dates.WithDate(slot, confirmedField == field ? date with { NeedsReview = false } : date);
            applied.Add(field);
        }

        bool Selected(Requisite field) => confirmedField is null || confirmedField == field;

        string BlockReason(RecognizedField field)
        {
            if (field.Field == Requisite.PageCount && doc.SheetCount is not null)
                return "Количество листов уже заполнено.";
            if (field.Field != Requisite.PageCount && !entry.MayApplyFields)
                return "Автоматическое применение к этому экземпляру заблокировано. " + entry.Detail;
            if (field.LocalEvidence == LocalEvidence.Conflict && confirmedField != field.Field)
                return field.Note ?? "Источники содержат разные значения.";
            if (field.Verification != Verification.FormatValid && confirmedField != field.Field ||
                field.Field != Requisite.PageCount && Candidate(field.Field) is null)
                return field.Note ?? "Нет допустимого значения и свидетельства для записи.";
            if (!compatible && field.Field is not (Requisite.Type or Requisite.PageCount))
                return "Сначала укажите совместимый тип документа.";
            if (field.Field is Requisite.Date or Requisite.ValidFrom or Requisite.Expiration)
            {
                if (doc.Dates.LegacyNeedsReview) return "В карточке есть прежняя запись дат, требующая сверки.";
                var slot = field.Field == Requisite.Date ? MaterialDateSlot.Document :
                    field.Field == Requisite.ValidFrom ? MaterialDateSlot.From : MaterialDateSlot.Until;
                if (doc.Dates.Get(slot) is null && baseline.Dates.Get(slot) is null)
                    return field.StructuredDate?.Value is null ? "Дата требует сверки." : "Значение нарушает порядок границ срока действия.";
            }
            return "Поле уже заполнено или было изменено пользователем.";
        }

    }

    public void KeepSavedRecognitionUndo(AttachedMaterialDocument attached, MaterialDocument before) =>
        AddRecognitionHistory(attached, before, attached.Document.Snapshot(), apply: false);

    private void AddRecognitionHistory(AttachedMaterialDocument attached, MaterialDocument before, MaterialDocument after, bool apply)
    {
        var doc = attached.Document;
        var table = doc.Scope == MaterialDocumentScope.Shared ? CardDocuments : ObjectDocuments;
        var action = new DelegateAction("Заполнение реквизитов документа", () => Change(before), () => Change(after));
        if (apply) action.Redo();
        var items = doc.Scope == MaterialDocumentScope.Shared
            ? Catalog.Material(attached.MaterialId)!.Documents
            : Catalog.AllDocumentsOf(Catalog.ObjectMaterial(attached.MaterialId)!);
        table.PushContextAction(attached.MaterialId, action, items);

        void Change(MaterialDocument values)
        {
            if (!IsCurrentRecognitionOriginal(attached))
                throw new InvalidOperationException("Оригинал этого документа изменился.");
            (doc.Kind, doc.Number, doc.Dates, doc.SheetCount, doc.HasAttentionMark, doc.AttentionNote) =
                (values.Kind, values.Number, values.Dates, values.SheetCount, values.HasAttentionMark, values.AttentionNote);
            OnFileChanged(doc);
        }
    }
}
