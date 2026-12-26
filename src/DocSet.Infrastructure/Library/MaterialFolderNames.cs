using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

internal static partial class MaterialFolderNames
{
    internal const string Area = "Материалы";
    private const int FullPathBudget = 240;
    private const int ComponentBudget = 100;

    internal static string SuggestFolder(MaterialFolderMaterial material)
    {
        string name = material.Name.Trim();
        string model = material.Model.Trim();
        if (model.Length != 0 && !name.Contains(model, StringComparison.OrdinalIgnoreCase))
            name = string.Join(' ', new[] { name, model }.Where(part => part.Length != 0));
        return string.Join(" — ", new[] { material.Manufacturer.Trim(), name }.Where(part => part.Length != 0));
    }

    internal static string SuggestDocument(MaterialFolderDocument document)
    {
        string kind = document.Kind.Trim();
        string number = document.Number.Trim();
        if (kind.Length == 0) return number.Length == 0 ? "Документ" : number;
        return number.Length == 0 ? kind : $"{kind} № {number.TrimStart('№').TrimStart()}";
    }

    internal static string OriginalStem(string originalName) => Path.GetFileNameWithoutExtension(originalName);

    internal static string Folder(string root, string proposed, Guid id, Func<string, bool> occupied) =>
        Allocate(Path.Combine(root, Area), proposed, "Материал", "", id, reserve: 47, occupied);

    internal static string Document(string directory, string proposed, string extension, Guid id, Func<string, bool> occupied) =>
        Allocate(directory, proposed, "Документ", extension, id, reserve: 0, occupied, preserveSpelling: true);

    internal static void CheckManual(string? value)
    {
        if (value is not null && !StoragePath.IsWindowsSegment(value.Trim()))
            throw new ArgumentException("Укажите одно допустимое имя Windows без пути.");
    }

    internal static bool Fits(string path) => path.Length <= FullPathBudget;

    internal static string Key(string path) => path.Replace('/', '\\').Normalize(NormalizationForm.FormC);

    private static string Allocate(string directory, string proposed, string fallback, string extension, Guid id,
        int reserve, Func<string, bool> occupied, bool preserveSpelling = false)
    {
        int budget = Math.Min(ComponentBudget, FullPathBudget - directory.Length - 1 - reserve);
        string safe = preserveSpelling && proposed.Length > 0 && StoragePath.IsWindowsSegment(proposed + extension)
            ? proposed : Normalize(proposed, "");
        if (preserveSpelling && safe.Length > 0 && safe == proposed && safe.Length + extension.Length <= budget && !occupied(safe + extension))
            return safe + extension;
        string stem = safe.Length == 0 ? fallback : safe;
        bool useId = safe.Length == 0;
        foreach (int digits in new[] { 0, 8, 12, 16, 32 })
        {
            if (digits == 0 && useId) continue;
            string suffix = digits == 0 ? "" : " — " + id.ToString("N")[..digits];
            int remaining = budget - extension.Length - suffix.Length;
            if (remaining < 1) break;
            string shortened = Shorten(stem, remaining).TrimEnd(' ', '.');
            if (shortened.Length == 0) shortened = Shorten(fallback, remaining);
            string candidate = shortened + suffix + extension;
            if (!StoragePath.IsWindowsSegment(candidate)) candidate = Shorten(fallback, remaining) + suffix + extension;
            if (StoragePath.IsWindowsSegment(candidate) && !occupied(candidate)) return candidate;
        }
        throw new IOException("Имя занято или не помещается в допустимую длину пути. Сократите имя или путь рабочей папки.");
    }

    private static string Normalize(string value, string fallback)
    {
        string safe = string.Concat(value.Normalize(NormalizationForm.FormC).Select(c => char.IsControl(c) ||
            "<>:\"|?*/\\".Contains(c) ? ' ' : c));
        safe = Whitespace().Replace(safe, " ").Trim().TrimEnd('.', ' ');
        return StoragePath.IsWindowsSegment(safe) ? safe : fallback;
    }

    private static string Shorten(string value, int length)
    {
        if (value.Length <= length) return value;
        var text = StringInfo.GetTextElementEnumerator(value);
        int end = 0;
        while (text.MoveNext() && text.ElementIndex + text.GetTextElement().Length <= length)
            end = text.ElementIndex + text.GetTextElement().Length;
        return value[..end];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
