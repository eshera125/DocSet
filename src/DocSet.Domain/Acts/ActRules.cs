using System.Globalization;
using System.Text;
using DocSet.Domain.Objects;

namespace DocSet.Domain.Acts;

/// <summary>Канонический ключ уникальности номера акта с учётом вида документа.</summary>
public sealed record ActNumberKey(string ActType, string NormalizedNumber);

/// <summary>
/// Итоговый номер акта по маске объекта (legacy: формула «Итоговый номер акта», GetActNumber, т_Номера_актов):
/// нечётные позиции маски — литералы, чётные — значения полей акта. Пустые части пропускаются.
/// Если базовый номер (или все динамические поля маски) не назначен, итоговый номер считается пустым.
/// </summary>
public static class ActNumbering
{
    public static bool HasAssignedNumber(Act act, IReadOnlyList<string> mask)
    {
        ArgumentNullException.ThrowIfNull(act);
        if (mask is null || mask.Count == 0)
            return false;

        bool usesNumber = false;
        bool usesLegacyId = false;
        bool usesSuffix = false;
        for (int i = 1; i < mask.Count; i += 2)
        {
            string slot = mask[i] ?? string.Empty;
            if (string.IsNullOrEmpty(slot)) continue;
            if (slot == ActNumberFields.Number) usesNumber = true;
            else if (slot == ActNumberFields.LegacyId) usesLegacyId = true;
            else if (slot == ActNumberFields.Suffix) usesSuffix = true;
        }

        if (usesNumber) return act.NumberBase.HasValue;
        if (usesLegacyId) return act.LegacyId.HasValue;
        if (usesSuffix) return !string.IsNullOrWhiteSpace(act.NumberSuffix) || act.NumberBase.HasValue || act.LegacyId.HasValue;

        // Маски без Number/LegacyId/Suffix (например, только Level1–3 или литералы):
        // скопированные предметные поля местоположения и константы сами по себе не образуют назначенный номер.
        return act.NumberBase.HasValue || act.LegacyId.HasValue;
    }

    public static string FinalNumber(Act act, IReadOnlyList<string> mask)
    {
        ArgumentNullException.ThrowIfNull(act);
        if (mask is null || mask.Count == 0 || !HasAssignedNumber(act, mask))
            return string.Empty;

        var sb = new StringBuilder();
        for (int i = 0; i < mask.Count; i++)
        {
            string slot = mask[i] ?? string.Empty;
            sb.Append(i % 2 == 0 ? slot : FieldValue(act, slot));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Нормализация итогового номера для проверки уникальности: обрезка краевых пробелов,
    /// сжатие повторяющихся пробелов до одного и приведение регистра к верхнему.
    /// Знаки препинания, ведущие нули и буквенно-цифровые различия сохраняются.
    /// </summary>
    public static string? NormalizeForComparison(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return null;

        var sb = new StringBuilder(number.Length);
        bool pendingSpace = false;
        foreach (char ch in number)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    public static ActNumberKey? ComparisonKey(Act act, IReadOnlyList<string> mask)
    {
        ArgumentNullException.ThrowIfNull(act);
        if (!HasAssignedNumber(act, mask))
            return null;

        var sb = new StringBuilder();
        for (int i = 0; i < mask.Count; i++)
        {
            string slot = mask[i] ?? string.Empty;
            sb.Append(i % 2 == 0 ? slot : FieldValue(act, slot).Trim());
        }

        string? normalized = NormalizeForComparison(sb.ToString());
        if (normalized is null)
            return null;

        string type = NormalizeForComparison(act.ActType) ?? ActTypes.Aosr;
        return new ActNumberKey(type, normalized);
    }

    public static string FieldValue(Act act, string field) => field switch
    {
        ActNumberFields.LegacyId => act.LegacyId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        ActNumberFields.Number => act.NumberBase?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        ActNumberFields.Suffix => act.NumberSuffix,
        ActNumberFields.Level1 => act.Level1,
        ActNumberFields.Level2 => act.Level2,
        ActNumberFields.Level3 => act.Level3,
        _ => string.Empty,
    };
}

/// <summary>
/// Полное наименование работ для п. 1 акта (legacy: формула «Автоназвание работ»):
/// TRIM(Наименование, Уровень1–3, Отм., В осях) + « (объём ед.)», если объём задан и не ноль.
/// TRIM как в Excel: пробелы по краям убираются, серии пробелов внутри сжимаются до одного.
/// </summary>
public static class ActWorkTitle
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Build(Act act)
    {
        ArgumentNullException.ThrowIfNull(act);
        string text = string.Join(' ', act.WorkName, act.Level1, act.Level2, act.Level3, act.Elevation, act.Axes);
        if (act.Quantity is { } q && q != 0)
        {
            text += $" ({q.ToString("0.##########", Ru)} {act.Unit})";
        }

        return ExcelTrim(text);
    }

    /// <summary>TRIM Excel: только символ пробела (32), не переводы строк и не неразрывные пробелы.</summary>
    public static string ExcelTrim(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool pendingSpace = false;
        foreach (char ch in s)
        {
            if (ch == ' ')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }
}
