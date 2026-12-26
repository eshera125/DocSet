using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace DocSet.Documents.Pdf;

/// <summary>Результат необязательного резервного валидатора PDF (например, при сверке совместимости с PDFium на Windows).</summary>
public sealed record MaterialPdfFallbackValidation(
    bool IsValid,
    int PageCount = 0,
    bool IsPasswordProtected = false,
    string? SafeError = null);

/// <summary>
/// Адаптер <see cref="IMaterialPdfPreparer"/> в <c>net10.0</c> поверх PdfPig (для входных PDF без пересборки)
/// и существующего локального Python worker <c>pdf_batch.py</c> (Pillow 13.0.0 + pypdf 6.21.4) для JPEG/PNG.
/// Не использует LibreOffice, WIC, PDFium, Tesseract, сеть и не зависит от WPF/SQLite/Infrastructure.
/// </summary>
public sealed class LocalMaterialPdfPreparer : IMaterialPdfPreparer
{
    public const long MaxImagePixels = 64_000_000;
    public const string ConverterVersion = "material-image-v1;pypdf=6.21.4;pillow=13.0.0";
    public static readonly TimeSpan DefaultConversionTimeout = TimeSpan.FromMinutes(2);

    private const string PrepDirectoryPrefix = "prep-";
    private const string OwnerMarkerFileName = ".docset-prep-owner.json";
    private const string OwnerMarkerValue = "DocSet.MaterialPdf.PrepV1";
    private const double PageSizeTolerancePt = 0.01;
    private const double MinPagePt = 1.0;
    private const double MaxPagePt = 14400.0;
    private const int CopyBufferSize = 81_920;

    private static readonly long CurrentProcessStartUtcTicks = ReadCurrentProcessStartUtcTicks();
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly Func<CancellationToken, PdfRuntimeResolution> _runtimeResolver;
    private readonly string _tempRoot;
    private readonly TimeSpan _conversionTimeout;
    private readonly long _maxFileBytes;
    private readonly long _maxOutputBytes;
    private readonly int _maxPages;
    private readonly long _maxImagePixels;
    private readonly Func<string, CancellationToken, MaterialPdfFallbackValidation>? _pdfFallbackValidator;

    private readonly SemaphoreSlim _workerGate = new(1, 1);
    private bool _workerChecked;
    private LocalPdfBatchEngine? _pythonEngine;
    private string? _workerVersion;
    private string? _workerUnavailableReason;
    private int _orphanCleanupAttempted;

    public LocalMaterialPdfPreparer(
        Func<CancellationToken, PdfRuntimeResolution>? runtimeResolver = null,
        string? tempRoot = null,
        TimeSpan? conversionTimeout = null,
        long maxFileBytes = RecognitionLimits.MaxFileBytes,
        long maxOutputBytes = RecognitionLimits.MaxFileBytes,
        int maxPages = RecognitionLimits.MaxPagesPerFile,
        long maxImagePixels = MaxImagePixels,
        Func<string, CancellationToken, MaterialPdfFallbackValidation>? pdfFallbackValidator = null)
    {
        if (maxFileBytes is < 1 or > RecognitionLimits.MaxFileBytes)
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes),
                $"Предел размера входного файла должен быть от 1 до {RecognitionLimits.MaxFileBytes} байт.");
        if (maxOutputBytes is < 1 or > RecognitionLimits.MaxFileBytes)
            throw new ArgumentOutOfRangeException(nameof(maxOutputBytes),
                $"Предел размера выходного PDF должен быть от 1 до {RecognitionLimits.MaxFileBytes} байт.");
        if (maxPages is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new ArgumentOutOfRangeException(nameof(maxPages),
                $"Предел числа страниц должен быть от 1 до {RecognitionLimits.MaxPagesPerFile}.");
        if (maxImagePixels is < 1 or > MaxImagePixels)
            throw new ArgumentOutOfRangeException(nameof(maxImagePixels),
                $"Предел пикселей должен быть от 1 до {MaxImagePixels}.");

        TimeSpan effectiveTimeout = conversionTimeout ?? DefaultConversionTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(conversionTimeout), "Тайм-аут конвертации должен быть положительным.");

        _runtimeResolver = runtimeResolver ??
            (ct => LocalPdfBatchEngine.ResolvePythonOnlyFromEnvironment(probeSystemPython: true, cancellationToken: ct));
        _tempRoot = string.IsNullOrWhiteSpace(tempRoot)
            ? Path.Combine(Path.GetTempPath(), "DocSet.MaterialPdf")
            : Path.GetFullPath(tempRoot);
        _conversionTimeout = effectiveTimeout;
        _maxFileBytes = maxFileBytes;
        _maxOutputBytes = maxOutputBytes;
        _maxPages = maxPages;
        _maxImagePixels = maxImagePixels;
        _pdfFallbackValidator = pdfFallbackValidator;
    }

    public LocalMaterialPdfPreparer(
        PdfRuntimeResolution resolution,
        string? tempRoot = null,
        TimeSpan? conversionTimeout = null,
        long maxFileBytes = RecognitionLimits.MaxFileBytes,
        long maxOutputBytes = RecognitionLimits.MaxFileBytes,
        int maxPages = RecognitionLimits.MaxPagesPerFile,
        long maxImagePixels = MaxImagePixels,
        Func<string, CancellationToken, MaterialPdfFallbackValidation>? pdfFallbackValidator = null)
        : this(
            _ => resolution ?? throw new ArgumentNullException(nameof(resolution)),
            tempRoot,
            conversionTimeout,
            maxFileBytes,
            maxOutputBytes,
            maxPages,
            maxImagePixels,
            pdfFallbackValidator)
    { }

    public static LocalMaterialPdfPreparer FromEnvironment(string? tempRoot = null) =>
        new(runtimeResolver: null, tempRoot: tempRoot);

    /// <summary>Тестовый хук для детерминированного воспроизведения подмены исходного файла после снятия снимка.</summary>
    internal Action<string>? OnAfterSnapshotBeforeValidation { get; init; }

    /// <summary>Позволяет воспроизвести подмену между открытием родительского каталога и файла.</summary>
    internal Action? OnBeforeLinuxFileOpen { get; init; }

    /// <summary>Тестовый хук для детерминированного воспроизведения сбоя записи маркера владельца временного каталога.</summary>
    internal Action<Stream, string>? OwnerMarkerWriterOverride { get; init; }

    /// <summary>Лениво разрешает Python-окружение и выполняет probe без проверки LibreOffice.</summary>
    public async Task<string> CheckWorkerAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        var (engine, version, unavailableReason) = await EnsurePythonWorkerAsync(cancellationToken).ConfigureAwait(false);
        if (engine is null || string.IsNullOrWhiteSpace(version))
            throw new IOException(unavailableReason ?? "Конвертер изображений (Python + pypdf + Pillow) недоступен.");
        return version;
    }

    public async Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return MaterialPdfPreparationResult.Failed(
                "document",
                MaterialPdfPreparationFailureKind.SourceNotFound,
                "Путь к исходному файлу не задан.");
        }

        string originalName = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(sourcePath);
        if (cancellationToken.IsCancellationRequested)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.Cancelled,
                "Подготовка файла отменена.");
        }

        if (sourcePath.Contains('\0'))
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath,
                "Небезопасный путь к исходному файлу.");
        }

        if (!MaterialAttachmentSourceExtensions.IsSupported(originalName))
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.UnsupportedFormat,
                "Поддерживаются только файлы PDF, JPG, JPEG и PNG.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(sourcePath);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath,
                "Некорректный путь к исходному файлу.");
        }

        string versionFileName = MaterialAttachmentSourceExtensions.NormalizePdfVersionName(originalName);
        bool isPdf = MaterialAttachmentSourceExtensions.IsPdf(originalName);
        bool isPng = originalName.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

        if (Interlocked.Exchange(ref _orphanCleanupAttempted, 1) == 0)
            TryCleanupOrphanedTempDirectoriesSafe();

        string? prepDir = null;
        bool ownershipTransferred = false;
        string? sourceSha256 = null;

        try
        {
            MaterialSourceMetadata initialMetadata;
            long snapshotLength;
            string snapshotPath;

            using (var opened = OpenSourceOrFail(fullPath, originalName, out var openFailure))
            {
                if (openFailure is not null || opened is null)
                    return openFailure!;

                initialMetadata = opened.Metadata;
                if (initialMetadata.Length <= 0)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.EmptyFile,
                        "Файл пуст (0 байт).");
                }

                if (initialMetadata.Length > _maxFileBytes)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.FileTooLarge,
                        $"Размер файла превышает допустимый предел {_maxFileBytes} байт.");
                }

                prepDir = CreateIsolatedPrepDirectory();
                string snapshotFileName = isPdf ? "source.pdf" : isPng ? "source.png" : "source.jpg";
                snapshotPath = Path.Combine(prepDir, snapshotFileName);

                var copyOutcome = await CopySnapshotAndHashAsync(
                    opened.Stream,
                    snapshotPath,
                    initialMetadata.Length,
                    cancellationToken).ConfigureAwait(false);

                if (copyOutcome.FailureKind != MaterialPdfPreparationFailureKind.None)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        copyOutcome.FailureKind,
                        copyOutcome.FailureMessage!);
                }

                snapshotLength = copyOutcome.BytesCopied;
                sourceSha256 = copyOutcome.Sha256!;
            }

            // Тестовый хук для проверки обнаружения подмены исходника после снятия снимка.
            OnAfterSnapshotBeforeValidation?.Invoke(fullPath);

            var afterSnapshotCheck = await VerifySourceUnchangedAsync(
                fullPath,
                originalName,
                initialMetadata,
                snapshotLength,
                sourceSha256,
                cancellationToken).ConfigureAwait(false);
            if (afterSnapshotCheck is not null)
                return afterSnapshotCheck;

            if (isPdf)
            {
                if (!HasPdfSignature(snapshotPath))
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.InvalidPdf,
                        "Содержимое файла не соответствует формату PDF.",
                        sourceSha256);
                }

                var pdfValidation = ValidatePdfSnapshot(snapshotPath, cancellationToken);
                if (pdfValidation.FailureKind != MaterialPdfPreparationFailureKind.None)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        pdfValidation.FailureKind,
                        pdfValidation.FailureMessage!,
                        sourceSha256);
                }

                var finalCheck = await VerifySourceUnchangedAsync(
                    fullPath,
                    originalName,
                    initialMetadata,
                    snapshotLength,
                    sourceSha256,
                    cancellationToken).ConfigureAwait(false);
                if (finalCheck is not null)
                    return finalCheck;

                string ownedPrepDir = prepDir;
                var prepared = new PreparedMaterialPdf(
                    pdfPath: snapshotPath,
                    versionFileName: versionFileName,
                    originalName: originalName,
                    sourceSha256: sourceSha256,
                    pdfSha256: sourceSha256,
                    pdfLength: snapshotLength,
                    pageCount: pdfValidation.PageCount,
                    wasConverted: false,
                    converterVersion: null,
                    onDispose: () => SafeDeletePrepDirectory(ownedPrepDir));

                ownershipTransferred = true;
                return MaterialPdfPreparationResult.Succeeded(prepared);
            }
            else
            {
                if (!HasExpectedImageSignature(snapshotPath, isPng))
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.InvalidImage,
                        isPng
                            ? "Содержимое файла не соответствует формату PNG."
                            : "Содержимое файла не соответствует формату JPEG.",
                        sourceSha256);
                }

                var (engine, _, unavailableReason) = await EnsurePythonWorkerAsync(cancellationToken).ConfigureAwait(false);
                if (engine is null)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.ConverterUnavailable,
                        unavailableReason ?? "Конвертер изображений (Python + pypdf + Pillow) недоступен.",
                        sourceSha256);
                }

                string outputPdfPath = Path.Combine(prepDir, "prepared.pdf");
                string expectedFormat = isPng ? "PNG" : "JPEG";

                LocalPdfBatchEngine.MaterialImageWorkerResult workerResult;
                try
                {
                    workerResult = await engine.ConvertMaterialImageAsync(
                        snapshotPath,
                        outputPdfPath,
                        expectedFormat,
                        _maxImagePixels,
                        _maxOutputBytes,
                        _conversionTimeout,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.Cancelled,
                        "Подготовка изображения отменена.",
                        sourceSha256);
                }
                catch (LocalPdfBatchEngine.WorkerProcessTimeoutException)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.ConverterTimeout,
                        "Превышено время ожидания конвертации изображения в PDF.",
                        sourceSha256);
                }
                catch (LocalPdfBatchEngine.MaterialImageWorkerException ex)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MapWorkerErrorCode(ex.Code),
                        ex.Message,
                        sourceSha256);
                }
                catch (IOException)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.ConverterFailed,
                        "Ошибка выполнения модуля конвертации изображения в PDF.",
                        sourceSha256);
                }

                // Независимая проверка результата конвертации в net10.0.
                if (MaterialSourceOpener.IsSingleEntryLink(outputPdfPath) || !File.Exists(outputPdfPath))
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.ConverterFailed,
                        "Модуль конвертации не сформировал безопасный выходной PDF.",
                        sourceSha256);
                }

                SetRestrictiveFilePermissions(outputPdfPath);

                var (outputOk, outputLength, pdfSha256, outputFailureKind, outputFailureMessage) =
                    await VerifyConvertedPdfAsync(outputPdfPath, workerResult, cancellationToken).ConfigureAwait(false);
                if (!outputOk)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        outputFailureKind,
                        outputFailureMessage!,
                        sourceSha256);
                }

                // Удаляем промежуточную копию изображения, оставляя во временном каталоге только готовый PDF.
                TryDeleteFileQuietly(snapshotPath);

                var finalCheck = await VerifySourceUnchangedAsync(
                    fullPath,
                    originalName,
                    initialMetadata,
                    snapshotLength,
                    sourceSha256,
                    cancellationToken).ConfigureAwait(false);
                if (finalCheck is not null)
                    return finalCheck;

                string ownedPrepDir = prepDir;
                var prepared = new PreparedMaterialPdf(
                    pdfPath: outputPdfPath,
                    versionFileName: versionFileName,
                    originalName: originalName,
                    sourceSha256: sourceSha256,
                    pdfSha256: pdfSha256!,
                    pdfLength: outputLength,
                    pageCount: 1,
                    wasConverted: true,
                    converterVersion: string.IsNullOrWhiteSpace(workerResult.ConverterVersion)
                        ? ConverterVersion
                        : workerResult.ConverterVersion,
                    onDispose: () => SafeDeletePrepDirectory(ownedPrepDir));

                ownershipTransferred = true;
                return MaterialPdfPreparationResult.Succeeded(prepared);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.Cancelled,
                "Подготовка файла отменена.",
                sourceSha256);
        }
        catch (MaterialUnsafePathException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath,
                "Небезопасный путь или файловая ссылка.",
                sourceSha256);
        }
        catch (MaterialSourceChangedException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                "Исходный файл изменился во время подготовки.",
                sourceSha256);
        }
        catch (IOException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceUnreadable,
                "Ошибка ввода-вывода при подготовке файла (проверьте доступность и свободное место на диске).",
                sourceSha256);
        }
        catch (UnauthorizedAccessException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceUnreadable,
                "Нет прав доступа для подготовки файла.",
                sourceSha256);
        }
        finally
        {
            if (!ownershipTransferred && prepDir is not null)
                SafeDeletePrepDirectory(prepDir);
        }
    }

    /// <summary>
    /// Безопасно удаляет подтверждённые бесхозные временные каталоги подготовки (<c>prep-*</c>)
    /// в пределах <c>_tempRoot</c> после аварийного завершения процесса. Не трогает чужие каталоги,
    /// <c>.operations</c>, активные процессы и файловые ссылки.
    /// </summary>
    public int CleanupOrphanedTempDirectories()
    {
        if (!Directory.Exists(_tempRoot) || MaterialSourceOpener.HasAnyLink(_tempRoot))
            return 0;

        int removed = 0;
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(_tempRoot, PrepDirectoryPrefix + "*", SearchOption.TopDirectoryOnly).ToArray();
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }

        foreach (string dir in directories)
        {
            if (!IsDirectChildOf(dir, _tempRoot) || MaterialSourceOpener.IsSingleEntryLink(dir))
                continue;

            var marker = TryReadOwnerMarker(dir);
            if (marker is null)
                continue;

            if (IsOwningProcessAlive(marker.Pid, marker.ProcessStartUtcTicks))
                continue;

            if (SafeDeletePrepDirectory(dir))
                removed++;
        }

        return removed;
    }

    private void TryCleanupOrphanedTempDirectoriesSafe()
    {
        try { CleanupOrphanedTempDirectories(); }
        catch (Exception ex) when (!IsCriticalException(ex)) { }
    }

    private async Task<(LocalPdfBatchEngine? Engine, string? Version, string? UnavailableReason)> EnsurePythonWorkerAsync(
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _workerChecked))
            return (_pythonEngine, _workerVersion, _workerUnavailableReason);

        await _workerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _workerChecked))
                return (_pythonEngine, _workerVersion, _workerUnavailableReason);

            PdfRuntimeResolution resolution;
            try
            {
                resolution = _runtimeResolver(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!IsCriticalException(ex))
            {
                _workerUnavailableReason = "Не удалось определить окружение Python для конвертации изображений в PDF.";
                Volatile.Write(ref _workerChecked, true);
                return (null, null, _workerUnavailableReason);
            }

            var engine = new LocalPdfBatchEngine(resolution);
            try
            {
                string version = await engine.CheckPythonAvailabilityAsync(cancellationToken).ConfigureAwait(false);
                _pythonEngine = engine;
                _workerVersion = version;
                _workerUnavailableReason = null;
                Volatile.Write(ref _workerChecked, true);
                return (_pythonEngine, _workerVersion, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!IsCriticalException(ex))
            {
                _pythonEngine = null;
                _workerVersion = null;
                _workerUnavailableReason = resolution.Python.Source == PdfComponentSource.ExplicitPath
                    ? "Конвертер изображений (Python с pypdf 6.21.4 и Pillow 13.0.0) недоступен по настройке DOCSET_PDF_PYTHON."
                    : "Конвертер изображений (Python с pypdf 6.21.4 и Pillow 13.0.0) недоступен. Исходные PDF можно прикреплять без конвертера.";
                Volatile.Write(ref _workerChecked, true);
                return (null, null, _workerUnavailableReason);
            }
        }
        finally
        {
            _workerGate.Release();
        }
    }

    private OpenedMaterialSource? OpenSourceOrFail(
        string fullPath,
        string originalName,
        out MaterialPdfPreparationResult? failure)
    {
        try
        {
            failure = null;
            return MaterialSourceOpener.Open(fullPath, OnBeforeLinuxFileOpen);
        }
        catch (MaterialUnsafePathException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath,
                "Исходный путь является файловой ссылкой или небезопасным объектом.");
            return null;
        }
        catch (MaterialSourceChangedException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                "Исходный файл изменился при открытии.");
            return null;
        }
        catch (FileNotFoundException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceNotFound,
                "Исходный файл не найден.");
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceNotFound,
                "Каталог исходного файла не найден.");
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceUnreadable,
                "Нет прав чтения исходного файла.");
            return null;
        }
        catch (IOException)
        {
            failure = MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceUnreadable,
                "Не удалось открыть исходный файл для чтения.");
            return null;
        }
    }

    private static async Task<MaterialPdfPreparationResult?> VerifySourceUnchangedAsync(
        string fullPath,
        string originalName,
        MaterialSourceMetadata initial,
        long copiedBytes,
        string sourceSha256,
        CancellationToken cancellationToken)
    {
        try
        {
            using var current = MaterialSourceOpener.Open(fullPath);
            bool sameIdentity = string.Equals(initial.FileIdentity, current.Metadata.FileIdentity, StringComparison.Ordinal);
            if (!sameIdentity ||
                current.Metadata.Length != copiedBytes ||
                current.Metadata.LastWriteUtc != initial.LastWriteUtc)
            {
                return MaterialPdfPreparationResult.Failed(
                    originalName,
                    MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                    "Исходный файл был изменён или подменён во время подготовки.",
                    sourceSha256);
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[CopyBufferSize];
            long totalRead = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int maxChunk = (int)Math.Min(buffer.Length, (copiedBytes - totalRead) + 1);
                int read = await current.Stream.ReadAsync(buffer.AsMemory(0, maxChunk), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > copiedBytes)
                {
                    return MaterialPdfPreparationResult.Failed(
                        originalName,
                        MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                        "Исходный файл был изменён или подменён во время подготовки.",
                        sourceSha256);
                }

                hash.AppendData(buffer, 0, read);
            }

            if (totalRead != copiedBytes || current.Stream.Length != copiedBytes)
            {
                return MaterialPdfPreparationResult.Failed(
                    originalName,
                    MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                    "Исходный файл был изменён или подменён во время подготовки.",
                    sourceSha256);
            }

            string currentSha = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(currentSha, sourceSha256, StringComparison.Ordinal))
            {
                return MaterialPdfPreparationResult.Failed(
                    originalName,
                    MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                    "Исходный файл был изменён или подменён во время подготовки.",
                    sourceSha256);
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (MaterialUnsafePathException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath,
                "Исходный путь был заменён файловой ссылкой во время подготовки.",
                sourceSha256);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return MaterialPdfPreparationResult.Failed(
                originalName,
                MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                "Исходный файл стал недоступен или изменился во время подготовки.",
                sourceSha256);
        }
    }

    private async Task<SnapshotCopyOutcome> CopySnapshotAndHashAsync(
        FileStream sourceStream,
        string snapshotPath,
        long declaredLength,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var destination = new FileStream(
            snapshotPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            FileOptions.SequentialScan);

        SetRestrictiveFilePermissions(snapshotPath);

        byte[] buffer = new byte[CopyBufferSize];
        long totalRead = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int maxChunk = (int)Math.Min(buffer.Length, (_maxFileBytes - totalRead) + 1);
            int read = await sourceStream.ReadAsync(buffer.AsMemory(0, maxChunk), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > _maxFileBytes)
            {
                return new SnapshotCopyOutcome(
                    0,
                    null,
                    MaterialPdfPreparationFailureKind.FileTooLarge,
                    $"Фактический размер файла превышает допустимый предел {_maxFileBytes} байт.");
            }

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (totalRead == 0)
        {
            return new SnapshotCopyOutcome(
                0,
                null,
                MaterialPdfPreparationFailureKind.EmptyFile,
                "Файл пуст (0 байт).");
        }

        if (totalRead != declaredLength || sourceStream.Length != declaredLength)
        {
            return new SnapshotCopyOutcome(
                0,
                null,
                MaterialPdfPreparationFailureKind.SourceChangedDuringRead,
                "Размер исходного файла изменился во время чтения.");
        }

        string sha = Convert.ToHexString(hash.GetHashAndReset());
        return new SnapshotCopyOutcome(totalRead, sha, MaterialPdfPreparationFailureKind.None, null);
    }

    private PdfValidationOutcome ValidatePdfSnapshot(string snapshotPath, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = PdfDocument.Open(stream);
            int pageCount = document.NumberOfPages;
            if (pageCount < 1)
            {
                return new PdfValidationOutcome(
                    0,
                    MaterialPdfPreparationFailureKind.InvalidPdf,
                    "PDF не содержит страниц.");
            }

            if (pageCount > _maxPages)
            {
                return new PdfValidationOutcome(
                    0,
                    MaterialPdfPreparationFailureKind.TooManyPages,
                    $"В PDF слишком много страниц ({pageCount}; допускается от 1 до {_maxPages}).");
            }

            for (int pageNumber = 1; pageNumber <= pageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(pageNumber);
                if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) || page.Width <= 0 || page.Height <= 0)
                {
                    return new PdfValidationOutcome(
                        0,
                        MaterialPdfPreparationFailureKind.InvalidPdf,
                        $"Некорректные размеры страницы {pageNumber} в PDF.");
                }
            }

            return new PdfValidationOutcome(pageCount, MaterialPdfPreparationFailureKind.None, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PdfDocumentEncryptedException)
        {
            return new PdfValidationOutcome(
                0,
                MaterialPdfPreparationFailureKind.PasswordProtectedPdf,
                "PDF защищён паролем и не может быть обработан без ввода пароля.");
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            if (_pdfFallbackValidator is not null)
            {
                var fallback = _pdfFallbackValidator(snapshotPath, cancellationToken);
                if (fallback.IsPasswordProtected)
                {
                    return new PdfValidationOutcome(
                        0,
                        MaterialPdfPreparationFailureKind.PasswordProtectedPdf,
                        fallback.SafeError ?? "PDF защищён паролем.");
                }
                if (fallback.IsValid)
                {
                    if (fallback.PageCount < 1)
                    {
                        return new PdfValidationOutcome(
                            0,
                            MaterialPdfPreparationFailureKind.InvalidPdf,
                            "PDF не содержит страниц.");
                    }
                    if (fallback.PageCount > _maxPages)
                    {
                        return new PdfValidationOutcome(
                            0,
                            MaterialPdfPreparationFailureKind.TooManyPages,
                            $"В PDF слишком много страниц ({fallback.PageCount}; допускается от 1 до {_maxPages}).");
                    }
                    return new PdfValidationOutcome(fallback.PageCount, MaterialPdfPreparationFailureKind.None, null);
                }
            }

            return new PdfValidationOutcome(
                0,
                MaterialPdfPreparationFailureKind.InvalidPdf,
                "PDF повреждён или не читается.");
        }
    }

    private async Task<(bool Ok, long OutputLength, string? PdfSha256, MaterialPdfPreparationFailureKind FailureKind, string? FailureMessage)>
        VerifyConvertedPdfAsync(
            string outputPdfPath,
            LocalPdfBatchEngine.MaterialImageWorkerResult workerResult,
            CancellationToken cancellationToken)
    {
        long outputLength = 0;
        string pdfSha256;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var stream = new FileStream(outputPdfPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan))
        {
            if (stream.Length <= 0 || stream.Length > _maxOutputBytes)
            {
                return (false, 0, null, MaterialPdfPreparationFailureKind.OutputTooLarge,
                    $"Размер сформированного PDF превышает допустимый предел {_maxOutputBytes} байт.");
            }

            byte[] buffer = new byte[CopyBufferSize];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                outputLength += read;
                if (outputLength > _maxOutputBytes)
                {
                    return (false, 0, null, MaterialPdfPreparationFailureKind.OutputTooLarge,
                        $"Размер сформированного PDF превышает допустимый предел {_maxOutputBytes} байт.");
                }
                hash.AppendData(buffer, 0, read);
            }
            pdfSha256 = Convert.ToHexString(hash.GetHashAndReset());
        }

        if (outputLength <= 0)
        {
            return (false, 0, null, MaterialPdfPreparationFailureKind.ConverterFailed,
                "Сформированный PDF пуст.");
        }

        try
        {
            using var stream = new FileStream(outputPdfPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = PdfDocument.Open(stream);
            if (document.NumberOfPages != 1)
            {
                return (false, 0, null, MaterialPdfPreparationFailureKind.ConverterFailed,
                    "Сформированный из изображения PDF должен содержать ровно одну страницу.");
            }

            var page = document.GetPage(1);
            if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) ||
                page.Width < MinPagePt || page.Width > MaxPagePt ||
                page.Height < MinPagePt || page.Height > MaxPagePt ||
                Math.Abs(page.Width - workerResult.WidthPt) > PageSizeTolerancePt ||
                Math.Abs(page.Height - workerResult.HeightPt) > PageSizeTolerancePt)
            {
                return (false, 0, null, MaterialPdfPreparationFailureKind.ConverterFailed,
                    "Размеры страницы сформированного PDF не прошли проверку геометрии.");
            }

            bool hasMatchingRaster = page.GetImages().Any(img =>
                img.WidthInSamples == workerResult.PixelWidth &&
                img.HeightInSamples == workerResult.PixelHeight);
            if (!hasMatchingRaster)
            {
                return (false, 0, null, MaterialPdfPreparationFailureKind.ConverterFailed,
                    "В сформированном PDF отсутствует ожидаемое изображение.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return (false, 0, null, MaterialPdfPreparationFailureKind.ConverterFailed,
                "Сформированный PDF не прошёл проверку читаемости.");
        }

        return (true, outputLength, pdfSha256, MaterialPdfPreparationFailureKind.None, null);
    }

    private static bool HasPdfSignature(string path)
    {
        byte[] header = new byte[1024];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int read = stream.Read(header, 0, header.Length);
        return read >= 5 && header.AsSpan(0, read).IndexOf("%PDF-"u8) >= 0;
    }

    private static bool HasExpectedImageSignature(string path, bool expectPng)
    {
        byte[] header = new byte[8];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int read = stream.Read(header, 0, header.Length);
        if (expectPng)
            return read == PngSignature.Length && header.AsSpan().SequenceEqual(PngSignature);
        return read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
    }

    private static MaterialPdfPreparationFailureKind MapWorkerErrorCode(string code) => code switch
    {
        "INVALID_FORMAT" => MaterialPdfPreparationFailureKind.InvalidImage,
        "MULTI_FRAME" => MaterialPdfPreparationFailureKind.MultiFrameImage,
        "PIXEL_LIMIT" => MaterialPdfPreparationFailureKind.ImagePixelLimitExceeded,
        "DECOMPRESSION_BOMB" => MaterialPdfPreparationFailureKind.DecompressionBomb,
        "OUTPUT_TOO_LARGE" => MaterialPdfPreparationFailureKind.OutputTooLarge,
        "INVALID_IMAGE" => MaterialPdfPreparationFailureKind.InvalidImage,
        "UNAVAILABLE" => MaterialPdfPreparationFailureKind.ConverterUnavailable,
        _ => MaterialPdfPreparationFailureKind.ConverterFailed,
    };

    private string CreateIsolatedPrepDirectory()
    {
        if (MaterialSourceOpener.HasAnyLink(_tempRoot))
            throw new MaterialUnsafePathException("Временный каталог подготовки PDF содержит файловую ссылку.");

        Directory.CreateDirectory(_tempRoot);
        SetRestrictiveDirectoryPermissions(_tempRoot);

        string prepDir = Path.Combine(_tempRoot, PrepDirectoryPrefix + Guid.NewGuid().ToString("N"));
        if (!IsDirectChildOf(prepDir, _tempRoot) || Directory.Exists(prepDir) || File.Exists(prepDir))
            throw new IOException("Не удалось выделить уникальный временный каталог подготовки PDF.");

        Directory.CreateDirectory(prepDir);
        try
        {
            SetRestrictiveDirectoryPermissions(prepDir);

            string markerPath = Path.Combine(prepDir, OwnerMarkerFileName);
            var marker = new PrepOwnerMarker(
                OwnerMarkerValue,
                Environment.ProcessId,
                CurrentProcessStartUtcTicks,
                DateTime.UtcNow.Ticks);
            WriteOwnerMarker(markerPath, marker);

            return prepDir;
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            TryCleanupPartiallyCreatedPrepDirectory(prepDir);
            throw;
        }
    }

    private void WriteOwnerMarker(string markerPath, PrepOwnerMarker marker)
    {
        using var markerStream = new FileStream(markerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        SetRestrictiveFilePermissions(markerPath);
        if (OwnerMarkerWriterOverride is not null)
        {
            OwnerMarkerWriterOverride(markerStream, markerPath);
            return;
        }

        JsonSerializer.Serialize(markerStream, marker);
        markerStream.Flush();
    }

    private void TryCleanupPartiallyCreatedPrepDirectory(string prepDir)
    {
        try
        {
            if (!IsDirectChildOf(prepDir, _tempRoot))
                return;
            if (!Directory.Exists(prepDir) || MaterialSourceOpener.IsSingleEntryLink(prepDir))
                return;

            string markerPath = Path.Combine(prepDir, OwnerMarkerFileName);
            if (IsDirectChildOf(markerPath, prepDir) &&
                File.Exists(markerPath) &&
                !MaterialSourceOpener.IsSingleEntryLink(markerPath))
            {
                File.Delete(markerPath);
            }

            Directory.Delete(prepDir, recursive: false);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            // Очистка частично созданного каталога не должна маскировать исходную ошибку записи маркера.
        }
    }

    private bool SafeDeletePrepDirectory(string prepDir)
    {
        try
        {
            if (!IsDirectChildOf(prepDir, _tempRoot))
                return false;
            if (!Directory.Exists(prepDir) || MaterialSourceOpener.IsSingleEntryLink(prepDir))
                return false;
            if (TryReadOwnerMarker(prepDir) is null)
                return false;

            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = 0,
            };

            foreach (string entry in Directory.EnumerateFileSystemEntries(prepDir, "*", options))
            {
                if (!IsDirectChildOf(entry, prepDir))
                    continue;
                if (MaterialSourceOpener.IsSingleEntryLink(entry))
                {
                    if (Directory.Exists(entry))
                        Directory.Delete(entry, recursive: false);
                    else
                        File.Delete(entry);
                    continue;
                }

                if (Directory.Exists(entry))
                    return false; // В каталоге подготовки не должно быть подкаталогов.

                File.Delete(entry);
            }

            Directory.Delete(prepDir, recursive: false);
            return true;
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return false;
        }
    }

    private static PrepOwnerMarker? TryReadOwnerMarker(string prepDir)
    {
        string markerPath = Path.Combine(prepDir, OwnerMarkerFileName);
        if (!File.Exists(markerPath) || MaterialSourceOpener.IsSingleEntryLink(markerPath))
            return null;
        try
        {
            using var stream = new FileStream(markerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var marker = JsonSerializer.Deserialize<PrepOwnerMarker>(stream);
            if (marker is null || !string.Equals(marker.Marker, OwnerMarkerValue, StringComparison.Ordinal) || marker.Pid <= 0)
                return null;
            return marker;
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            return null;
        }
    }

    private static bool IsOwningProcessAlive(int pid, long expectedStartUtcTicks)
    {
        long toleranceTicks = TimeSpan.FromSeconds(5).Ticks;
        if (pid == Environment.ProcessId)
            return Math.Abs(CurrentProcessStartUtcTicks - expectedStartUtcTicks) <= toleranceTicks;

        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
                return false;
            long actualTicks = process.StartTime.ToUniversalTime().Ticks;
            return Math.Abs(actualTicks - expectedStartUtcTicks) <= toleranceTicks;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // Нет прав для чтения чужого процесса — консервативно считаем процесс активным.
            return true;
        }
    }

    private static bool IsDirectChildOf(string path, string expectedParent)
    {
        try
        {
            string fullChild = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            string fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedParent));
            string? actualParent = Path.GetDirectoryName(fullChild);
            if (actualParent is null)
                return false;
            actualParent = Path.TrimEndingDirectorySeparator(actualParent);
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(actualParent, fullParent, comparison);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void SetRestrictiveDirectoryPermissions(string directoryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(
                    directoryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void SetRestrictiveFilePermissions(string filePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path) && !MaterialSourceOpener.IsSingleEntryLink(path))
                File.Delete(path);
        }
        catch (Exception ex) when (!IsCriticalException(ex)) { }
    }

    private static long ReadCurrentProcessStartUtcTicks()
    {
        try { return Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks; }
        catch (Exception) { return DateTime.UtcNow.Ticks; }
    }

    private static bool IsCriticalException(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or AccessViolationException;

    private sealed record PrepOwnerMarker(string Marker, int Pid, long ProcessStartUtcTicks, long CreatedUtcTicks);

    private sealed record SnapshotCopyOutcome(
        long BytesCopied,
        string? Sha256,
        MaterialPdfPreparationFailureKind FailureKind,
        string? FailureMessage);

    private sealed record PdfValidationOutcome(
        int PageCount,
        MaterialPdfPreparationFailureKind FailureKind,
        string? FailureMessage);
}
