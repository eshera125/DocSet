namespace DocSet.Application.Objects;

/// <summary>Единые правила относительных путей для переносимых объектов Windows.</summary>
public static class StoragePath
{
    public static string? Resolve(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || !Path.IsPathFullyQualified(root)) return null;
        string[] parts = relative.Split(['/', '\\']);
        if (parts.Any(part => !IsWindowsSegment(part))) return null;
        string path = Path.Combine(Path.GetFullPath(root), Path.Combine(parts));
        return HasLink(path) ? null : path;
    }

    public static bool IsWindowsSegment(string part)
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.Any(c => c < 32 || "<>:\"|?*/\\".Contains(c))) return false;
        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return !(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            "0123456789¹²³".Contains(stem[3]));
    }

    public static string Require(string root, string relative) =>
        Resolve(root, relative) ?? throw new InvalidOperationException("Небезопасный путь или файловая ссылка: " + relative);

    public static bool HasLink(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return false;
    }
}
