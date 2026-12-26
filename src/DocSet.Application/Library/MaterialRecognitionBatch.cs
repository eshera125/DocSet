using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record MaterialRecognitionTarget(Guid JobId, Guid MaterialId, Guid DocumentId, Guid VersionId,
    string Sha256, string Baseline, string? OriginalName = null);

public sealed record MaterialRecognitionImport(Guid Id, Guid MaterialId, string OriginalName, string Sha256,
    Guid? ReplacementDocumentId = null, Guid? IntendedDocumentId = null);

public sealed record MaterialRecognitionItem(Guid JobId, int SequenceNumber, Guid MaterialId, string OriginalName);

public sealed record MaterialRecognitionBatch(Guid Id, Guid ObjectId, Guid LibraryStoreId, DateTimeOffset Created,
    MaterialRecognitionTarget[] Targets, int ContractVersion = 1, MaterialRecognitionImport[]? PendingImports = null, Guid? CloudConsentId = null,
    MaterialDocumentScope? Scope = null, Guid? PolicyRevision = null, MaterialRecognitionItem[]? Items = null,
    string? RouteFingerprint = null);

public enum MaterialRecognitionProgress
{
    Pending, Processing, ResultReady, Finished, NeedsReview, Applying, Cancelled, Stale, Unbound, Failed
}

public sealed record MaterialRecognitionCheckpoint(Guid JobId,
    [property: System.Text.Json.Serialization.JsonRequired] MaterialRecognitionProgress Progress,
    Guid? ResultId = null, int Attempts = 0, string? AppliedFingerprint = null, Requisite[]? ApplicationFields = null,
    Guid? BatchId = null, MaterialRecognitionImport? Import = null, MaterialRecognitionTarget? Target = null,
    string? SourceSha256 = null, string? PdfName = null, string? ConverterVersion = null,
    Guid? DraftId = null, string? DraftStamp = null, MaterialAttachmentRowReport? Report = null);

public interface IMaterialRecognitionJournal
{
    IReadOnlyList<string> BatchDiagnostics { get; }
    IDisposable? TryOwnBatch(Guid id);
    IDisposable? TryOwnDocument(Guid id);
    void SaveBatch(MaterialRecognitionBatch batch);
    IReadOnlyList<MaterialRecognitionBatch> ReadBatches();
    MaterialRecognitionCheckpoint ReadCheckpoint(Guid id);
    void SaveCheckpoint(MaterialRecognitionCheckpoint checkpoint);
    IReadOnlyList<AutomaticRecognitionEntry> ReadAutomatic(Guid documentId);
    void RecordAutomatic(AutomaticRecognitionEntry entry);
}
