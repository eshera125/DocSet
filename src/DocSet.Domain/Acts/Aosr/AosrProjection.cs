using System.Globalization;
using System.Text.RegularExpressions;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Domain.Acts.Aosr;

/// <summary>Тексты пунктов АОСР, вычисленные из данных акта и справочников. Не хранятся.</summary>
public sealed record AosrTexts(
    string ActNumber,
    string WorkTitle,
    string DesignDocumentation,
    string DesignReferences,
    string Materials,
    string ExecutiveSchemes,
    string TestReports,
    string NormativeDocuments,
    IReadOnlyList<string> Attachments,
    IReadOnlyList<AosrRegistry> Registries)
{
    /// <summary>п. 6 целиком, как в акте: НТД, затем разделы РД (legacy: Combine_Values(";", …)).</summary>
    public string Point6 => AosrProjection.Point6Text(NormativeDocuments, DesignReferences);

    /// <summary>п. 4 целиком: схемы, затем протоколы (или ссылка на реестр).</summary>
    public string Point4 => string.Join("; ", new[] { ExecutiveSchemes, TestReports }.Where(v => v.Length > 0));
}

/// <summary>
/// Проекция «акт → тексты пунктов» по правилам legacy Power Query (qБазаСертификатов, qМатериалыВАкте,
/// qСхемыВАкте, qПротоколыВАкте, qРДвАкте, qВсеДанныеВАкт) и VBA (mod_03 FillAOSRData, порядок приложений, разделители).
/// Особенности legacy сохранены: склейка уникальных значений, «№ » перед номером без «№», «от » перед датой,
/// начинающейся с 0–3, «на Nл.» по настройке, пустые части пропускаются. При реестре (> 5 документов) п. 3 / п. 4 и
/// соответствующая группа приложений заменяются заголовком реестра (<see cref="AosrRegistries"/>).
/// Отличия от legacy: материал без выбранных документов печатается одним названием; название материала —
/// итоговое для акта (акт → объект → карточка библиотеки); РД печатается в п. 2 и/или п. 6 по назначению в акте.
/// </summary>
public static class AosrProjection
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    // «; » — разделитель групп; «;» + перевод строки — внутри значения «Мат_серт_перенос».
    private static readonly Regex AttachmentSeparator = new(@";(?: |\r\n|\n|\r)", RegexOptions.Compiled);

    public static AosrTexts Build(Act act, ObjectCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(catalog);
        var settings = catalog.Site.Settings;

        var materials = act.Materials
            .Select(catalog.Resolve)
            .OfType<(string Name, IReadOnlyList<MaterialDocument> Documents)>()
            .Select(x => MaterialTexts(x.Name, x.Documents, settings.SheetCountInAppendix))
            .ToList();

        var registries = AosrRegistries.Plan(act, catalog);
        bool materialRegistry = registries.Any(r => r.Kind == AosrRegistryKind.Materials);
        bool supportingRegistry = registries.Any(r => r.Kind == AosrRegistryKind.Supporting);

        var supporting = act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>().ToList();
        string schemes = JoinUnique(supporting.Where(d => d.Kind == SupportingDocumentKind.ExecutiveScheme)
            .Select(d => SupportingText(d, settings.SheetCountInAppendix)), "; ");
        string tests = JoinUnique(supporting.Where(d => d.Kind == SupportingDocumentKind.TestReport)
            .Select(d => SupportingText(d, settings.SheetCountInAppendix)), "; ");
        if (supportingRegistry)
        {
            // mod_03: при реестре схем/протоколов п. 4 и место схем в приложениях — заголовок реестра, протоколы пусты.
            schemes = AosrRegistries.SupportingTitle;
            tests = string.Empty;
        }

        var (p2, p6) = DesignTexts(act.DesignRefs, catalog);

        string materialsWithCertificates;
        string attachmentMaterials;
        if (materialRegistry)
        {
            // mod_03: при реестре материалов п. 3 и группа материалов в приложениях — заголовок реестра.
            materialsWithCertificates = AosrRegistries.MaterialsTitle;
            attachmentMaterials = AosrRegistries.MaterialsTitle;
        }
        else
        {
            materialsWithCertificates = JoinUnique(materials.Select(m => m.MaterialWithCertificates), "; ");
            attachmentMaterials = settings.MaterialNamesInAppendix
                ? JoinUnique(materials.Select(m => m.MaterialCertificateLines), "; ")
                : JoinUnique(materials.Select(m => m.CertificateLines), ";\n");
        }

        var groups = new List<string>();
        foreach (var group in settings.AppendixOrder.Distinct())
        {
            string value = group switch
            {
                AppendixGroup.ExecutiveSchemes => schemes,
                AppendixGroup.MaterialCertificates => attachmentMaterials,
                AppendixGroup.TestReports => tests,
                _ => string.Empty,
            };
            if (value.Length > 0)
            {
                groups.Add(value);
            }
        }

        string other = JoinUnique(supporting.Where(d => d.Kind == SupportingDocumentKind.Other)
            .Select(d => SupportingText(d, settings.SheetCountInAppendix)), "; ");
        string joined = string.Join("; ", new[] { string.Join("; ", groups), other, act.ManualAppendices }.Where(s => s.Length > 0));
        var attachments = joined.Length == 0 ? [] : AttachmentSeparator.Split(joined).ToList();

        return new AosrTexts(
            ActNumbering.FinalNumber(act, settings.NumberMask),
            ActWorkTitle.Build(act),
            p2,
            p6,
            materialsWithCertificates,
            schemes,
            tests,
            string.Join("; ", act.NormativeRefs.Select(r => r.Text.Trim()).Where(t => t.Length > 0)),
            attachments,
            registries);
    }

    /// <summary>п. 6 целиком: НТД (и ручной текст), затем разделы РД — склейка непустых через «;» (legacy выполнено_с).</summary>
    public static string Point6Text(string normative, string designReferences)
        => string.Join(";", new[] { normative, designReferences }.Where(v => !string.IsNullOrEmpty(v)));

    /// <summary>Документ материала: «Тип № номер от дата» (qБазаСертификатов.серт_номер_дата).</summary>
    public static string MaterialDocumentText(MaterialDocument d)
    {
        string? date = NullIfEmpty(d.Dates.ForOutput(inSentence: true));
        string? number = NullIfEmpty(d.Number) is { } n && !n.Contains('№') ? "№ " + n : NullIfEmpty(d.Number);
        return Combine(" ", d.Kind, number, date);
    }

    /// <summary>Исполнительный документ: «Тип №номер от дата - название» [+ « на Nл.»] (т_Схемы.Сведено.3).</summary>
    public static string SupportingText(SupportingDocument d, bool withSheets)
    {
        string s = Combine(" №", d.TypeText, d.Number);
        s = Combine(" от ", s, d.Date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
        s = Combine(" - ", s, d.Title);
        return withSheets ? $"{s} на {(d.SheetCount ?? 1).ToString(Ru)}л." : s;
    }

    /// <summary>
    /// Документ материала в «Приложениях»: как в п. 3 и, если включено «число листов в приложениях» и число листов
    /// указано, « на Nл.» — в стиле схем (<see cref="SupportingText"/>). Неизвестное число листов не подставляется
    /// (отличие от legacy, где число листов документов материалов не выводилось вовсе).
    /// </summary>
    public static string MaterialAppendixText(MaterialDocument d, bool withSheets)
    {
        string text = MaterialDocumentText(d);
        return withSheets && d.SheetCount is { } n && text.Length > 0 ? $"{text} на {n.ToString(Ru)}л." : text;
    }

    /// <summary>Тексты одного материала акта (итоговое название + выбранные документы) — группа qБазаСертификатов.</summary>
    public static MaterialTexts MaterialTexts(string name, IReadOnlyList<MaterialDocument> documents, bool sheetsInAppendix = false)
    {
        var certificates = documents.Select(MaterialDocumentText).Select(NullIfEmpty).ToList();
        string commaList = JoinUnique(certificates, ", ");
        string lines = JoinUnique(documents.Select(d => NullIfEmpty(MaterialAppendixText(d, sheetsInAppendix))), ";\n");
        string materialLines = JoinUnique(documents.Select(d => name + " — " + MaterialAppendixText(d, sheetsInAppendix)), ";\n");
        if (documents.Count == 0)
        {
            materialLines = name;
        }

        return new MaterialTexts(
            name,
            commaList.Length == 0 ? name : $"{name} — {commaList}",
            lines,
            materialLines);
    }

    /// <summary>п. 2 и п. 6 из РД акта с учётом назначения записи (п. 2 / п. 6).</summary>
    public static (string Point2, string Point6) DesignTexts(IEnumerable<ActDesignRef> refs, ObjectCatalog catalog)
    {
        var list = refs.Select(r => (Ref: r, Doc: catalog.DesignDocument(r.DesignDocumentId))).Where(x => x.Doc is not null).ToList();
        string p2 = DesignTexts(list.Where(x => x.Ref.InPoint2).Select(x => x.Doc!)).Point2;
        string p6 = DesignTexts(list.Where(x => x.Ref.InPoint6).Select(x => x.Doc!)).Point6;
        return (p2, p6);
    }

    /// <summary>
    /// qРДвАкте: записи РД группируются по (раздел, организация); листы склеиваются через «, ».
    /// п. 2 — «раздел, л.листы, организация», п. 6 — «раздел, л.листы».
    /// </summary>
    public static (string Point2, string Point6) DesignTexts(IEnumerable<DesignDocument> refs)
    {
        var groups = new List<(string Section, string Org, List<string> Sheets)>();
        foreach (var d in refs)
        {
            var g = groups.FirstOrDefault(x => x.Section == d.PrintSection && x.Org == d.OrganizationText);
            if (g.Sheets is null)
            {
                g = (d.PrintSection, d.OrganizationText, []);
                groups.Add(g);
            }

            g.Sheets.Add(d.Sheets);
        }

        var item2 = new List<string>();
        var item6 = new List<string>();
        foreach (var (section, org, sheetList) in groups)
        {
            string sheets = JoinUnique(sheetList, ", ");
            string? sheetsPart = sheets.Length > 0 ? "л." + sheets : null;
            item2.Add(Combine(", ", section, sheetsPart, org));
            item6.Add(Combine(", ", section, sheetsPart));
        }

        return (JoinUnique(item2, "; "), JoinUnique(item6, "; "));
    }

    /// <summary>Text.Combine Power Query: пустые (null) части пропускаются.</summary>
    private static string Combine(string delimiter, params string?[] parts)
        => string.Join(delimiter, parts.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>concatAJ(…, isUnique = true): уникальные значения в порядке появления, пустые пропускаются.</summary>
    private static string JoinUnique(IEnumerable<string?> values, string delimiter)
        => string.Join(delimiter, values.Where(v => !string.IsNullOrEmpty(v)).Distinct(StringComparer.Ordinal));

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

/// <summary>Тексты материала: «Мат_серт» и переносы для приложений.</summary>
public sealed record MaterialTexts(
    string Name,
    string MaterialWithCertificates,
    string CertificateLines,
    string MaterialCertificateLines);
