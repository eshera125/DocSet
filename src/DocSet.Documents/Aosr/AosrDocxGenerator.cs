using System.Diagnostics;
using DocSet.Documents.Templates;
using DocumentFormat.OpenXml.Packaging;

namespace DocSet.Documents.Aosr;

public sealed record GenerationTimings(double ReadTemplateMs, double FillMs, double SaveMs)
{
    public double TotalMs => ReadTemplateMs + FillMs + SaveMs;
}

public sealed record AosrGenerationResult(string OutputPath, FillReport Report, GenerationTimings Timings);

/// <summary>
/// Генерация АОСР из шаблона без Microsoft Word. Шаблон только читается (файл открывается на чтение,
/// изменения делаются в копии в памяти), результат записывается в отдельный файл.
/// </summary>
public static class AosrDocxGenerator
{
    /// <param name="metadata">Служебные метаданные (автор, даты). null — метаданные шаблона не меняются (как в Фазе 1B).</param>
    public static AosrGenerationResult Generate(string templatePath, AosrDocumentData data, string outputPath, DocumentMetadata? metadata = null)
    {
        var sw = Stopwatch.StartNew();
        byte[] templateBytes;
        using (var input = new FileStream(templatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            templateBytes = new byte[input.Length];
            input.ReadExactly(templateBytes);
        }

        return Generate(templateBytes, data, outputPath, metadata, sw);
    }

    /// <summary>Генерация из уже прочитанного шаблона (кэш шаблона: файл читается один раз на версию).</summary>
    public static AosrGenerationResult Generate(byte[] templateBytes, AosrDocumentData data, string outputPath, DocumentMetadata? metadata = null)
        => Generate(templateBytes, data, outputPath, metadata, Stopwatch.StartNew());

    private static AosrGenerationResult Generate(byte[] templateBytes, AosrDocumentData data, string outputPath, DocumentMetadata? metadata, Stopwatch sw)
    {
        ArgumentNullException.ThrowIfNull(templateBytes);
        ArgumentNullException.ThrowIfNull(data);
        using var buffer = new MemoryStream();
        buffer.Write(templateBytes);
        buffer.Position = 0;

        FillReport report;
        double readMs, fillMs;
        using (var document = WordprocessingDocument.Open(buffer, isEditable: true))
        {
            _ = document.MainDocumentPart?.Document?.Body; // разбор основной части
            readMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();

            var values = AosrBookmarkMap.Build(data);
            report = BookmarkTemplateFiller.Fill(document, values.Bookmarks, values.RemoveTablesContainingBookmarks);
            if (metadata is not null)
            {
                var props = document.PackageProperties;
                props.Creator = metadata.Author;
                props.LastModifiedBy = metadata.Author;
                props.Created = metadata.GeneratedAt.UtcDateTime;
                props.Modified = metadata.GeneratedAt.UtcDateTime;
                props.Revision = "1";
            }

            fillMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(outputPath, buffer.ToArray());
        double saveMs = sw.Elapsed.TotalMilliseconds;
        return new AosrGenerationResult(outputPath, report, new GenerationTimings(readMs, fillMs, saveMs));
    }
}
