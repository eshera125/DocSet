using DocSet.Documents.Aosr;

namespace DocSet.Documents.LegacyPoc;

/// <summary>
/// POC-извлечение одного АОСР из legacy-книги Golden Case в <see cref="AosrDocumentData"/>.
/// Повторяет сборку значений legacy (mod_03_ActsAOSR.СоздатьАктАОСР, mod_02_ActsCommon) для известной строки.
/// Это не импорт: поддержан только путь, который реально нужен акту case-001 (реестры при &gt; 5 документов — нет).
/// Дальше книги объекты Excel не уходят: наружу — только DTO.
/// </summary>
public static class GoldenCaseAosrExtractor
{
    private static readonly (SignatoryRole Role, string Column, string? OmitSetting)[] Roles =
    [
        (SignatoryRole.CustomerSupervisor, "СК Заказчика", null),
        (SignatoryRole.GeneralContractor, "Генподрядчик", "НАСТР_удал_ГП"),
        (SignatoryRole.GeneralContractorSupervisor, "СК Генподрядчика", "НАСТР_удал_СКГП"),
        (SignatoryRole.Designer, "Авторский надзор", "НАСТР_удал_АН"),
        (SignatoryRole.Contractor, "Подрядчик", "НАСТР_удал_Подр"),
        (SignatoryRole.Other1, "Иное лицо 1", "НАСТР_удал_Иное"),
        (SignatoryRole.Other2, "Иное лицо 2", null),
        (SignatoryRole.Other3, "Иное лицо 3", null),
    ];

    public static AosrDocumentData Extract(string workbookPath, int actId)
    {
        using var book = XlsxWorkbookReader.Open(workbookPath);
        return Extract(book, actId);
    }

    public static AosrDocumentData Extract(XlsxWorkbookReader book, int actId)
    {
        var row = FindById(book.Table("т_База_актов"), actId, "т_База_актов");
        var data = FindById(book.Table("qВсеДанныеВАкт"), actId, "qВсеДанныеВАкт");
        var people = book.Table("т_Люди")
            .Where(p => !p["id"].IsEmpty)
            .ToDictionary(p => p["id"].Text, StringComparer.Ordinal);

        if (Count(book.Table("qПриложенияМатериалы"), actId) > 5 && Yes(book.Named("СоздатьРеестрМатАОСР")))
        {
            throw new NotSupportedException("Акт с реестром материалов (> 5 документов) в POC не поддерживается");
        }

        if (Count(book.Table("qПриложенияСхемыПротоколы"), actId) > 5 && Yes(book.Named("СоздатьРеестрПрилАОСР")))
        {
            throw new NotSupportedException("Акт с реестром приложений (> 5 документов) в POC не поддерживается");
        }

        // Номер акта по маске мс1..мс12: нечётные — литералы, чётные — имена колонок т_База_актов.
        var numberParts = new List<string>();
        for (int k = 1; k <= 12; k++)
        {
            string slot = book.Named("мс" + k).Text;
            numberParts.Add(k % 2 == 1 ? slot : slot.Length == 0 ? string.Empty : Col(row, slot));
        }

        string schemes = data["Исп.схемы"].Text;
        string tests = data["Протоколы"].Text;
        string materialsForAttachments = Yes(book.Named("НАСТР_названия_мат_прил"))
            ? data["Мат_серт_перенос"].Text
            : data["Сертификаты перенос"].Text;

        // Порядок групп приложений — таблица т_ПорядокПоАктам (лист «Настройки»).
        var groups = new List<string>();
        foreach (var o in book.Table("т_ПорядокПоАктам"))
        {
            string kind = o.Values.FirstOrDefault().Text;
            string value = kind switch
            {
                "Исполнительные схемы" => schemes,
                "Протоколы испытаний" => tests,
                "Сертификаты на материалы" => materialsForAttachments,
                _ => string.Empty,
            };
            if (value.Length > 0)
            {
                groups.Add(value);
            }
        }

        string manual = Col(row, "Приложения (вручную)");
        string attachments = string.Join("; ", new[] { string.Join("; ", groups), manual }.Where(s => s.Length > 0));

        var signatories = new Dictionary<SignatoryRole, SignatoryInfo>();
        var omit = new HashSet<SignatoryRole>();
        foreach (var (role, column, omitSetting) in Roles)
        {
            string id = ExtractId(Col(row, column));
            if (id.Length > 0 && people.TryGetValue(id, out var p))
            {
                string nrs = p["Идентификационный номер специалиста в НРС и дата"].Text;
                bool withRequisites = p["Включать реквизиты организации"].Text == "да";
                signatories[role] = new SignatoryInfo(
                    p["Должность"].Text,
                    p["Организация"].Text,
                    p["ФИО"].Text,
                    p["Реквизиты распорядительного документа"].Text,
                    nrs.Length > 0 ? nrs : null,
                    withRequisites ? p["Реквизиты организации"].Text : null);
            }

            if (omitSetting is not null && Yes(book.Named(omitSetting)))
            {
                omit.Add(role);
            }
        }

        return new AosrDocumentData
        {
            ActNumber = string.Concat(numberParts.Where(s => s.Length > 0)),
            ObjectName = book.Named("название_объекта").Text,
            ObjectAddress = book.Named("адрес_объекта").Text,
            Customer = new OrganizationInfo(book.Named("наименование_заказчика").Text, book.Named("реквизиты_заказчика").Text),
            GeneralContractor = new OrganizationInfo(book.Named("наименование_генподрядчика").Text, book.Named("реквизиты_генподрядчика").Text),
            Designer = new OrganizationInfo(book.Named("наименование_проектировщика").Text, book.Named("реквизиты_проектировщика").Text),
            WorkName = Col(row, "Автоназвание работ"),
            DesignDocumentation = data["п2"].Text,
            Materials = data["Мат_серт"].Text,
            ExecutiveSchemes = schemes,
            TestReports = tests,
            StartDate = row["Дата начала"].AsDate(),
            EndDate = row["Дата окончания"].AsDate(),
            ActDate = row["Дата акта"].AsDate(),
            NormativeDocuments = Col(row, "Выполнено в соответствии с"),
            DesignDocumentReferences = data["п6"].Text,
            NextWorks = Col(row, "Последующие работы"),
            AdditionalInfo = Col(row, "Дополнительные сведения"),
            CopiesCount = Col(row, "Кол-во экз."),
            Attachments = SplitAttachments(attachments),
            Signatories = signatories,
            OmitBlocksWhenEmpty = omit,
            ShortenSignatureNames = Yes(book.Named("ФИО_подписантов")),
        };
    }

    /// <summary>Legacy заменяет «; » на «;» + перевод строки: каждое приложение — отдельный пункт списка.</summary>
    internal static IReadOnlyList<string> SplitAttachments(string joined)
        => joined.Length == 0 ? [] : AttachmentSeparator.Split(joined).ToList();

    // «; » — разделитель групп в legacy; «;» + перевод строки — уже внутри значения «Мат_серт_перенос».
    private static readonly System.Text.RegularExpressions.Regex AttachmentSeparator = new(@";(?: |\r\n|\n|\r)");

    /// <summary>«[12] Иванов …» → «12».</summary>
    internal static string ExtractId(string value)
    {
        int close = value.IndexOf(']');
        return close < 0 ? string.Empty : value[..close].Replace("[", string.Empty).Trim();
    }

    private static IReadOnlyDictionary<string, XlsxValue> FindById(
        IReadOnlyList<IReadOnlyDictionary<string, XlsxValue>> rows, int id, string table)
        => rows.FirstOrDefault(r => r["id"].Number == id)
           ?? throw new KeyNotFoundException($"В таблице {table} нет строки с id = {id}");

    private static int Count(IReadOnlyList<IReadOnlyDictionary<string, XlsxValue>> rows, int id)
        => rows.Count(r => r["id"].Number == id);

    private static string Col(IReadOnlyDictionary<string, XlsxValue> row, string column)
        => row.TryGetValue(column, out var v) ? v.Text : throw new KeyNotFoundException($"Нет колонки «{column}»");

    private static bool Yes(XlsxValue v) => string.Equals(v.Text.Trim(), "да", StringComparison.OrdinalIgnoreCase);
}
