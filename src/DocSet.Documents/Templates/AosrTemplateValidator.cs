using System.IO.Packaging;
using System.Security.Cryptography;
using DocSet.Application.Generation;
using DocSet.Documents.Aosr;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DocSet.Documents.Templates;

/// <summary>
/// Проверка шаблона АОСР перед генерацией: файл есть и открывается как DOCX; есть все закладки, которые заполняет
/// генератор; каждая закладка начинается и заканчивается в одном абзаце (иначе подстановка не поддерживается);
/// закладки блоков ролей лежат в таблицах (иначе блок нельзя удалить). Версия шаблона — SHA-256 файла;
/// версии, сверенные с Golden Case, перечислены явно — другая версия допустима, но с предупреждением.
/// </summary>
public static class AosrTemplateValidator
{
    /// <summary>Версии шаблона, на которых генератор сверен с эталоном legacy (case-001).</summary>
    public static IReadOnlyDictionary<string, string> VerifiedVersions { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["DD18B88175CDD5DB20A20250A7EFCEDA1D6861581AAD7C862DA9BA02CAC1E5C8"] = "АОСР.docx из legacy/templates (обезличенная публичная копия, 18.10.2025), Golden Case case-001",
    };

    /// <summary>Закладки, которые генератор заполняет, и закладки блоков ролей (должны быть внутри таблиц).</summary>
    public static IReadOnlyList<string> RequiredBookmarks { get; } = AosrBookmarkMap.Build(new AosrDocumentData
    {
        ActNumber = string.Empty,
        ObjectName = string.Empty,
        ObjectAddress = string.Empty,
        Customer = new OrganizationInfo(string.Empty, string.Empty),
        GeneralContractor = new OrganizationInfo(string.Empty, string.Empty),
        Designer = new OrganizationInfo(string.Empty, string.Empty),
        WorkName = string.Empty,
    }).Bookmarks.Keys.Order(StringComparer.Ordinal).ToList();

    public static IReadOnlyList<string> RoleBlockBookmarks { get; } = AosrBookmarkMap.RoleSuffix.Values
        .SelectMany(s => new[] { "Должность_" + s, "ФИО_" + s })
        .ToList();

    public static TemplateCheck Validate(string templatePath)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (!File.Exists(templatePath))
        {
            errors.Add($"Файл шаблона не найден: {templatePath}");
            return new TemplateCheck(templatePath, string.Empty, errors, warnings);
        }

        byte[] bytes;
        using (var input = new FileStream(templatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bytes = new byte[input.Length];
            input.ReadExactly(bytes);
        }

        return Validate(templatePath, bytes);
    }

    /// <summary>Проверка уже прочитанного шаблона (путь — только для сообщений).</summary>
    public static TemplateCheck Validate(string templatePath, byte[] bytes)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        string version = Convert.ToHexString(SHA256.HashData(bytes));
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var document = WordprocessingDocument.Open(stream, false);
            var body = document.MainDocumentPart?.Document?.Body;
            if (body is null)
            {
                errors.Add("В шаблоне нет основной части документа");
                return new TemplateCheck(templatePath, version, errors, warnings);
            }

            var starts = body.Descendants<BookmarkStart>().ToList();
            var ends = body.Descendants<BookmarkEnd>().ToList();
            var byName = starts.Where(b => !string.IsNullOrEmpty(b.Name?.Value))
                .GroupBy(b => b.Name!.Value!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            foreach (string name in RequiredBookmarks)
            {
                if (!byName.TryGetValue(name, out var found))
                {
                    errors.Add($"Нет закладки «{name}»");
                    continue;
                }

                if (found.Count > 1)
                {
                    warnings.Add($"Закладка «{name}» встречается {found.Count} раз — заполняется первая");
                }

                var start = found[0];
                var end = ends.FirstOrDefault(e => e.Id?.Value == start.Id?.Value);
                if (start.Parent is not Paragraph paragraph || end is null || !ReferenceEquals(end.Parent, paragraph))
                {
                    errors.Add($"Закладка «{name}» выходит за пределы одного абзаца — такая подстановка не поддерживается");
                }
            }

            foreach (string name in RoleBlockBookmarks)
            {
                if (byName.TryGetValue(name, out var found) && !found[0].Ancestors<Table>().Any())
                {
                    errors.Add($"Закладка блока роли «{name}» не внутри таблицы — пустой блок нельзя будет удалить");
                }
            }
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or FileFormatException or InvalidDataException or IOException)
        {
            errors.Add($"Файл не открывается как документ Word (DOCX): {ex.Message}");
            return new TemplateCheck(templatePath, version, errors, warnings);
        }

        if (!VerifiedVersions.ContainsKey(version))
        {
            warnings.Add($"Версия шаблона {version[..12]}… не сверялась с эталоном legacy — проверьте результат");
        }

        return new TemplateCheck(templatePath, version, errors, warnings);
    }
}
