using System.Security.Cryptography;
using DocSet.Application.Generation;
using DocSet.Documents.Templates;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Documents.Aosr;

/// <summary>
/// Реализация порта <see cref="IAosrDocumentRenderer"/>: проверка шаблона, mapping в <see cref="AosrDocumentData"/>,
/// генерация через доказанный в Фазе 1B <see cref="AosrDocxGenerator"/> (Open XML, без Word), хэши входа и результата.
/// </summary>
public sealed class AosrDocumentRenderer : IAosrDocumentRenderer
{
    private readonly Lock _cacheLock = new();
    private CachedTemplate? _cached;

    public TemplateCheck ValidateTemplate(string templatePath) => GetTemplate(templatePath).Check;

    public string ComputeInputHash(Act act, ObjectCatalog catalog, string templateVersion)
        => AosrDocumentMapper.InputHash(AosrDocumentMapper.Map(act, catalog), templateVersion);

    public AosrRenderResult Render(Act act, ObjectCatalog catalog, string templatePath, string outputPath, DateTimeOffset generatedAt)
    {
        var template = GetTemplate(templatePath);
        var check = template.Check;
        if (!check.IsValid)
        {
            throw new TemplateValidationException(check);
        }

        var data = AosrDocumentMapper.Map(act, catalog);
        string target = WritablePath(outputPath);
        AosrDocxGenerator.Generate(template.Bytes, data, target, DocumentMetadata.DocSet(generatedAt));

        string outputHash;
        using (var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            outputHash = Convert.ToHexString(SHA256.HashData(stream));
        }

        return new AosrRenderResult(target, check.TemplateVersion, AosrDocumentMapper.InputHash(data, check.TemplateVersion), outputHash);
    }

    /// <summary>
    /// Кэш шаблона: байты файла и результат проверки, пока не изменились путь, размер и время изменения файла.
    /// Шаблон читается и проверяется один раз на версию, а не на каждую генерацию.
    /// </summary>
    private CachedTemplate GetTemplate(string templatePath)
    {
        var info = new FileInfo(templatePath);
        if (!info.Exists)
        {
            return new CachedTemplate(string.Empty, 0, default, [], AosrTemplateValidator.Validate(templatePath));
        }

        lock (_cacheLock)
        {
            if (_cached is { } c && c.Path == info.FullName && c.Length == info.Length && c.LastWrite == info.LastWriteTimeUtc)
            {
                return c;
            }

            byte[] bytes;
            using (var input = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bytes = new byte[input.Length];
                input.ReadExactly(bytes);
            }

            _cached = new CachedTemplate(info.FullName, info.Length, info.LastWriteTimeUtc, bytes, AosrTemplateValidator.Validate(info.FullName, bytes));
            return _cached;
        }
    }

    private sealed record CachedTemplate(string Path, long Length, DateTime LastWrite, byte[] Bytes, TemplateCheck Check);

    /// <summary>Если прежний файл открыт (например, в Word) — пишем рядом с суффиксом « (2)», « (3)»…, а не падаем.</summary>
    private static string WritablePath(string path)
    {
        if (!File.Exists(path) || CanWrite(path))
        {
            return path;
        }

        string dir = Path.GetDirectoryName(path) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) || CanWrite(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool CanWrite(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
