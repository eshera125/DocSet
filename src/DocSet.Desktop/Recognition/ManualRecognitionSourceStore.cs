using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.Recognition;

internal sealed record PreparedManualSource(
    string OriginalSourcePath,
    string WorkingPdfPath,
    string SourceSha256,
    string PdfSha256,
    string VersionFileName,
    bool WasConverted,
    bool ReusedExistingCopy);

internal sealed record ManualSourceCleanupResult(int Removed, int Kept, int Failed);

internal enum ManualWorkingSourceStatus { NotManagedCopy, Verified, Invalid }

internal sealed record ManualWorkingSourceVerification(
    ManualWorkingSourceStatus Status,
    PreparedManualSource? Source = null,
    string? ErrorMessage = null);

/// <summary>
/// Устойчивое локальное хранилище подготовленных PDF-копий для ручного распознавания внешних файлов
/// (привязка к полному пути, объекту, материалу и SHA-256 исходника без автопубликации в карточку).
/// </summary>
internal sealed class ManualRecognitionSourceStore(string recognitionDirectory)
{
    private const int CurrentFormatVersion = 1;
    private const string MetadataFileName = "meta.json";

    private sealed record ManualSourceMetadata(
        int FormatVersion,
        Guid ObjectId,
        Guid? MaterialId,
        string SourcePath,
        string SourceSha256,
        string PdfSha256,
        string VersionFileName,
        string? ConverterVersion,
        DateTimeOffset CreatedAt,
        bool? WasConverted = null);

    public string RootDirectory => Path.Combine(recognitionDirectory, "manual-sources");

    public async Task<PreparedManualSource> PrepareAsync(
        string sourcePath,
        Guid objectId,
        Guid? materialId,
        IMaterialPdfPreparer preparer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparer);
        if (objectId == Guid.Empty)
            throw new ArgumentException("Идентификатор объекта обязателен.", nameof(objectId));
        if (string.IsNullOrWhiteSpace(sourcePath) || sourcePath.Contains('\0'))
            throw new InvalidDataException("Укажите корректный путь к исходному файлу.");
        if (!MaterialAttachmentSourceExtensions.IsSupported(sourcePath))
            throw new InvalidDataException("Поддерживаются только файлы PDF, JPG, JPEG и PNG.");

        string fullSourcePath = Path.GetFullPath(sourcePath);
        bool isPdf = MaterialAttachmentSourceExtensions.IsPdf(fullSourcePath);
        string sourceSha256 = await HashExternalSourceAsync(fullSourcePath, cancellationToken).ConfigureAwait(false);
        string slotKey = ComputeSlotKey(objectId, materialId, fullSourcePath, sourceSha256);
        string slotDirectory = Path.Combine(RootDirectory, slotKey);
        string slotLockPath = Path.Combine(RootDirectory, slotKey + ".lock");

        EnsureDirectorySafe(recognitionDirectory);
        EnsureDirectorySafe(RootDirectory);

        using (var gate = RecognitionStorageLock.Acquire(slotLockPath))
        {
            var existing = await TryLoadVerifiedSlotAsync(
                slotDirectory, objectId, materialId, fullSourcePath, sourceSha256, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
                return existing;
        }

        using var prepResult = await preparer.PrepareAsync(fullSourcePath, cancellationToken).ConfigureAwait(false);
        if (!prepResult.IsSuccess || prepResult.Prepared is not { } prepared)
            throw new InvalidDataException(prepResult.FailureMessage ??
                (isPdf ? "Не удалось проверить PDF-документ." : "Не удалось подготовить PDF из изображения."));
        if (!string.Equals(prepared.SourceSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Исходный файл изменился во время подготовки PDF.");
        if (isPdf && !string.Equals(prepared.PdfSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма PDF-документа не совпадает с исходным файлом.");
        if (!StoragePath.IsWindowsSegment(prepared.VersionFileName) ||
            !MaterialAttachmentSourceExtensions.IsPdf(prepared.VersionFileName))
            throw new InvalidDataException("Некорректное имя подготовленного PDF.");

        using (var gate = RecognitionStorageLock.Acquire(slotLockPath))
        {
            EnsureDirectorySafe(RootDirectory);
            EnsureDirectorySafe(slotDirectory);

            var existing = await TryLoadVerifiedSlotAsync(
                slotDirectory, objectId, materialId, fullSourcePath, sourceSha256, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
                return existing;

            string workingPdfPath = Path.Combine(slotDirectory, prepared.VersionFileName);
            EnsureNotReparsePoint(workingPdfPath);

            string tempPdfPath = workingPdfPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await CopyFileAsync(prepared.PdfPath, tempPdfPath, cancellationToken).ConfigureAwait(false);
                string copiedSha = await HashFileAsync(tempPdfPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(copiedSha, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма рабочей копии PDF не совпадает.");
                ReplaceAtomically(tempPdfPath, workingPdfPath);
            }
            finally
            {
                TryDeleteFile(tempPdfPath);
            }

            var meta = new ManualSourceMetadata(
                CurrentFormatVersion,
                objectId,
                materialId,
                fullSourcePath,
                sourceSha256,
                prepared.PdfSha256,
                prepared.VersionFileName,
                prepared.ConverterVersion,
                DateTimeOffset.UtcNow,
                prepared.WasConverted);
            WriteAtomicJson(Path.Combine(slotDirectory, MetadataFileName), meta);

            return new PreparedManualSource(
                fullSourcePath,
                workingPdfPath,
                sourceSha256,
                prepared.PdfSha256,
                prepared.VersionFileName,
                WasConverted: prepared.WasConverted,
                ReusedExistingCopy: false);
        }
    }

    public async Task<bool> VerifySourceUnchangedAsync(PreparedManualSource prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        try
        {
            string actualSourceSha = await HashExternalSourceAsync(prepared.OriginalSourcePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualSourceSha, prepared.SourceSha256, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!prepared.WasConverted &&
                !string.Equals(actualSourceSha, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!File.Exists(prepared.WorkingPdfPath) || IsReparsePoint(prepared.WorkingPdfPath))
                return false;

            string actualPdfSha = await HashFileAsync(prepared.WorkingPdfPath, cancellationToken).ConfigureAwait(false);
            return string.Equals(actualPdfSha, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// Восстанавливает связь рабочей копии PDF внутри <see cref="RootDirectory"/> с исходным файлом через <c>meta.json</c>
    /// и сверяет SHA-256 как рабочей копии PDF, так и исходного файла перед применением в Review.
    /// </summary>
    public async Task<ManualWorkingSourceVerification> VerifyWorkingPdfForApplyAsync(
        string workingPdfPath,
        string expectedPdfSha256,
        Guid objectId,
        Guid? targetMaterialId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workingPdfPath) || workingPdfPath.Contains('\0'))
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.NotManagedCopy);

        string fullRoot = Path.GetFullPath(RootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullPdf = Path.GetFullPath(workingPdfPath);
        string rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        if (!fullPdf.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.NotManagedCopy);

        if (IsReparsePoint(RootDirectory) || IsReparsePoint(fullPdf))
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Рабочая копия PDF недопустима (файловая ссылка).");

        string? slotDirectory = Path.GetDirectoryName(fullPdf);
        string? slotParent = slotDirectory is null ? null : Path.GetDirectoryName(slotDirectory);
        if (string.IsNullOrWhiteSpace(slotDirectory) ||
            !string.Equals(slotParent, fullRoot, StringComparison.OrdinalIgnoreCase) ||
            IsReparsePoint(slotDirectory))
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Недопустимое расположение подготовленного PDF.");
        }

        string metaPath = Path.Combine(slotDirectory, MetadataFileName);
        var meta = TryReadMetadata(metaPath);
        if (meta is null ||
            meta.FormatVersion != CurrentFormatVersion ||
            meta.ObjectId != objectId ||
            (meta.MaterialId is { } metaMaterialId && targetMaterialId is { } selectedMatId && metaMaterialId != selectedMatId) ||
            string.IsNullOrWhiteSpace(meta.SourcePath) ||
            meta.SourcePath.Contains('\0') ||
            string.IsNullOrWhiteSpace(meta.SourceSha256) ||
            string.IsNullOrWhiteSpace(meta.PdfSha256) ||
            !StoragePath.IsWindowsSegment(meta.VersionFileName) ||
            !MaterialAttachmentSourceExtensions.IsPdf(meta.VersionFileName))
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Не удалось подтвердить метаданные подготовленного оригинала.");
        }

        string fullOriginalPath = Path.GetFullPath(meta.SourcePath);
        string expectedSlotKey = ComputeSlotKey(meta.ObjectId, meta.MaterialId, fullOriginalPath, meta.SourceSha256);
        string actualSlotKey = Path.GetFileName(slotDirectory);
        if (!string.Equals(actualSlotKey, expectedSlotKey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(fullPdf), meta.VersionFileName, StringComparison.OrdinalIgnoreCase))
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Метаданные подготовленного PDF не совпадают с рабочим файлом.");
        }

        if (!string.Equals(meta.PdfSha256, expectedPdfSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Подготовленный PDF не соответствует сохранённому результату распознавания.");
        }

        bool wasConverted = meta.WasConverted ?? !MaterialAttachmentSourceExtensions.IsPdf(fullOriginalPath);
        var prepared = new PreparedManualSource(
            fullOriginalPath,
            fullPdf,
            meta.SourceSha256,
            meta.PdfSha256,
            meta.VersionFileName,
            WasConverted: wasConverted,
            ReusedExistingCopy: true);

        try
        {
            if (!File.Exists(fullPdf) || IsReparsePoint(fullPdf))
            {
                return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                    ErrorMessage: "Рабочая копия PDF недоступна.");
            }

            string actualPdfSha = await HashFileAsync(fullPdf, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualPdfSha, meta.PdfSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                    ErrorMessage: "Рабочая копия PDF изменилась или повреждена.");
            }

            string actualSourceSha = await HashExternalSourceAsync(fullOriginalPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualSourceSha, meta.SourceSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                    ErrorMessage: "Исходный файл изменился и не соответствует сохранённому результату распознавания.");
            }

            if (!wasConverted && !string.Equals(actualSourceSha, meta.PdfSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                    ErrorMessage: "Исходный PDF не совпадает с рабочей копией.");
            }

            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Verified, prepared);
        }
        catch (FileNotFoundException)
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Исходный файл недоступен для сверки перед импортом.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new ManualWorkingSourceVerification(ManualWorkingSourceStatus.Invalid,
                ErrorMessage: "Не удалось проверить исходный файл: " + ex.Message);
        }
    }

    /// <summary>
    /// Безопасно удаляет только неподключённые к истории/очереди и незанятые рабочие копии внутри manual-sources.
    /// Не трогает файлы, на которые ссылается хотя бы одна запись manual-*.json, job-*.json или активная блокировка.
    /// </summary>
    public ManualSourceCleanupResult CleanupUnused(JsonRecognitionStore history, TimeSpan? minAge = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!Directory.Exists(RootDirectory) || IsReparsePoint(RootDirectory))
            return new ManualSourceCleanupResult(0, 0, 0);

        if (!TryCollectReferencedPaths(out var referencedPaths))
            return new ManualSourceCleanupResult(0, CountSlotsSafe(), 1);

        int removed = 0, kept = 0, failed = 0;
        DateTime cutoffUtc = minAge is { } age ? DateTime.UtcNow - age : DateTime.MaxValue;

        foreach (string slotDir in Directory.EnumerateDirectories(RootDirectory))
        {
            if (IsReparsePoint(slotDir))
            {
                kept++;
                continue;
            }

            string slotName = Path.GetFileName(slotDir);
            string slotLockPath = Path.Combine(RootDirectory, slotName + ".lock");
            using var gate = RecognitionStorageLock.TryAcquire(slotLockPath);
            if (gate is null)
            {
                kept++;
                continue;
            }

            try
            {
                string metaPath = Path.Combine(slotDir, MetadataFileName);
                var meta = TryReadMetadata(metaPath);
                if (meta is not null)
                {
                    if (meta.FormatVersion != CurrentFormatVersion ||
                        meta.ObjectId == Guid.Empty ||
                        !StoragePath.IsWindowsSegment(meta.VersionFileName) ||
                        !MaterialAttachmentSourceExtensions.IsPdf(meta.VersionFileName))
                    {
                        kept++;
                        continue;
                    }

                    string pdfPath = Path.GetFullPath(Path.Combine(slotDir, meta.VersionFileName));
                    if (referencedPaths.Contains(pdfPath))
                    {
                        kept++;
                        continue;
                    }

                    using var sourceLease = history.TryOwnManualSource(meta.ObjectId, meta.MaterialId, pdfPath);
                    if (sourceLease is null)
                    {
                        kept++;
                        continue;
                    }

                    if (minAge is not null && meta.CreatedAt.UtcDateTime >= cutoffUtc)
                    {
                        kept++;
                        continue;
                    }

                    if (IsReparsePoint(pdfPath))
                    {
                        kept++;
                        continue;
                    }

                    File.Delete(pdfPath);
                    File.Delete(metaPath);
                    TryDeleteDirectoryIfEmpty(slotDir);
                    removed++;
                }
                else
                {
                    // Без валидного meta.json невозможно проверить активную блокировку источника (ObjectId/MaterialId):
                    // сохраняем рабочую копию, чтобы не удалить занятый или повреждённый слот.
                    kept++;
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                failed++;
            }
        }

        return new ManualSourceCleanupResult(removed, kept, failed);
    }

    private async Task<PreparedManualSource?> TryLoadVerifiedSlotAsync(
        string slotDirectory,
        Guid objectId,
        Guid? materialId,
        string fullSourcePath,
        string sourceSha256,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(slotDirectory) || IsReparsePoint(slotDirectory))
            return null;

        string metaPath = Path.Combine(slotDirectory, MetadataFileName);
        var meta = TryReadMetadata(metaPath);
        if (meta is null ||
            meta.FormatVersion != CurrentFormatVersion ||
            meta.ObjectId != objectId ||
            meta.MaterialId != materialId ||
            !string.Equals(meta.SourcePath, fullSourcePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(meta.SourceSha256, sourceSha256, StringComparison.OrdinalIgnoreCase) ||
            !StoragePath.IsWindowsSegment(meta.VersionFileName) ||
            !MaterialAttachmentSourceExtensions.IsPdf(meta.VersionFileName) ||
            string.IsNullOrWhiteSpace(meta.PdfSha256))
            return null;

        string workingPdfPath = Path.Combine(slotDirectory, meta.VersionFileName);
        if (!File.Exists(workingPdfPath) || IsReparsePoint(workingPdfPath))
            return null;

        string actualPdfSha = await HashFileAsync(workingPdfPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualPdfSha, meta.PdfSha256, StringComparison.OrdinalIgnoreCase))
            return null;

        bool wasConverted = meta.WasConverted ?? !MaterialAttachmentSourceExtensions.IsPdf(meta.SourcePath);
        if (!wasConverted && !string.Equals(meta.PdfSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
            return null;

        return new PreparedManualSource(
            fullSourcePath,
            workingPdfPath,
            sourceSha256,
            meta.PdfSha256,
            meta.VersionFileName,
            WasConverted: wasConverted,
            ReusedExistingCopy: true);
    }

    private bool TryCollectReferencedPaths(out HashSet<string> referencedPaths)
    {
        referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(recognitionDirectory) || IsReparsePoint(recognitionDirectory))
            return true;

        try
        {
            foreach (string path in Directory.EnumerateFiles(recognitionDirectory, "manual-*.json"))
            {
                if (IsReparsePoint(path)) return false;
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.TryGetProperty("Result", out var resultEl) &&
                    resultEl.TryGetProperty("Source", out var sourceEl) &&
                    sourceEl.TryGetProperty("Path", out var pathEl) &&
                    pathEl.GetString() is { Length: > 0 } sourcePath)
                {
                    referencedPaths.Add(Path.GetFullPath(sourcePath));
                }
            }

            foreach (string path in Directory.EnumerateFiles(recognitionDirectory, "job-*.json"))
            {
                if (IsReparsePoint(path)) return false;
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.TryGetProperty("Path", out var jobPathEl) &&
                    jobPathEl.GetString() is { Length: > 0 } jobPath)
                {
                    referencedPaths.Add(Path.GetFullPath(jobPath));
                }
                if (doc.RootElement.TryGetProperty("Result", out var resultEl) &&
                    resultEl.ValueKind == JsonValueKind.Object &&
                    resultEl.TryGetProperty("Source", out var sourceEl) &&
                    sourceEl.TryGetProperty("Path", out var sourcePathEl) &&
                    sourcePathEl.GetString() is { Length: > 0 } resultPath)
                {
                    referencedPaths.Add(Path.GetFullPath(resultPath));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return false;
        }
    }

    private int CountSlotsSafe()
    {
        try { return Directory.Exists(RootDirectory) ? Directory.EnumerateDirectories(RootDirectory).Count() : 0; }
        catch { return 0; }
    }

    private static string ComputeSlotKey(Guid objectId, Guid? materialId, string fullSourcePath, string sourceSha256)
    {
        string payload = $"manual-pdf/1|{objectId:N}|{materialId:N}|{fullSourcePath.ToUpperInvariant()}|{sourceSha256.ToUpperInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static ManualSourceMetadata? TryReadMetadata(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath) || IsReparsePoint(metaPath)) return null;
            using var stream = File.Open(metaPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<ManualSourceMetadata>(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static async Task<string> HashExternalSourceAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Исходный файл недоступен.", fullPath);
        if (IsReparsePoint(fullPath))
            throw new InvalidDataException("Ссылки на файлы не поддерживаются для ручного распознавания.");
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > RecognitionLimits.MaxFileBytes)
            throw new InvalidDataException($"Размер файла должен быть от 1 байта до {RecognitionLimits.MaxFileBytes} байт.");
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void WriteAtomicJson<T>(string destination, T value)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            ReplaceAtomically(temporary, destination);
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private static void ReplaceAtomically(string tempPath, string destination)
    {
        if (File.Exists(destination))
            File.Replace(tempPath, destination, destinationBackupFileName: null);
        else
            File.Move(tempPath, destination);
    }

    private static void EnsureDirectorySafe(string directory)
    {
        if (Directory.Exists(directory))
        {
            if (IsReparsePoint(directory))
                throw new InvalidDataException("Каталог рабочих копий является файловой ссылкой.");
            return;
        }
        Directory.CreateDirectory(directory);
    }

    private static void EnsureNotReparsePoint(string path)
    {
        if (File.Exists(path) && IsReparsePoint(path))
            throw new InvalidDataException("Рабочая копия PDF является файловой ссылкой.");
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path)) &&
                   File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectoryIfEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
