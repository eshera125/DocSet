using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

namespace DocSet.Documents.Diagnostics;

public sealed record ValidationSummary(int ErrorCount, IReadOnlyList<string> Errors)
{
    /// <summary>Ключи ошибок без XPath (индексы элементов сдвигаются при правке) — для сравнения «появились ли новые».</summary>
    public IReadOnlySet<string> Keys { get; init; } = new HashSet<string>();
}

/// <summary>Проверка соответствия схеме Open XML бесплатным валидатором из Open XML SDK.</summary>
public static class DocxValidation
{
    public static ValidationSummary Validate(string path, FileFormatVersions version = FileFormatVersions.Office2019)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var document = WordprocessingDocument.Open(stream, false);
        var validator = new OpenXmlValidator(version);
        var errors = validator.Validate(document).ToList();
        var lines = errors.Select(e => $"{e.Part?.Uri} | {e.Path?.XPath} | {e.Id} | {e.Description}").ToList();
        var keys = errors.Select(e => $"{e.Part?.Uri} | {e.Id} | {e.Description}").ToHashSet(StringComparer.Ordinal);
        return new ValidationSummary(errors.Count, lines) { Keys = keys };
    }
}
