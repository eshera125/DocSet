using System.Globalization;

namespace DocSet.Documents.Aosr;

/// <summary>Значения закладок шаблона и таблицы, которые нужно удалить.</summary>
public sealed record TemplateValues(
    IReadOnlyDictionary<string, string> Bookmarks,
    IReadOnlyList<string> RemoveTablesContainingBookmarks);

/// <summary>
/// Правила заполнения шаблона АОСР.docx — бизнес-результат legacy-генератора (VBA mod_02/mod_03),
/// выраженный без Word: какие строки в какие закладки, как склеиваются значения, какие блоки ролей удаляются.
/// </summary>
public static class AosrBookmarkMap
{
    public static IReadOnlyDictionary<SignatoryRole, string> RoleSuffix { get; } = new Dictionary<SignatoryRole, string>
    {
        [SignatoryRole.CustomerSupervisor] = "ТНЗ",
        [SignatoryRole.GeneralContractor] = "Г",
        [SignatoryRole.GeneralContractorSupervisor] = "ТНГ",
        [SignatoryRole.Designer] = "Пр",
        [SignatoryRole.Contractor] = "Пд",
        [SignatoryRole.Other1] = "И1",
        [SignatoryRole.Other2] = "И2",
        [SignatoryRole.Other3] = "И3",
    };

    private static readonly string[] Months =
        ["января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря"];

    public static TemplateValues Build(AosrDocumentData d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var b = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Номер_акта"] = d.ActNumber,
            ["Наименование_объекта"] = $"{d.ObjectName} {d.ObjectAddress}",
            ["реквизиты_заказчика"] = Requisites(d.Customer),
            ["реквизиты_генподрядчика"] = Requisites(d.GeneralContractor),
            ["реквизиты_проектировщика"] = Requisites(d.Designer),
            ["Наименование_работ"] = d.WorkName,
            ["Наименование_последующих_работ"] = d.NextWorks,
            ["Доп_сведения"] = d.AdditionalInfo,
            ["экз"] = d.CopiesCount,
            ["Наим_пр_докум"] = d.DesignDocumentation,
            ["выполнено_с"] = Combine(";", d.NormativeDocuments, d.DesignDocumentReferences),
            ["Наименование_материалов"] = d.Materials,
            ["Исполнительные_схемы"] = Combine("; ", d.ExecutiveSchemes, d.TestReports),
            ["приложения"] = string.Join(";\n", d.Attachments.Where(a => a.Length > 0)),
        };

        AddDate(b, "н", d.StartDate);
        AddDate(b, "о", d.EndDate);
        AddDate(b, "а", d.ActDate);

        var removeTables = new List<string>();
        foreach (var (role, suffix) in RoleSuffix)
        {
            d.Signatories.TryGetValue(role, out var s);
            b["Должность_" + suffix] = s is null ? string.Empty : SignatoryLine(s);
            b["ФИО_" + suffix] = s is null ? string.Empty : SignatureName(s.FullName, d.ShortenSignatureNames);

            bool alwaysOmit = role is SignatoryRole.Other2 or SignatoryRole.Other3;
            if (s is null && (alwaysOmit || d.OmitBlocksWhenEmpty.Contains(role)))
            {
                removeTables.Add("Должность_" + suffix);
                removeTables.Add("ФИО_" + suffix);
            }
        }

        // Исполнитель: подрядчик, а если его нет — генподрядчик.
        d.Signatories.TryGetValue(SignatoryRole.Contractor, out var contractor);
        d.Signatories.TryGetValue(SignatoryRole.GeneralContractor, out var general);
        b["н_исполнителя"] = contractor?.Organization ?? general?.Organization ?? string.Empty;

        return new TemplateValues(b, removeTables);
    }

    /// <summary>Строка представителя: «Должность Организация ФИО Документ[, № НРС][. Реквизиты]» (как getPeople в legacy).</summary>
    public static string SignatoryLine(SignatoryInfo s)
    {
        string nrs = string.IsNullOrEmpty(s.RegistryNumber) ? string.Empty : ", " + s.RegistryNumber;
        string requisites = s.OrganizationRequisites is null ? string.Empty : ". " + s.OrganizationRequisites;
        return $"{s.Position} {s.Organization} {s.FullName} {s.AuthorityDocument}{nrs}{requisites}";
    }

    /// <summary>«Иванов Иван Иванович» → «Иванов И.И.»; из одного-двух слов — без изменений (как getFIO в legacy).</summary>
    public static string SignatureName(string fullName, bool shorten)
    {
        if (!shorten)
        {
            return fullName;
        }

        var parts = fullName.Split(' ');
        return parts.Length > 2 ? $"{parts[0]} {First(parts[1])}.{First(parts[2])}." : fullName;

        static string First(string s) => s.Length > 0 ? s[..1] : string.Empty;
    }

    public static string MonthGenitive(int month) => Months[month - 1];

    private static void AddDate(Dictionary<string, string> b, string suffix, DateOnly? date)
    {
        b["день_" + suffix] = date?.ToString("dd", CultureInfo.InvariantCulture) ?? string.Empty;
        b["месяц_" + suffix] = date is { } d ? MonthGenitive(d.Month) : string.Empty;
        b["год_" + suffix] = date?.ToString("yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string Requisites(OrganizationInfo o) => $"{o.Name}. {o.Requisites}";

    /// <summary>Склейка непустых значений (Combine_Values в legacy).</summary>
    private static string Combine(string delimiter, params string[] values)
        => string.Join(delimiter, values.Where(v => !string.IsNullOrEmpty(v)));
}
