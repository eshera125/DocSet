using System.Globalization;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Domain.Acts.Aosr;

/// <summary>Реестры-приложения АОСР legacy. У каждого — свой XLSX-шаблон, свой состав строк и свой текст ссылки.</summary>
public enum AosrRegistryKind
{
    /// <summary>Реестр документов о качестве материалов (п. 3), шаблон «Приложения_материалы.xlsx».</summary>
    Materials,

    /// <summary>Реестр исполнительных схем и протоколов (п. 4), шаблон «Приложения_сх_протоколы.xlsx».</summary>
    Supporting,
}

/// <summary>Строка таблицы реестра (5 колонок шаблона: № п/п, 2-я и 3-я колонки, «Дата», «Кол. листов»).</summary>
public sealed record AosrRegistryRow(int Index, string Column2, string Column3, string Date, int Sheets);

/// <summary>
/// Один реестр конкретного акта: какой, под каким номером приложения, с какими строками.
/// <see cref="Title"/> — заголовок реестра; он же — ссылка на реестр в п. 3 / п. 4 и строка в «Приложениях» (как в legacy).
/// </summary>
public sealed record AosrRegistry(AosrRegistryKind Kind, int AppendixNumber, string Title, string TemplateFileName, IReadOnlyList<AosrRegistryRow> Rows);

/// <summary>Что попадает в реестр раздела и нужен ли он (для предпросмотра и проверки перед генерацией).</summary>
public sealed record AosrRegistryDecision(AosrRegistryKind Kind, int DocumentCount, int Threshold, bool Enabled)
{
    public bool IsRequired => AosrRegistries.IsRequired(DocumentCount, Threshold, Enabled);
}

/// <summary>
/// Реестры АОСР по legacy (VBA mod_03 FillAOSRData, modHelpers.createReestrMaterials/createReestrPril; Power Query
/// qПриложенияМатериалы, qПриложенияСхемыПротоколы, qПриложенияСхемы, qПриложенияПротоколы).
/// <para>
/// Общий механизм — одно правило решения <see cref="IsRequired"/> (документов больше порога при включённой настройке;
/// порог 5 — из формы АОСР 344/пр). Состав строк, шаблон, текст ссылки и нумерация — свои у каждого реестра.
/// </para>
/// <list type="bullet">
/// <item>Материалы: строка — документ материала (материал без выбранных документов — одна строка с названием).</item>
/// <item>Исполнительные схемы и протоколы — <b>один общий</b> реестр (как в legacy): считаются вместе.</item>
/// <item>Номер приложения: реестр материалов — № 1; реестр схем/протоколов — № 2, если есть реестр материалов, иначе № 1.</item>
/// </list>
/// </summary>
public static class AosrRegistries
{
    public const string MaterialsTitle = "Реестр документов, подтверждающих качество и безопасность материалов";
    public const string SupportingTitle = "Реестр документов, подтверждающих соответствие работ предъявляемым к ним требованиям";
    public const string MaterialsTemplate = "Приложения_материалы.xlsx";
    public const string SupportingTemplate = "Приложения_сх_протоколы.xlsx";

    /// <summary>Общее правило: реестр нужен, если документов больше порога и реестр раздела включён в настройках.</summary>
    public static bool IsRequired(int documentCount, int threshold, bool enabled) => enabled && documentCount > threshold;

    public static IReadOnlyList<AosrRegistryDecision> Decide(Act act, ObjectCatalog catalog)
    {
        var s = catalog.Site.Settings;
        return
        [
            new AosrRegistryDecision(AosrRegistryKind.Materials, MaterialRows(act, catalog).Count, s.RegistryThreshold, s.MaterialRegistryEnabled),
            new AosrRegistryDecision(AosrRegistryKind.Supporting, SupportingRows(act, catalog).Count, s.RegistryThreshold, s.AppendixRegistryEnabled),
        ];
    }

    /// <summary>Реестры, которые нужны акту, в порядке создания (с номерами приложений).</summary>
    public static IReadOnlyList<AosrRegistry> Plan(Act act, ObjectCatalog catalog)
    {
        var s = catalog.Site.Settings;
        var result = new List<AosrRegistry>();
        var materials = MaterialRows(act, catalog);
        if (IsRequired(materials.Count, s.RegistryThreshold, s.MaterialRegistryEnabled))
        {
            result.Add(new AosrRegistry(AosrRegistryKind.Materials, 1, MaterialsTitle, MaterialsTemplate, materials));
        }

        var supporting = SupportingRows(act, catalog);
        if (IsRequired(supporting.Count, s.RegistryThreshold, s.AppendixRegistryEnabled))
        {
            result.Add(new AosrRegistry(AosrRegistryKind.Supporting, result.Count + 1, SupportingTitle, SupportingTemplate, supporting));
        }

        return result;
    }

    /// <summary>
    /// Строки реестра материалов (qПриложенияМатериалы): материалы в порядке акта под итоговым названием акта
    /// (акт → объект → карточка), документы — общие, затем объектные;
    /// «Документ» = «Тип №номер» («№№» → «№»), дата — как введена, листов — пусто → 1.
    /// </summary>
    public static IReadOnlyList<AosrRegistryRow> MaterialRows(Act act, ObjectCatalog catalog)
    {
        var rows = new List<AosrRegistryRow>();
        foreach (var item in act.Materials)
        {
            if (catalog.Resolve(item) is not { } resolved)
            {
                continue;
            }

            var (name, documents) = resolved;

            if (documents.Count == 0)
            {
                rows.Add(new AosrRegistryRow(rows.Count + 1, name, string.Empty, string.Empty, 1));
                continue;
            }

            foreach (var d in documents)
            {
                string document = Combine(" №", d.Kind, d.Number).Replace("№№", "№", StringComparison.Ordinal);
                rows.Add(new AosrRegistryRow(rows.Count + 1, name, document, d.Dates.ForOutput(), d.SheetCount ?? 1));
            }
        }

        return rows;
    }

    /// <summary>
    /// Строки общего реестра схем и протоколов (qПриложенияСхемыПротоколы): группы в порядке приложений объекта,
    /// внутри группы — порядок акта; «Тип документа» = «Тип №номер», «Наименование» = название, дата dd.MM.yyyy, листов — пусто → 1.
    /// </summary>
    public static IReadOnlyList<AosrRegistryRow> SupportingRows(Act act, ObjectCatalog catalog)
    {
        var documents = act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>()
            .Where(d => d.Kind is SupportingDocumentKind.ExecutiveScheme or SupportingDocumentKind.TestReport).ToList();
        var order = catalog.Site.Settings.AppendixOrder;
        int Rank(SupportingDocument d)
        {
            var group = d.Kind == SupportingDocumentKind.TestReport ? AppendixGroup.TestReports : AppendixGroup.ExecutiveSchemes;
            int i = order.ToList().IndexOf(group);
            return i < 0 ? -1 : i;
        }

        var rows = new List<AosrRegistryRow>();
        foreach (var d in documents.Select((d, i) => (d, i)).OrderBy(x => Rank(x.d)).ThenBy(x => x.i).Select(x => x.d))
        {
            rows.Add(new AosrRegistryRow(
                rows.Count + 1,
                Combine(" №", d.TypeText, d.Number),
                d.Title,
                d.Date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? string.Empty,
                d.SheetCount ?? 1));
        }

        return rows;
    }

    private static string Combine(string delimiter, params string?[] parts)
        => string.Join(delimiter, parts.Where(p => !string.IsNullOrEmpty(p)));
}
