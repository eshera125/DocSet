using System.Text;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;

namespace DocSet.Application.Library;

/// <summary>Правила поддерживаемых расширений и безопасного имени версии PDF для вложений материалов.</summary>
public static class MaterialAttachmentSourceExtensions
{
    public const int MaxStemLength = 120;

    public static readonly IReadOnlyList<string> Supported = Array.AsReadOnly(new[] { ".pdf", ".jpg", ".jpeg", ".png" });
    public static readonly IReadOnlyList<string> Images = Array.AsReadOnly(new[] { ".jpg", ".jpeg", ".png" });

    public static bool IsSupported(string? pathOrName)
    {
        string ext = ExtractExtension(pathOrName);
        return Supported.Any(item => string.Equals(item, ext, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsPdf(string? pathOrName) =>
        string.Equals(ExtractExtension(pathOrName), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsImage(string? pathOrName)
    {
        string ext = ExtractExtension(pathOrName);
        return Images.Any(item => string.Equals(item, ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Возвращает только имя файла без каталогов для безопасного отображения в отчётах и UI.</summary>
    public static string ExtractSafeOriginalName(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return "document";
        string[] segments = pathOrName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        string name = segments.Length > 0 ? segments[^1].Trim() : string.Empty;
        if (name.Any(char.IsControl)) name = new string(name.Select(c => char.IsControl(c) ? '_' : c).ToArray());
        return name.Length > 0 ? name : "document";
    }

    /// <summary>
    /// Формирует безопасное имя версии с расширением <c>.pdf</c> по правилам Windows:
    /// сохраняет базовое имя (<c>Лист.01.JPG</c> → <c>Лист.01.pdf</c>), убирает каталоги,
    /// недопустимые символы, зарезервированные имена устройств и двойные суффиксы.
    /// </summary>
    public static string NormalizePdfVersionName(string? sourcePathOrName)
    {
        string original = ExtractSafeOriginalName(sourcePathOrName);
        string stem = StripTrailingExtensions(original);

        var builder = new StringBuilder(stem.Length);
        foreach (char ch in stem)
        {
            builder.Append(ch < 32 || "<>:\"|?*/\\".Contains(ch) ? '_' : ch);
        }

        string cleaned = builder.ToString().Trim().TrimEnd('.', ' ');
        if (cleaned.Length > MaxStemLength)
            cleaned = cleaned[..MaxStemLength].TrimEnd('.', ' ');
        if (cleaned.Length == 0)
            cleaned = "document";

        string candidate = cleaned + ".pdf";
        if (!StoragePath.IsWindowsSegment(candidate))
            candidate = "_" + candidate;

        return candidate;
    }

    private static string ExtractExtension(string? pathOrName)
    {
        string name = ExtractSafeOriginalName(pathOrName);
        int dot = name.LastIndexOf('.');
        return dot >= 0 ? name[dot..] : string.Empty;
    }

    private static string StripTrailingExtensions(string fileName)
    {
        string current = fileName;
        int dot = current.LastIndexOf('.');
        if (dot > 0)
            current = current[..dot];

        // Исключить двойные суффиксы вроде "scan.jpg.pdf" или "doc.pdf.pdf", сохраняя значимые точки вроде "Лист.01".
        while (true)
        {
            int nestedDot = current.LastIndexOf('.');
            if (nestedDot <= 0) break;
            string suffix = current[nestedDot..];
            if (!Supported.Any(ext => string.Equals(ext, suffix, StringComparison.OrdinalIgnoreCase)))
                break;
            current = current[..nestedDot];
        }

        return current;
    }
}

/// <summary>Типизированная причина отказа подготовки исходного файла материала.</summary>
public enum MaterialPdfPreparationFailureKind
{
    None = 0,
    UnsupportedFormat,
    SourceNotFound,
    SourceUnreadable,
    SourceChangedDuringRead,
    SymlinkOrUnsafePath,
    EmptyFile,
    FileTooLarge,
    OutputTooLarge,
    InvalidPdf,
    PasswordProtectedPdf,
    TooManyPages,
    InvalidImage,
    MultiFrameImage,
    ImagePixelLimitExceeded,
    DecompressionBomb,
    ConverterUnavailable,
    ConverterTimeout,
    ConverterFailed,
    Cancelled
}

/// <summary>
/// Подготовленный канонический PDF для импорта в хранилище материала.
/// Владеет временным файлом до завершения импорта; <see cref="PdfPath"/> временный и никогда не записывается в <c>MaterialDocument.FilePath</c>.
/// Разделяет <see cref="SourceSha256"/> (исходные байты пользователя) и <see cref="PdfSha256"/> (канонические байты PDF).
/// </summary>
public sealed class PreparedMaterialPdf : IDisposable
{
    private readonly string _pdfPath;
    private readonly Action? _onDispose;
    private int _disposed;

    public PreparedMaterialPdf(
        string pdfPath,
        string versionFileName,
        string originalName,
        string sourceSha256,
        string pdfSha256,
        long pdfLength,
        int pageCount,
        bool wasConverted,
        string? converterVersion = null,
        Action? onDispose = null)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            throw new ArgumentException("Путь подготовленного PDF обязателен.", nameof(pdfPath));
        if (string.IsNullOrWhiteSpace(versionFileName) ||
            versionFileName.Contains('/') ||
            versionFileName.Contains('\\') ||
            !versionFileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
            !StoragePath.IsWindowsSegment(versionFileName))
            throw new ArgumentException("Имя версии должно быть безопасным именем файла с расширением .pdf без каталогов.", nameof(versionFileName));
        if (string.IsNullOrWhiteSpace(originalName) ||
            originalName.Contains('/') ||
            originalName.Contains('\\'))
            throw new ArgumentException("Исходное имя файла не должно содержать каталогов.", nameof(originalName));
        if (string.IsNullOrWhiteSpace(sourceSha256))
            throw new ArgumentException("SHA-256 исходного файла обязателен.", nameof(sourceSha256));
        if (string.IsNullOrWhiteSpace(pdfSha256))
            throw new ArgumentException("SHA-256 подготовленного PDF обязателен.", nameof(pdfSha256));

        string normalizedSourceSha = sourceSha256.Trim().ToUpperInvariant();
        string normalizedPdfSha = pdfSha256.Trim().ToUpperInvariant();
        if (!wasConverted && !string.Equals(normalizedSourceSha, normalizedPdfSha, StringComparison.Ordinal))
            throw new ArgumentException("Для исходного PDF без конвертации SourceSha256 и PdfSha256 должны совпадать.", nameof(pdfSha256));

        if (pdfLength is < 1 or > RecognitionLimits.MaxFileBytes)
            throw new ArgumentOutOfRangeException(nameof(pdfLength),
                $"Размер подготовленного PDF должен быть от 1 до {RecognitionLimits.MaxFileBytes} байт.");
        if (pageCount is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new ArgumentOutOfRangeException(nameof(pageCount),
                $"Количество страниц PDF должно быть от 1 до {RecognitionLimits.MaxPagesPerFile}.");

        _pdfPath = pdfPath;
        _onDispose = onDispose;
        VersionFileName = versionFileName;
        OriginalName = originalName;
        SourceSha256 = normalizedSourceSha;
        PdfSha256 = normalizedPdfSha;
        PdfLength = pdfLength;
        PageCount = pageCount;
        WasConverted = wasConverted;
        ConverterVersion = string.IsNullOrWhiteSpace(converterVersion) ? null : converterVersion.Trim();
    }

    /// <summary>Временный путь к подготовленному PDF. Доступен только до вызова <see cref="Dispose"/>.</summary>
    public string PdfPath
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _pdfPath;
        }
    }

    public string VersionFileName { get; }
    public string OriginalName { get; }
    public string SourceSha256 { get; }
    public string PdfSha256 { get; }
    public long PdfLength { get; }
    public int PageCount { get; }
    public bool WasConverted { get; }
    public string? ConverterVersion { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _onDispose?.Invoke();
    }
}

/// <summary>Результат подготовки одного исходного файла (успешный PDF либо типизированный отказ).</summary>
public sealed class MaterialPdfPreparationResult : IDisposable
{
    private MaterialPdfPreparationResult(
        PreparedMaterialPdf? prepared,
        string originalName,
        MaterialPdfPreparationFailureKind failureKind,
        string? failureMessage,
        string? sourceSha256)
    {
        Prepared = prepared;
        OriginalName = originalName;
        FailureKind = failureKind;
        FailureMessage = failureMessage;
        SourceSha256 = sourceSha256;
    }

    public PreparedMaterialPdf? Prepared { get; }
    public string OriginalName { get; }
    public MaterialPdfPreparationFailureKind FailureKind { get; }
    public string? FailureMessage { get; }
    public string? SourceSha256 { get; }
    public bool IsSuccess => Prepared is not null && FailureKind == MaterialPdfPreparationFailureKind.None;

    public static MaterialPdfPreparationResult Succeeded(PreparedMaterialPdf prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return new(prepared, prepared.OriginalName, MaterialPdfPreparationFailureKind.None, failureMessage: null, prepared.SourceSha256);
    }

    public static MaterialPdfPreparationResult Failed(
        string sourcePathOrName,
        MaterialPdfPreparationFailureKind kind,
        string message,
        string? sourceSha256 = null)
    {
        if (kind == MaterialPdfPreparationFailureKind.None)
            throw new ArgumentException("Для неуспешного результата требуется код отказа.", nameof(kind));
        if (string.IsNullOrWhiteSpace(message))
            throw new ArgumentException("Требуется безопасное описание причины отказа.", nameof(message));

        return new(
            prepared: null,
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(sourcePathOrName),
            kind,
            message.Trim(),
            string.IsNullOrWhiteSpace(sourceSha256) ? null : sourceSha256.Trim().ToUpperInvariant());
    }

    public void Dispose() => Prepared?.Dispose();
}

/// <summary>Порт подготовки и нормализации вложений материалов в канонический PDF (реализуется в DocSet.Documents/Pdf).</summary>
public interface IMaterialPdfPreparer
{
    Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default);
}
