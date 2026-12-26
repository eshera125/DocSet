using System.IO;
using DocSet.Application.Library;
using DocSet.Documents.Pdf;

namespace DocSet.Desktop.Recognition;

internal static class MaterialPdfPreparerFactory
{
    public static IMaterialPdfPreparer CreateDefault(string? tempRoot = null) =>
        WrapOffThread(new LocalMaterialPdfPreparer(
            runtimeResolver: null,
            tempRoot: tempRoot,
            pdfFallbackValidator: ValidatePdfWithPdfium));

    public static IMaterialPdfPreparer WrapOffThread(IMaterialPdfPreparer inner) =>
        inner is OffThreadMaterialPdfPreparer ? inner : new OffThreadMaterialPdfPreparer(inner);

    internal static MaterialPdfFallbackValidation ValidatePdfWithPdfium(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var doc = new PdfiumPageDocument(path);
            return doc.Count > 0
                ? new MaterialPdfFallbackValidation(true, doc.Count)
                : new MaterialPdfFallbackValidation(false, SafeError: "В файле PDF нет страниц.");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("Код 4.", StringComparison.Ordinal))
        {
            return new MaterialPdfFallbackValidation(false, IsPasswordProtected: true, SafeError: "PDF защищён паролем.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not AccessViolationException)
        {
            return new MaterialPdfFallbackValidation(false, SafeError: "Не удалось открыть PDF.");
        }
    }

    private sealed class OffThreadMaterialPdfPreparer(IMaterialPdfPreparer inner) : IMaterialPdfPreparer
    {
        public Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            Task.Run(() => inner.PrepareAsync(sourcePath, cancellationToken), cancellationToken);
    }
}
