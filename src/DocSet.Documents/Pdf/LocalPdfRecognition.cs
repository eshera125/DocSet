using DocSet.Application.Recognition;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Writer;

namespace DocSet.Documents.Pdf;

public sealed class LocalPdfText : IPdfTextExtractor
{
    private static readonly SemaphoreSlim Readers = new(2, 2);

    public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken)
    {
        Readers.Wait(cancellationToken);
        try { return ReadPages(pdf, cancellationToken); }
        finally { Readers.Release(); }
    }

    private static IReadOnlyList<RecognizedPage> ReadPages(Stream pdf, CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(pdf);
        if (document.NumberOfPages > RecognitionLimits.MaxPagesPerFile)
            throw new InvalidDataException("В PDF слишком много страниц.");
        var results = new List<RecognizedPage>();
        for (int number = 1; number <= document.NumberOfPages; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var page = document.GetPage(number);
                if (page.Letters.Count > 60_000)
                {
                    results.Add(new(number, RecognitionProvider.LocalPdfText, [], "Текстовый слой слишком большой для анализа.", true));
                    continue;
                }
                var words = page.GetWords(NearestNeighbourWordExtractor.Instance);
                var lines = DocstrumBoundingBoxes.Instance.GetBlocks(words).SelectMany(block => block.TextLines)
                    .OrderByDescending(line => line.BoundingBox.Top).ThenBy(line => line.BoundingBox.Left)
                    .Select(line => new TextBlock(line.Text, Normalize(line.BoundingBox, page.Width, page.Height)))
                    .Take(10_001).ToArray();
                bool readable = lines.Length <= 10_000 && IsReadable(string.Join("\n", lines.Select(line => line.Text)));
                results.Add(new(number, RecognitionProvider.LocalPdfText, readable ? lines : [],
                    readable ? null : "Текстовый слой пуст или непригоден. Использован резервный режим.", !readable));
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                results.Add(new(number, RecognitionProvider.LocalPdfText, [],
                    "Не удалось извлечь текст. " + error.Message, true));
            }
        }
        return results;
    }

    private static bool IsReadable(string text)
    {
        if (text.Length > 500_000) return false;
        int letters = text.Count(ch => char.IsAsciiLetter(ch) || ch is >= '\u0400' and <= '\u052f');
        int visible = text.Count(ch => !char.IsWhiteSpace(ch));
        int corrupt = text.Count(ch => ch == '\uFFFD' || char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.PrivateUse
            or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.OtherNotAssigned
            || (char.IsControl(ch) && !char.IsWhiteSpace(ch)));
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return letters >= 6 && words.Length >= 2 && letters * 3 >= visible && corrupt * 50 <= visible &&
            !text.Contains("(cid:", StringComparison.OrdinalIgnoreCase) &&
            words.Count(word => word.Any(char.IsLetterOrDigit)) * 4 >= words.Length * 3 &&
            words.Any(word => word.Count(char.IsLetter) >= 3);
    }

    private static PageRegion? Normalize(PdfRectangle box, double width, double height)
    {
        if (width <= 0 || height <= 0) return null;
        double left = Math.Clamp(box.Left / width, 0, 1);
        double top = Math.Clamp(1 - box.Top / height, 0, 1);
        return new(left, top, Math.Max(0, Math.Clamp(box.Right / width, 0, 1) - left),
            Math.Max(0, Math.Clamp(1 - box.Bottom / height, 0, 1) - top));
    }
}

public sealed class LocalPageGroupWriter(IPageImages images) : IPageGroupWriter
{
    public async Task WriteAsync(IReadOnlyList<PageAddress> pages, string destination, CancellationToken cancellationToken)
    {
        if (pages.Count is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new ArgumentException("Выберите от 1 до 250 страниц.", nameof(pages));
        using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        using var builder = new PdfDocumentBuilder(stream, disposeStream: false);
        foreach (var address in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(address.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                using var source = PdfDocument.Open(address.Path);
                builder.AddPage(source, address.Number, new() { KeepAnnotations = false });
                continue;
            }
            var image = await images.RenderAsync(address, cancellationToken).ConfigureAwait(false);
            double scale = 842.0 / Math.Max(image.Width, image.Height);
            double width = image.Width * scale;
            double height = image.Height * scale;
            builder.AddPage(width, height).AddJpeg(image.Jpeg, new PdfRectangle(0, 0, width, height));
        }
        cancellationToken.ThrowIfCancellationRequested();
        // PdfPig завершает PDF при Dispose. Build дополнительно считывает весь выход в массив.
    }
}
