using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

public enum RecognitionProvider { LocalPdfText, LocalOcr, Ollama, MistralOcr, OpenRouterVision, CustomProvider }
public enum RecognitionMode { LocalOnly, Ollama, LocalWithOllama, CloudOnConfirmation, AutomaticHybrid, AutomaticDirectVision }
public enum RecognizedKind { Other, Certificate, Declaration, Passport, Manual, ExemptionLetter, TechnicalDescription, Label }
public enum Requisite { Type, Number, Date, Expiration, Manufacturer, Product, Model, Standards, PageCount, ValidFrom }
public enum ValueState { Found, Absent, Unreadable, NotFound, NotApplicable }
public enum Verification { Review, FormatValid, Invalid, Confirmed }
public enum LocalEvidence { Confirmed, NoConfirmation, OcrError, Conflict }
public enum PageBlockRole { Body, Heading, Footer }

public static class RecognitionLimits
{
    public const int MaxFiles = 100;
    public const int MaxPagesPerFile = 250;
    public const int MaxImageSide = 3000;
    public const long MaxFileBytes = 150L * 1024 * 1024;
}

public sealed record RecognitionOptions(RecognitionMode Mode = RecognitionMode.LocalOnly, string? Model = null,
    bool UsePageImages = false, RecognitionProvider? CloudProvider = null);

public sealed record RecognitionSource(string Path, string OriginalName, string Sha256, long Length);
public sealed record PageRegion(double X, double Y, double Width, double Height); // 0..1, от верхнего левого угла
public sealed record OcrConfidence(double Percent, string Origin);
public sealed record TextBlock(string Text, PageRegion? Region = null, OcrConfidence? Confidence = null,
    PageBlockRole Role = PageBlockRole.Body);
public sealed record RecognizedPage(int Number, RecognitionProvider Provider, IReadOnlyList<TextBlock> Blocks,
    string? Warning = null, bool Unreadable = false, int Rotation = 0,
    IReadOnlyList<NumberReading>? NumberReadings = null, bool OcrFailed = false);
public sealed record FieldSource(int Page, int? Block, string Quote, string? Context = null);
public sealed record RecognizedField(Requisite Field, string? Value, ValueState State, Verification Verification,
    FieldSource? Source = null, string? Note = null, IReadOnlyList<NumberCandidate>? NumberCandidates = null,
    IReadOnlyList<RegistryCheck>? RegistryChecks = null, DocumentDateMeaning? DateMeaning = null,
    DocumentDatePrecision? DatePrecision = null, MaterialDate? StructuredDate = null, string? RawValue = null,
    LocalEvidence? LocalEvidence = null, RecognitionProvider? SourceProvider = null, bool DependsOnValidFrom = false,
    FieldSource? LocalSource = null);
public sealed record RecognitionResult(Guid Id, RecognitionSource Source, RecognizedKind Kind,
    IReadOnlyList<RecognizedPage> Pages, IReadOnlyList<RecognizedField> Fields,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> Errors, RecognitionOptions Options,
    IReadOnlyList<RecognizedField>? ModelFields = null, CloudOperation? Cloud = null, bool Ambiguous = false, bool DetailsRemoved = false);

public interface IPdfTextExtractor
{
    IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken);
}

public interface IImageOcr
{
    ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken);
}

public interface INumberRegionOcr
{
    Task<IReadOnlyList<NumberReading>> ReadAsync(PageImage image, int page, PageRegion region, int rotation,
        bool multiline, CancellationToken cancellationToken);
}

public sealed record PageImage(byte[] Jpeg, int Width, int Height, byte[]? Grayscale = null);
public sealed record PageAddress(string Path, int Number);
public interface IPageImages
{
    Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken);
}

public interface IPageImageDocument : IDisposable
{
    int Count { get; }
    Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken);
}

public interface IPageRegionImages
{
    Task<PageImage> RenderRegionAsync(int page, PageRegion region, CancellationToken cancellationToken);
}

public interface IPageVisionImages
{
    Task<PageImage> RenderVisionAsync(int page, PageRegion? region, CancellationToken cancellationToken);
}

public static class PageImageReading
{
    public static async Task<int> CountAsync(this IPageImages images, string path, CancellationToken cancellationToken)
    {
        using var document = await images.OpenAsync(path, cancellationToken).ConfigureAwait(false);
        return document.Count;
    }

    public static async Task<PageImage> RenderAsync(this IPageImages images, PageAddress page, CancellationToken cancellationToken)
    {
        using var document = await images.OpenAsync(page.Path, cancellationToken).ConfigureAwait(false);
        return await document.RenderAsync(page.Number, cancellationToken).ConfigureAwait(false);
    }
}

public interface IDocumentClassifier
{
    RecognizedKind Classify(IReadOnlyList<RecognizedPage> pages);
}

public interface IPageStructureAnalyzer
{
    RecognizedPage Analyze(RecognizedPage page);
}

public interface IRequisiteExtractor
{
    IReadOnlyList<RecognizedField> Extract(RecognizedKind kind, IReadOnlyList<RecognizedPage> pages);
}

public interface IRequisiteValidator
{
    RecognizedField Validate(RecognizedKind kind, RecognizedField value);
}

public interface IRecognitionProvider
{
    RecognitionProvider Kind { get; }
    Task<ProviderResult> ExtractAsync(ProviderInput input, CancellationToken cancellationToken);
}

public sealed record ProviderInput(string Model, IReadOnlyList<RecognizedPage> Pages, bool UseImages,
    Func<int, CancellationToken, Task<PageImage>> Render, RecognizedKind DocumentKind = RecognizedKind.Other,
    IReadOnlyList<NumberCandidate>? NumberCandidates = null,
    Func<int, PageRegion, CancellationToken, Task<PageImage?>>? RenderRegion = null);
public sealed record ProviderField(Requisite Field, int Page, string Quote, string Value,
    string? Evidence = null, PageRegion? Region = null, bool FromImage = false);
public sealed record ProviderResult(IReadOnlyList<ProviderField> Fields, IReadOnlyList<RecognizedPage>? Pages = null,
    IReadOnlyList<string>? Warnings = null);

public interface IRecognitionPipeline
{
    Task<RecognitionResult> ReadAsync(Guid id, string path, RecognitionOptions options, CancellationToken cancellationToken);
}

public interface IPageGroupWriter
{
    Task WriteAsync(IReadOnlyList<PageAddress> pages, string destination, CancellationToken cancellationToken);
}

public enum RecognitionJobState { Pending, Running, Ready, Failed, Cancelled, Interrupted, Stale }
public sealed record RecognitionJob(Guid Id, string Path, RecognitionOptions Options, RecognitionJobState State,
    RecognitionResult? Result = null, string? Error = null, string? Sha256 = null, int ContractVersion = 0,
    DateTimeOffset? CreatedAt = null, int Attempts = 0, Guid? ObjectId = null);

public interface IRecognitionStore
{
    IReadOnlyList<RecognitionJob> ReadJobs();
    RecognitionJob ReadJob(Guid id);
    IDisposable LockEnqueue();
    IDisposable? TryOwnJob(Guid id);
    void Save(RecognitionJob job);
    void RecordImport(RecognitionImport entry);
}

public sealed record RecognitionImport(Guid DocumentId, Guid MaterialId, string Sha256,
    IReadOnlyList<ImportPage> Pages, DateTimeOffset At, IReadOnlyList<RecognizedField>? ConfirmedFields = null, bool Applied = true,
    Guid? CloudOperationId = null);
public sealed record ImportPage(Guid JobId, string OriginalName, string Sha256, int Page, int OutputPage, Guid? OriginalVersionId = null);
public sealed record RecognitionInputPage(RecognitionResult Result, int Page);

public interface IRecognitionQueue
{
    IReadOnlyList<RecognitionJob> Jobs { get; }
    IReadOnlyList<RecognitionJob> Enqueue(IEnumerable<string> paths, RecognitionOptions options);
    Task RunAsync(Guid id, CancellationToken cancellationToken);
}
