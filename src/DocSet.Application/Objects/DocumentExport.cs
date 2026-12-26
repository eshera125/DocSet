using System.Text;

namespace DocSet.Application.Objects;

public static class DocumentFileNames
{
    internal const int MaxComponent = 160;
    internal const int PortableComponentBytes = 255;

    internal static string FitPortableSegment(string stem, string ending = "")
    {
        int available = PortableComponentBytes - Encoding.UTF8.GetByteCount(ending);
        if (available < 1) throw new PathTooLongException("Выберите более короткое имя выгрузки.");
        string name = FitSegment(stem, ending, MaxComponent);
        if (Encoding.UTF8.GetByteCount(name) <= PortableComponentBytes) return name;

        string body = name[..^ending.Length];
        int end = 0;
        foreach (var rune in body.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > available) break;
            available -= rune.Utf8SequenceLength;
            end += rune.Utf16SequenceLength;
        }
        return FitSegment(body[..end], ending, MaxComponent);
    }

    internal static string MaterialName(string sourceFile, string material, string kind, string number)
    {
        string extension = Clean(Path.GetExtension(sourceFile).TrimStart('.'), 24);
        if (extension.Length > 0) extension = "." + extension;
        string type = Clean(kind.Normalize(), MaxComponent);
        if (type.Length == 0) type = "Документ";
        string identifier = Clean(number.Normalize(), MaxComponent);
        string details = identifier.Length == 0 ? type : $"{type} — {identifier}";
        int materialLimit = Math.Max(1, MaxComponent - extension.Length - details.Length - 3);
        string name = Clean(material.Normalize(), materialLimit);
        if (name.Length == 0) name = "Материал";
        return FitFileName($"{name} — {details}", extension, "", MaxComponent);
    }

    internal static string FitFileName(string stem, string extension, string suffix, int limit) =>
        FitSegment(stem, suffix + extension, limit);

    internal static string FitSegment(string stem, string ending, int limit)
    {
        int available = Math.Min(MaxComponent, limit) - ending.Length;
        if (available < 1) throw new PathTooLongException("Выберите более короткий путь выгрузки.");
        string body = Clean(stem, available);
        if (body.Length == 0) body = "_";
        string name = body + ending;
        return StoragePath.IsWindowsSegment(name) ? name : "_" + Clean(body, available - 1) + ending;
    }

    public static string Name(string? sourceFileName, params string?[] requisites)
    {
        string source = sourceFileName is null ? "" : Path.GetFileName(sourceFileName);
        string suffix = Path.GetExtension(source);
        string extension = suffix.Length > 1 ? Clean(suffix[1..], 24) : "";
        string stem = Join(requisites);
        if (string.IsNullOrWhiteSpace(stem)) stem = Path.GetFileNameWithoutExtension(source);
        return Segment(Clean(stem, MaxComponent - extension.Length - 13), "Документ") + (extension.Length == 0 ? "" : "." + extension);
    }

    public static string Segment(string? text, string fallback = "Документы")
    {
        string safe = Clean(text ?? "", MaxComponent);
        if (safe.Length == 0) return fallback;
        return StoragePath.IsWindowsSegment(safe) ? safe : "_" + Clean(safe, MaxComponent - 1);
    }

    public static string Join(params string?[] parts) => string.Join(" - ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static string Clean(string text, int limit)
    {
        if (limit == 0) return "";
        var chars = text.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? ' ' : c).ToArray();
        string clean = string.Join(' ', new string(chars).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('.');
        if (clean.Length <= limit) return clean.TrimEnd();
        int end = char.IsHighSurrogate(clean[limit - 1]) ? limit - 1 : limit;
        return clean[..end].TrimEnd(' ', '.');
    }
}

public static class DocumentExport
{
    internal const int MaterialPathLimit = 240;
    internal const int TemporaryFileNameLength = 44;

    internal static string NumberedName(string fileName, int index) =>
        DocumentFileNames.FitFileName(Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName),
            $" ({index})", DocumentFileNames.MaxComponent);

    public static string Copy(IDocumentFiles files, DocumentFileStatus source, string targetFolder, string fileName) =>
        Copy(files, source, targetFolder, fileName, CancellationToken.None);

    internal static string Copy(IDocumentFiles files, DocumentFileStatus source, string targetFolder, string fileName,
        CancellationToken token, int? nameLimit = null)
    {
        if (!source.Available || source.Path is null) throw new IOException("Файл недоступен для экспорта: " + source.Text);
        if (!StoragePath.IsWindowsSegment(fileName)) throw new InvalidOperationException("Недопустимое имя файла экспорта");
        string folder = Path.GetFullPath(targetFolder);
        using var held = files.HoldDirectory(folder, create: true);
        string temporary = StoragePath.Require(folder, ".export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            files.CopyVerified(source.Path, temporary, source.Hash!, token);
            var existing = Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; ; i++)
            {
                token.ThrowIfCancellationRequested();
                string candidate = nameLimit is { } limit
                    ? DocumentFileNames.FitFileName(Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName),
                        i == 1 ? "" : $" ({i})", limit)
                    : i == 1 ? fileName : NumberedName(fileName, i);
                if (existing.Contains(candidate)) continue;
                string target = StoragePath.Require(folder, candidate);
                try { File.Move(temporary, target, overwrite: false); return target; }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
            }
        }
        finally { File.Delete(temporary); }
    }
}
