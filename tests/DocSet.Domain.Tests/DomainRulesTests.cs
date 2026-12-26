using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Domain.Tests;

/// <summary>Правила домена на вымышленных данных (персональных данных Golden Case здесь нет).</summary>
public sealed class DomainRulesTests
{
    private static readonly IReadOnlyList<string> LegacyMask = ["", ActNumberFields.Suffix, "(", ActNumberFields.Level1, ")", "", "-", ActNumberFields.Number, "", "", "", "", ""];

    [Fact]
    public void Final_Number_Follows_Mask_And_Skips_Empty_Parts()
    {
        var act = new Act { NumberBase = 2, NumberSuffix = "КАН", Level1 = "секции 3" };
        Assert.Equal("КАН(секции 3)-2", ActNumbering.FinalNumber(act, LegacyMask));

        act.Level1 = string.Empty;
        Assert.Equal("КАН()-2", ActNumbering.FinalNumber(act, LegacyMask));
        Assert.Equal("2", ActNumbering.FinalNumber(act, ObjectSettings.Default.NumberMask));
    }

    [Fact]
    public void Work_Title_Is_Trimmed_Like_Excel_And_Adds_Quantity()
    {
        var act = new Act { WorkName = "Монтаж  труб", Level1 = "секции 3", Elevation = "на 2-9 эт.", Axes = "в/о 3-4" };
        Assert.Equal("Монтаж труб секции 3 на 2-9 эт. в/о 3-4", ActWorkTitle.Build(act));

        act.Quantity = 12.5m;
        act.Unit = "м";
        Assert.Equal("Монтаж труб секции 3 на 2-9 эт. в/о 3-4 (12,5 м)", ActWorkTitle.Build(act));

        act.Quantity = 0;
        Assert.Equal("Монтаж труб секции 3 на 2-9 эт. в/о 3-4", ActWorkTitle.Build(act));
    }

    [Theory]
    [InlineData("Паспорт", "б/н", "б/д", "Паспорт № б/н б/д")]
    [InlineData("Сертификат", "RU.1", "19.09.2023 по 18.09.2026", "Сертификат № RU.1 от 19.09.2023 по 18.09.2026")]
    [InlineData("Письмо", "№ 5", "", "Письмо № 5")]
    [InlineData("Декларация", "", "03.2022", "Декларация от 03.2022")]
    public void Material_Document_Text_Follows_Legacy_Rules(string kind, string number, string date, string expected)
        => Assert.Equal(expected, AosrProjection.MaterialDocumentText(new MaterialDocument { Kind = kind, Number = number, DateText = date }));

    [Fact]
    public void Assignment_Suits_Role_Hint_And_Period()
    {
        var a = new PersonAssignment { ValidFrom = new DateOnly(2026, 1, 1), ValidTo = new DateOnly(2026, 6, 30), RoleHints = { SignatoryRole.Other1 } };
        Assert.True(a.Suits(SignatoryRole.Other3, new DateOnly(2026, 3, 1)));
        Assert.False(a.Suits(SignatoryRole.Other1, new DateOnly(2026, 7, 1)));
        Assert.False(a.Suits(SignatoryRole.GeneralContractor, new DateOnly(2026, 3, 1)));
        Assert.True(a.IsValidOn(null));
    }

    [Fact]
    public void Person_Assignments_Are_Separate_From_Person_And_Suggested_By_Role()
    {
        var site = new ObjectSite();
        var org1 = new Organization { Name = "ООО «Альфа»" };
        var org2 = new Organization { Name = "АО «Бета»" };
        var person = new Person { FullName = "Петров Пётр Петрович" };
        var asEngineer = new PersonAssignment { PersonId = person.Id, OrganizationId = org1.Id, Position = "Инженер", RoleHints = { SignatoryRole.GeneralContractorSupervisor } };
        var asDirector = new PersonAssignment { PersonId = person.Id, OrganizationId = org2.Id, Position = "Директор", RoleHints = { SignatoryRole.Other1 } };
        var catalog = Catalog(site, [org1, org2], [person], [asEngineer, asDirector]);

        var suggested = catalog.SuggestSignatories(SignatoryRole.Other2, null);
        Assert.Equal(asDirector.Id, suggested[0].Id);
        Assert.Equal(2, suggested.Count);
        Assert.Equal("Петров Пётр Петрович — Директор, АО «Бета»", catalog.AssignmentTitle(asDirector));
    }

    [Fact]
    public void Excluding_Material_Document_Affects_Only_This_Act()
    {
        var material = new Material { Name = "Сифон", Documents = { Doc("Паспорт", "1"), Doc("Сертификат", "2") } };
        var catalog = Catalog(new ObjectSite(), [], [], [], [material]);
        var act1 = new Act();
        var act2 = new Act();
        var all = material.Documents.Select(d => d.Id).ToList();
        act1.AddMaterial(material.Id, all);
        act2.AddMaterial(material.Id, all);
        act1.SetMaterialDocumentIncluded(material.Id, material.Documents[0].Id, false);

        string Text(Act a) => AosrProjection.Build(a, catalog).Materials;
        Assert.Equal("Сифон — Сертификат № 2", Text(act1));
        Assert.Equal("Сифон — Паспорт № 1, Сертификат № 2", Text(act2));
        Assert.Equal(2, material.Documents.Count);

        act1.SetMaterialDocumentIncluded(material.Id, material.Documents[1].Id, false);
        Assert.Equal("Сифон", Text(act1));
    }

    [Fact]
    public void Design_Documents_Group_By_Section_And_Organization()
    {
        DesignDocument D(string section, string sheets) => new() { Section = section, Sheets = sheets, OrganizationText = "ООО «П», ГИП Иванов" };
        var (p2, p6) = AosrProjection.DesignTexts([D("Р1", "1-2"), D("Р2", "5"), D("Р1", "7"), D("Р1", "7")]);
        Assert.Equal("Р1, л.1-2, 7, ООО «П», ГИП Иванов; Р2, л.5, ООО «П», ГИП Иванов", p2);
        Assert.Equal("Р1, л.1-2, 7; Р2, л.5", p6);
    }

    [Fact]
    public void Projection_Builds_Items_And_Attachments_In_Settings_Order()
    {
        var site = new ObjectSite
        {
            Settings = ObjectSettings.Default with
            {
                NumberMask = LegacyMask,
                AppendixOrder = [AppendixGroup.ExecutiveSchemes, AppendixGroup.MaterialCertificates, AppendixGroup.TestReports],
            },
        };
        var material = new Material { Name = "Труба", Documents = { Doc("Паспорт", "б/н", "б/д"), Doc("Сертификат", "1", "01.02.2024") } };
        var scheme = new SupportingDocument { Kind = SupportingDocumentKind.ExecutiveScheme, TypeText = "Исполнительная схема", Number = "К-1", Date = new DateOnly(2026, 7, 20), Title = "Монтаж" };
        var norm = new NormativeDocument { Designation = "СП 1.1", Title = "Правила" };
        var act = new Act
        {
            NumberBase = 1,
            NumberSuffix = "К",
            Level1 = "с1",
            WorkName = "Монтаж",
            SupportingDocumentIds = { scheme.Id },
            NormativeRefs = { new ActNormativeRef(norm.Id, norm.DisplayText), new ActNormativeRef(null, "Проект ППР") },
            ManualAppendices = "Фото",
        };
        act.AddMaterial(material.Id, material.Documents.Select(d => d.Id));
        var catalog = Catalog(site, [], [], [], [material], [scheme], [norm]);

        var t = AosrProjection.Build(act, catalog);
        Assert.Equal("К(с1)-1", t.ActNumber);
        Assert.Equal("Монтаж с1", t.WorkTitle);
        Assert.Equal("Труба — Паспорт № б/н б/д, Сертификат № 1 от 01.02.2024", t.Materials);
        Assert.Equal("Исполнительная схема №К-1 от 20.07.2026 - Монтаж", t.ExecutiveSchemes);
        Assert.Equal("СП 1.1 Правила; Проект ППР", t.NormativeDocuments);
        Assert.Equal(
            ["Исполнительная схема №К-1 от 20.07.2026 - Монтаж", "Труба — Паспорт № б/н б/д", "Труба — Сертификат № 1 от 01.02.2024", "Фото"],
            t.Attachments);
    }

    [Fact]
    public void Duplicate_Copies_Links_With_New_Id()
    {
        var act = new Act { WorkName = "Работа", DesignRefs = { new ActDesignRef(Guid.NewGuid(), true, false) } };
        act.SetSignatory(SignatoryRole.GeneralContractor, Guid.NewGuid());
        act.AddMaterial(Guid.NewGuid(), [Guid.NewGuid()]).DisplayNameOverride = "Для акта";

        var copy = act.Duplicate();
        Assert.NotEqual(act.Id, copy.Id);
        Assert.Equal(act.DesignRefs, copy.DesignRefs);
        Assert.Equal(act.Signatories, copy.Signatories);
        Assert.Equal(act.Materials[0].DocumentIds, copy.Materials[0].DocumentIds);
        Assert.Equal("Для акта", copy.Materials[0].DisplayNameOverride);
        copy.Materials[0].DocumentIds.Clear();
        Assert.Single(act.Materials[0].DocumentIds);
    }

    private static MaterialDocument Doc(string kind, string number, string date = "") => new() { Kind = kind, Number = number, DateText = date };

    private static ObjectCatalog Catalog(
        ObjectSite site,
        IEnumerable<Organization> orgs,
        IEnumerable<Person> persons,
        IEnumerable<PersonAssignment> assignments,
        IEnumerable<Material>? materials = null,
        IEnumerable<SupportingDocument>? supporting = null,
        IEnumerable<NormativeDocument>? normative = null)
    {
        // В тестах материал объекта получает тот же Id, что и карточка библиотеки (act.AddMaterial(material.Id)).
        var cards = (materials ?? []).ToList();
        return new(site, orgs, persons, assignments, cards, cards.Select(m => new ObjectMaterial { Id = m.Id, MaterialId = m.Id, ObjectId = site.Id }), supporting ?? [], [], normative ?? []);
    }
}
