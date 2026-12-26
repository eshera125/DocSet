using System.Security.Cryptography;
using System.Text;
using DocSet.Application.Generation;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Objects;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DocSet.Documents.Registry;

/// <summary>
/// Проверка XLSX-шаблона реестра до генерации: файл есть и открывается, есть таблица «Таблица1» из 5 колонок
/// с хотя бы одной строкой тела, есть именованные ячейки, которые заполняет генератор. Версия шаблона — SHA-256 файла.
/// </summary>
public static class RegistryTemplateValidator
{
    public static IReadOnlyList<string> RequiredNames { get; } =
        ["Название_объекта", "Название_реестра", .. RegistryDocumentMapper.SignerCells.SelectMany(s => new[] { "Должность_" + s.Suffix, "ФИО_" + s.Suffix })];

    public static TemplateCheck Validate(string templatePath)
    {
        var errors = new List<string>();
        string version = string.Empty;
        string name = Path.GetFileName(templatePath);
        if (!File.Exists(templatePath))
        {
            return new TemplateCheck(templatePath, version, [$"нет шаблона реестра «{name}» в папке шаблонов объекта"], []);
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(templatePath);
            version = Convert.ToHexString(SHA256.HashData(bytes));
            using var stream = new MemoryStream(bytes);
            using var doc = SpreadsheetDocument.Open(stream, false);
            var workbookPart = doc.WorkbookPart ?? throw new InvalidDataException("нет книги");
            var (sheetPart, sheetName) = XlsxRegistryWriter.FindTableSheet(workbookPart);
            var table = sheetPart.TableDefinitionParts.Select(t => t.Table).First(t => t?.Name?.Value == XlsxRegistryWriter.TableName || t?.DisplayName?.Value == XlsxRegistryWriter.TableName)!;
            var (c1, r1, c2, r2) = XlsxRegistryWriter.ParseRange(table.Reference!.Value!);
            if (c2 - c1 + 1 != 5)
            {
                errors.Add($"в таблице «{XlsxRegistryWriter.TableName}» {c2 - c1 + 1} колонок вместо 5");
            }

            if (r2 <= r1)
            {
                errors.Add($"в таблице «{XlsxRegistryWriter.TableName}» нет строки данных");
            }

            var names = workbookPart.Workbook!.DefinedNames?.Elements<DefinedName>().ToList() ?? [];
            foreach (string required in RequiredNames)
            {
                if (XlsxRegistryWriter.NamedCell(names, sheetName, required) is null)
                {
                    errors.Add($"нет именованной ячейки «{required}»");
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OpenXmlPackageException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            errors.Add($"шаблон «{name}» повреждён или не является XLSX ({ex.Message})");
        }

        return new TemplateCheck(templatePath, version, errors, []);
    }
}

/// <summary>Рендерер XLSX-реестров АОСР (порт <see cref="IRegistryRenderer"/>): шаблон legacy → новый файл, без Excel.</summary>
public sealed class RegistryRenderer : IRegistryRenderer
{
    public TemplateCheck ValidateTemplate(string templatePath) => RegistryTemplateValidator.Validate(templatePath);

    public RenderResult Render(Act act, ObjectCatalog catalog, AosrRegistry registry, string templatePath, string outputPath)
    {
        var check = ValidateTemplate(templatePath);
        if (!check.IsValid)
        {
            throw new TemplateValidationException(check);
        }

        var data = RegistryDocumentMapper.Map(act, catalog, registry);
        byte[] result = XlsxRegistryWriter.Write(File.ReadAllBytes(templatePath), data);
        File.WriteAllBytes(outputPath, result);
        return new RenderResult(outputPath, check.TemplateVersion, InputHash(data, check.TemplateVersion), Convert.ToHexString(SHA256.HashData(result)));
    }

    public static string InputHash(RegistryDocumentData data, string templateVersion)
    {
        var sb = new StringBuilder();
        sb.Append("template=").Append(templateVersion).Append('\n').Append(data.Kind).Append('\n').Append(data.ObjectText).Append('\n').Append(data.Caption).Append('\n');
        foreach (var r in data.Rows)
        {
            sb.Append(r.Index).Append('|').Append(r.Column2).Append('|').Append(r.Column3).Append('|').Append(r.Date).Append('|').Append(r.Sheets).Append('\n');
        }

        foreach (var (k, s) in data.Signers.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            sb.Append(k).Append('=').Append(s.Position).Append('|').Append(s.Name).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
