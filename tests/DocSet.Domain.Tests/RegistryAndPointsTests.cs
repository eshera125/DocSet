using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Domain.Tests;

/// <summary>
/// Фаза 1D: граница реестров (5 → в акте, 6 → реестр) для документов материалов и для схем/протоколов, нумерация
/// приложений, порядок строк, названия материала (акт → объект → карточка), назначение РД в п. 2 / п. 6, состав п. 6.
/// Данные вымышленные.
/// </summary>
public sealed class RegistryAndPointsTests
{
    // ===== Материалы: граница 5 / 6 =====

    [Theory]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(40, true)]
    public void Material_Documents_Up_To_Five_Go_Into_Point3_Six_And_More_Into_Registry(int documents, bool registry)
    {
        var (catalog, act) = WithMaterialDocuments(documents);
        var texts = AosrProjection.Build(act, catalog);

        Assert.Equal(registry, texts.Registries.Any(r => r.Kind == AosrRegistryKind.Materials));
        if (registry)
        {
            Assert.Equal(AosrRegistries.MaterialsTitle, texts.Materials);
            Assert.Contains(AosrRegistries.MaterialsTitle, texts.Attachments);
            var reg = Assert.Single(texts.Registries);
            Assert.Equal(1, reg.AppendixNumber);
            Assert.Equal(documents, reg.Rows.Count); // без потерь
            Assert.Equal(Enumerable.Range(1, documents), reg.Rows.Select(r => r.Index));
            Assert.Equal(Enumerable.Range(1, documents).Select(i => $"Сертификат соответствия №RU.{i}"), reg.Rows.Select(r => r.Column3)); // порядок библиотеки
        }
        else
        {
            Assert.StartsWith("Кабель — Сертификат соответствия № RU.1", texts.Materials, StringComparison.Ordinal);
            Assert.DoesNotContain(AosrRegistries.MaterialsTitle, texts.Attachments);
            Assert.Empty(texts.Registries);
        }
    }

    [Fact]
    public void Registry_Counts_Only_Documents_Selected_In_This_Act()
    {
        var (catalog, act) = WithMaterialDocuments(7);
        Assert.Single(AosrRegistries.Plan(act, catalog));
        var item = act.Materials[0];
        foreach (var id in item.DocumentIds.Take(2).ToList())
        {
            act.SetMaterialDocumentIncluded(item.ObjectMaterialId, id, false);
        }

        Assert.Empty(AosrRegistries.Plan(act, catalog)); // 5 выбранных из 7 — снова в п. 3
        Assert.Equal(7, catalog.Material(catalog.ObjectMaterials[0].MaterialId)!.Documents.Count); // библиотека не тронута
    }

    [Fact]
    public void Registry_Row_Format_Follows_Legacy_Query()
    {
        var card = new Material { Name = "Труба", Documents = { Doc("Паспорт", "б/н", "б/д", null), Doc("Письмо", "№ 12", "01.02.2024", 3) } };
        var (catalog, act) = Build([card]);
        var rows = AosrRegistries.MaterialRows(act, catalog);
        Assert.Equal(new AosrRegistryRow(1, "Труба", "Паспорт №б/н", "б/д", 1), rows[0]);      // пустые листы → 1
        Assert.Equal(new AosrRegistryRow(2, "Труба", "Письмо № 12", "01.02.2024", 3), rows[1]); // «№№» → «№»
    }

    [Fact]
    public void Material_Name_In_Act_Is_Override_Then_Object_Name_Then_Canonical()
    {
        var card = new Material { Name = "Труба гофрированная ДУ20 DKC", Documents = { Doc("Паспорт", "1", "", 1) } };
        var (catalog, act) = Build([card]);
        var om = catalog.ObjectMaterials[0];
        Assert.Equal("Труба гофрированная ДУ20 DKC — Паспорт № 1", AosrProjection.Build(act, catalog).Materials);

        om.DisplayName = "Труба гофр. д20";
        Assert.Equal("Труба гофр. д20 — Паспорт № 1", AosrProjection.Build(act, catalog).Materials);
        Assert.Equal("Труба гофрированная ДУ20 DKC", card.Name); // карточка не меняется

        act.Materials[0].DisplayNameOverride = "Труба Ø20 (для этого акта)";
        Assert.Equal("Труба Ø20 (для этого акта) — Паспорт № 1", AosrProjection.Build(act, catalog).Materials);
    }

    [Fact]
    public void Material_Without_Documents_Is_Printed_By_Name_And_Takes_One_Registry_Row()
    {
        var (catalog, act) = Build([new Material { Name = "Герметик" }]);
        Assert.Equal("Герметик", AosrProjection.Build(act, catalog).Materials);
        Assert.Equal([new AosrRegistryRow(1, "Герметик", string.Empty, string.Empty, 1)], AosrRegistries.MaterialRows(act, catalog));
    }

    [Fact]
    public void Shared_And_Object_Documents_Are_Both_Selectable_In_Order()
    {
        var card = new Material { Name = "Кабель", Documents = { Doc("Сертификат соответствия", "RU.1", "", 1) } };
        var (catalog, act) = Build([card]);
        var om = catalog.ObjectMaterials[0];
        var batch = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт партии", Number = "П-7" };
        om.Documents.Add(batch);
        Assert.Equal([card.Documents[0].Id, batch.Id], catalog.DocumentsOf(om).Select(d => d.Id));

        act.SetMaterialDocumentIncluded(om.Id, batch.Id, true);
        Assert.Equal("Кабель — Сертификат соответствия № RU.1, Паспорт партии № П-7", AosrProjection.Build(act, catalog).Materials);
    }

    // ===== Схемы и протоколы: один общий реестр legacy =====

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(5, 0, false)]
    [InlineData(6, 0, true)]
    [InlineData(3, 3, true)]   // legacy считает схемы и протоколы вместе
    [InlineData(4, 1, false)]
    [InlineData(60, 0, true)]
    public void Schemes_And_Test_Reports_Over_Five_Go_Into_Common_Registry(int schemes, int reports, bool registry)
    {
        var (catalog, act) = Build([]);
        for (int i = 1; i <= schemes; i++)
        {
            AddSupporting(catalog, act, SupportingDocumentKind.ExecutiveScheme, "ИС-" + i);
        }

        for (int i = 1; i <= reports; i++)
        {
            AddSupporting(catalog, act, SupportingDocumentKind.TestReport, "П-" + i);
        }

        var texts = AosrProjection.Build(act, catalog);
        Assert.Equal(registry, texts.Registries.Any(r => r.Kind == AosrRegistryKind.Supporting));
        if (registry)
        {
            Assert.Equal(AosrRegistries.SupportingTitle, texts.Point4);
            Assert.Equal(string.Empty, texts.TestReports);
            Assert.Contains(AosrRegistries.SupportingTitle, texts.Attachments);
            var rows = texts.Registries.Single().Rows;
            Assert.Equal(schemes + reports, rows.Count);
            Assert.Equal("Исполнительная схема №ИС-1", rows[0].Column2);
            Assert.Equal("20.07.2026", rows[0].Date);
        }
        else
        {
            Assert.Contains("Исполнительная схема №ИС-1 от 20.07.2026 - Схема ИС-1", texts.Point4, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Supporting_Registry_Is_Appendix_2_When_Materials_Registry_Exists_And_Groups_Follow_Appendix_Order()
    {
        var (catalog, act) = WithMaterialDocuments(6);
        AddSupporting(catalog, act, SupportingDocumentKind.TestReport, "П-1");
        for (int i = 1; i <= 5; i++)
        {
            AddSupporting(catalog, act, SupportingDocumentKind.ExecutiveScheme, "ИС-" + i);
        }

        var plan = AosrRegistries.Plan(act, catalog);
        Assert.Equal([(AosrRegistryKind.Materials, 1), (AosrRegistryKind.Supporting, 2)], plan.Select(r => (r.Kind, r.AppendixNumber)));
        // Порядок групп — как в настройке объекта (схемы раньше протоколов), внутри группы — порядок акта.
        Assert.Equal(["Исполнительная схема №ИС-1", "Исполнительная схема №ИС-5", "Протокол №П-1"],
            new[] { plan[1].Rows[0], plan[1].Rows[4], plan[1].Rows[5] }.Select(r => r.Column2));
    }

    [Fact]
    public void Registries_Can_Be_Disabled_In_Object_Settings()
    {
        var (catalog, act) = WithMaterialDocuments(8, ObjectSettings.Default with { MaterialRegistryEnabled = false });
        Assert.Empty(AosrRegistries.Plan(act, catalog));
        Assert.Contains("RU.8", AosrProjection.Build(act, catalog).Materials, StringComparison.Ordinal);
    }

    // ===== РД в п. 2 и п. 6, состав п. 6 =====

    [Fact]
    public void Design_Document_Can_Be_In_Point2_Only_Point6_Only_Or_Both()
    {
        var rd = new DesignDocument { Section = "1234-ЭОМ", Sheets = "1-5", OrganizationText = "ООО «П»" };
        var (catalog, act) = Build([], design: [rd]);

        act.AddDesign(rd.Id, inPoint2: true, inPoint6: false);
        var t = AosrProjection.Build(act, catalog);
        Assert.Equal("1234-ЭОМ, л.1-5, ООО «П»", t.DesignDocumentation);
        Assert.Equal(string.Empty, t.DesignReferences);

        act.SetDesignPurpose(rd.Id, inPoint2: false, inPoint6: true);
        t = AosrProjection.Build(act, catalog);
        Assert.Equal(string.Empty, t.DesignDocumentation);
        Assert.Equal("1234-ЭОМ, л.1-5", t.DesignReferences);

        act.SetDesignPurpose(rd.Id, inPoint2: true);
        t = AosrProjection.Build(act, catalog);
        Assert.Equal("1234-ЭОМ, л.1-5, ООО «П»", t.DesignDocumentation);
        Assert.Equal("1234-ЭОМ, л.1-5", t.DesignReferences);
        Assert.Single(catalog.DesignDocuments); // одна запись РД, без копий
    }

    [Fact]
    public void Point6_Is_Normative_Then_Design_Separated_Like_Legacy()
    {
        var rd = new DesignDocument { Section = "1234-КР", Sheets = "3" };
        var (catalog, act) = Build([], design: [rd]);

        act.NormativeRefs.Add(new ActNormativeRef(null, "СП 70.13330.2012 Несущие и ограждающие конструкции"));
        act.NormativeRefs.Add(new ActNormativeRef(null, "Технический регламент о безопасности зданий и сооружений"));
        Assert.Equal("СП 70.13330.2012 Несущие и ограждающие конструкции; Технический регламент о безопасности зданий и сооружений",
            AosrProjection.Build(act, catalog).Point6); // только НТД

        act.NormativeRefs.Clear();
        act.AddDesign(rd.Id, inPoint2: false, inPoint6: true);
        Assert.Equal("1234-КР, л.3", AosrProjection.Build(act, catalog).Point6); // только РД

        act.NormativeRefs.Add(new ActNormativeRef(null, "ГОСТ 1"));
        Assert.Equal("ГОСТ 1;1234-КР, л.3", AosrProjection.Build(act, catalog).Point6); // НТД и РД (legacy: «;» без пробела)
    }

    [Fact]
    public void Similar_Material_Cards_Are_Found_Without_Fuzzy_Matching()
    {
        var a = new Material { Name = "Труба гофрированная ДУ20", Manufacturer = "DKC" };
        var b = new Material { Name = "Кабель ВВГнг 3х2,5" };
        Assert.Equal([a], MaterialSearch.FindSimilar("труба гофрированная ду20", "DKC", [a, b]));
        Assert.Equal([a], MaterialSearch.FindSimilar("Труба гофрированная", string.Empty, [a, b]));
        Assert.Empty(MaterialSearch.FindSimilar("Труба гофр. д20", string.Empty, [a, b])); // разные слова — не «похоже»
        Assert.True(MaterialSearch.Matches("DKC 20", a.Name, a.Manufacturer)); // сценарий задания: «DKC 20» находит «…ДУ20 DKC»
        Assert.True(MaterialSearch.Matches("dkc ду20", a.Name, a.Manufacturer));
    }

    [Fact]
    public void Appendix_Prints_Sheet_Count_Of_Each_Material_Document_Not_Point3()
    {
        // Один материал, два документа с разным числом листов, один — без числа листов.
        var card = new Material
        {
            Name = "Выключатель Etika",
            Documents = { Doc("Декларация о соответствии", "ЕАЭС N RU Д-1", "01.02.2026", 4), Doc("Паспорт", "б/н", "б/д", 2), Doc("Сертификат", "С-1", "", 1), Doc("Письмо", "7", "", null) },
        };
        var (catalog, act) = Build([card], ObjectSettings.Default with { SheetCountInAppendix = true, MaterialNamesInAppendix = false });

        var texts = AosrProjection.Build(act, catalog);

        Assert.Equal(
            ["Декларация о соответствии № ЕАЭС N RU Д-1 от 01.02.2026 на 4л.", "Паспорт № б/н б/д на 2л.", "Сертификат № С-1 на 1л.", "Письмо № 7"],
            texts.Attachments.Select(a => a.Trim()));
        Assert.DoesNotContain(" на ", texts.Materials, StringComparison.Ordinal); // п. 3 — без числа листов

        // С названиями материалов в приложениях — то же число листов у каждого документа.
        catalog.Site.Settings = catalog.Site.Settings with { MaterialNamesInAppendix = true };
        Assert.Contains("Выключатель Etika — Паспорт № б/н б/д на 2л.", AosrProjection.Build(act, catalog).Attachments.Select(a => a.Trim()));

        // Настройка объекта выключена — как у схем, число листов не печатается.
        catalog.Site.Settings = catalog.Site.Settings with { SheetCountInAppendix = false };
        Assert.DoesNotContain(AosrProjection.Build(act, catalog).Attachments, a => a.Contains(" на ", StringComparison.Ordinal));
    }

    private static MaterialDocument Doc(string kind, string number, string date, int? sheets)
        => new() { Scope = MaterialDocumentScope.Shared, Kind = kind, Number = number, DateText = date, SheetCount = sheets };

    private static (ObjectCatalog Catalog, Act Act) WithMaterialDocuments(int count, ObjectSettings? settings = null)
    {
        var card = new Material { Name = "Кабель" };
        for (int i = 1; i <= count; i++)
        {
            card.Documents.Add(Doc("Сертификат соответствия", "RU." + i, "01.01.2026", 1));
        }

        return Build([card], settings);
    }

    private static (ObjectCatalog Catalog, Act Act) Build(IReadOnlyList<Material> cards, ObjectSettings? settings = null, IReadOnlyList<DesignDocument>? design = null)
    {
        var site = new ObjectSite { Settings = settings ?? ObjectSettings.Default };
        var oms = cards.Select((c, i) => new ObjectMaterial { ObjectId = site.Id, MaterialId = c.Id, LegacyId = i + 1 }).ToList();
        var catalog = new ObjectCatalog(site, [], [], [], cards, oms, [], design ?? [], []);
        var act = new Act { NumberBase = 1, WorkName = "Монтаж" };
        foreach (var om in oms)
        {
            act.AddMaterial(om.Id, catalog.DocumentsOf(om).Select(d => d.Id));
        }

        return (catalog, act);
    }

    private static void AddSupporting(ObjectCatalog catalog, Act act, SupportingDocumentKind kind, string number)
    {
        var d = new SupportingDocument
        {
            Kind = kind,
            TypeText = kind == SupportingDocumentKind.ExecutiveScheme ? "Исполнительная схема" : "Протокол",
            Number = number,
            Date = new DateOnly(2026, 7, 20),
            Title = "Схема " + number,
        };
        catalog.AddSupportingDocument(d);
        act.SupportingDocumentIds.Add(d.Id);
    }
}
