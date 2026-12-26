using System.Globalization;

namespace DocSet.Application.Grid;

/// <summary>
/// Разбор и форматирование значений ячеек в русской локали.
/// Принимает то, что реально приходит из Excel и с клавиатуры инженера.
/// </summary>
public static class CellValueParsers
{
    public static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "d.M.yy",
        "dd.MM.yyyy H:mm:ss", "d.M.yyyy H:mm:ss", "dd.MM.yyyy H:mm", "d.M.yyyy H:mm",
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss", "dd/MM/yyyy", "d/M/yyyy",
        "ddMMyyyy", "ddMMyy",
    ];

    /// <summary>Число: «1 234,5», «1234.5», «1,234.5», неразрывные пробелы. Пусто → null.</summary>
    public static bool TryParseDecimal(string? text, out decimal? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var s = new string(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
        int lastComma = s.LastIndexOf(',');
        int lastDot = s.LastIndexOf('.');
        if (lastComma >= 0 && lastDot >= 0)
        {
            // Оба разделителя: последний — десятичный, другой — разряды.
            s = lastComma > lastDot ? s.Replace(".", string.Empty).Replace(',', '.') : s.Replace(",", string.Empty);
        }
        else if (lastComma >= 0)
        {
            s = s.Replace(',', '.');
        }

        if (decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var d))
        {
            value = d;
            return true;
        }

        error = $"«{Shorten(text)}» — не число";
        return false;
    }

    /// <summary>Целое число (для №). Пусто → null.</summary>
    public static bool TryParseInt(string? text, out int? value, out string? error)
    {
        value = null;
        if (!TryParseDecimal(text, out var d, out error))
        {
            return false;
        }

        if (d is null)
        {
            return true;
        }

        if (d != decimal.Truncate(d.Value) || d < int.MinValue || d > int.MaxValue)
        {
            error = $"«{Shorten(text)}» — не целое число";
            return false;
        }

        value = (int)d.Value;
        return true;
    }

    /// <summary>
    /// Дата: «01.02.2026», «1.2.26», «1.2» (текущий год), «01022026», «010226», «0102» (текущий год),
    /// «2026-02-01», дата со временем из Excel, серийный номер даты Excel. Пусто → null.
    /// </summary>
    public static bool TryParseDate(string? text, out DateTime? value, out string? error, DateTime? today = null)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var s = text.Trim();
        int currentYear = (today ?? DateTime.Today).Year;

        if (DateTime.TryParseExact(s, DateFormats, Ru, DateTimeStyles.AllowWhiteSpaces, out var dt))
        {
            return Accept(dt.Date, s, out value, out error);
        }

        // «1.2» / «01.02» — текущий год.
        if (DateTime.TryParseExact(s, ["d.M", "dd.MM"], Ru, DateTimeStyles.None, out dt))
        {
            return Accept(new DateTime(currentYear, dt.Month, dt.Day), s, out value, out error);
        }

        // «0102» — день и месяц, текущий год.
        if (s.Length == 4 && s.All(char.IsDigit)
            && int.TryParse(s.AsSpan(0, 2), out int dd) && int.TryParse(s.AsSpan(2, 2), out int mm)
            && mm is >= 1 and <= 12 && dd >= 1 && dd <= DateTime.DaysInMonth(currentYear, mm))
        {
            return Accept(new DateTime(currentYear, mm, dd), s, out value, out error);
        }

        // Серийный номер даты Excel (например, 46023).
        if (s.All(char.IsDigit) && s.Length == 5 && int.TryParse(s, out int serial) && serial is > 20000 and < 80000)
        {
            return Accept(DateTime.FromOADate(serial).Date, s, out value, out error);
        }

        error = $"«{Shorten(text)}» — не дата (ожидается ДД.ММ.ГГГГ)";
        return false;
    }

    private static bool Accept(DateTime date, string source, out DateTime? value, out string? error)
    {
        if (date.Year is < 1900 or > 2100)
        {
            value = null;
            error = $"«{Shorten(source)}» — год вне диапазона 1900–2100";
            return false;
        }

        value = date;
        error = null;
        return true;
    }

    private static readonly HashSet<string> TrueWords = new(StringComparer.OrdinalIgnoreCase)
        { "да", "1", "true", "истина", "x", "х", "+", "yes" };

    private static readonly HashSet<string> FalseWords = new(StringComparer.OrdinalIgnoreCase)
        { "нет", "0", "false", "ложь", "-", "no", "" };

    /// <summary>Флажок: да/нет, 1/0, ИСТИНА/ЛОЖЬ, x. Пусто → false.</summary>
    public static bool TryParseBool(string? text, out bool value, out string? error)
    {
        var s = (text ?? string.Empty).Trim();
        error = null;
        if (TrueWords.Contains(s))
        {
            value = true;
            return true;
        }

        if (FalseWords.Contains(s))
        {
            value = false;
            return true;
        }

        value = false;
        error = $"«{Shorten(text)}» — ожидается «да» или «нет»";
        return false;
    }

    /// <summary>Значение из списка (без учёта регистра). Пусто допустимо.</summary>
    public static bool TryParseChoice(string? text, IReadOnlyList<string> choices, out string value, out string? error)
    {
        var s = (text ?? string.Empty).Trim();
        error = null;
        if (s.Length == 0)
        {
            value = string.Empty;
            return true;
        }

        foreach (var choice in choices)
        {
            if (string.Equals(choice, s, StringComparison.CurrentCultureIgnoreCase))
            {
                value = choice;
                return true;
            }
        }

        value = string.Empty;
        error = $"«{Shorten(text)}» — нет в списке: {string.Join(", ", choices)}";
        return false;
    }

    public static string FormatDecimal(decimal? value) => value?.ToString("0.####", Ru) ?? string.Empty;

    public static string FormatInt(int? value) => value?.ToString(Ru) ?? string.Empty;

    public static string FormatDate(DateTime? value) => value?.ToString("dd.MM.yyyy", Ru) ?? string.Empty;

    public static string FormatBool(bool value) => value ? "да" : "нет";

    private static string Shorten(string? text)
    {
        var s = (text ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ');
        return s.Length <= 40 ? s : s[..40] + "…";
    }
}
