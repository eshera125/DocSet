using DocSet.Documents.Aosr;

namespace DocSet.Documents.Tests;

public sealed class AosrBookmarkMapTests
{
    private static AosrDocumentData Sample(Action<Dictionary<SignatoryRole, SignatoryInfo>>? people = null, IReadOnlySet<SignatoryRole>? omit = null)
    {
        var s = new Dictionary<SignatoryRole, SignatoryInfo>
        {
            [SignatoryRole.GeneralContractor] = new("Начальник участка", "ООО «Строитель»", "Петров Пётр Петрович", "приказ №1", null, null),
        };
        people?.Invoke(s);
        return new AosrDocumentData
        {
            ActNumber = "ОВ-1",
            ObjectName = "Объект",
            ObjectAddress = "Адрес",
            Customer = new OrganizationInfo("Заказчик", "ОГРН 1"),
            GeneralContractor = new OrganizationInfo("Генподрядчик", "ОГРН 2"),
            Designer = new OrganizationInfo("Проектировщик", "ОГРН 3"),
            WorkName = "Монтаж",
            NormativeDocuments = "СП 1",
            DesignDocumentReferences = "Шифр 1",
            ExecutiveSchemes = "Схема 1",
            TestReports = "Протокол 1",
            ActDate = new DateOnly(2026, 7, 2),
            Attachments = ["Схема 1", "", "Сертификат 1"],
            Signatories = s,
            OmitBlocksWhenEmpty = omit ?? new HashSet<SignatoryRole>(),
        };
    }

    [Theory]
    [InlineData("Иванов Иван Иванович", true, "Иванов И.И.")]
    [InlineData("Иванов И.И.", true, "Иванов И.И.")]
    [InlineData("Иванов Иван", true, "Иванов Иван")]
    [InlineData("Иванов Иван Иванович", false, "Иванов Иван Иванович")]
    public void SignatureName_Shortens_Like_Legacy(string full, bool shorten, string expected)
        => Assert.Equal(expected, AosrBookmarkMap.SignatureName(full, shorten));

    [Fact]
    public void SignatoryLine_Adds_Registry_And_Requisites_Only_When_Present()
    {
        Assert.Equal("Инженер ООО «А» Иванов И.И. приказ №5",
            AosrBookmarkMap.SignatoryLine(new("Инженер", "ООО «А»", "Иванов И.И.", "приказ №5", null, null)));
        Assert.Equal("Инженер ООО «А» Иванов И.И. приказ №5, НРС С-1. ОГРН 9",
            AosrBookmarkMap.SignatoryLine(new("Инженер", "ООО «А»", "Иванов И.И.", "приказ №5", "НРС С-1", "ОГРН 9")));
    }

    [Fact]
    public void Build_Joins_Values_Like_Legacy()
    {
        var b = AosrBookmarkMap.Build(Sample()).Bookmarks;

        Assert.Equal("Объект Адрес", b["Наименование_объекта"]);
        Assert.Equal("Заказчик. ОГРН 1", b["реквизиты_заказчика"]);
        Assert.Equal("СП 1;Шифр 1", b["выполнено_с"]);
        Assert.Equal("Схема 1; Протокол 1", b["Исполнительные_схемы"]);
        Assert.Equal("Схема 1;\nСертификат 1", b["Приложения"]);
        Assert.Equal("02", b["день_а"]);
        Assert.Equal("июля", b["месяц_а"]);
        Assert.Equal("2026", b["год_а"]);
        Assert.Equal(string.Empty, b["день_н"]);
        Assert.Equal("Петров П.П.", b["ФИО_Г"]);
        Assert.Equal("ООО «Строитель»", b["н_исполнителя"]);
    }

    [Fact]
    public void Contractor_Takes_Precedence_For_Executor()
    {
        var b = AosrBookmarkMap.Build(Sample(p => p[SignatoryRole.Contractor] = new("Прораб", "ООО «Подряд»", "Сидоров С.С.", "приказ", null, null))).Bookmarks;
        Assert.Equal("ООО «Подряд»", b["н_исполнителя"]);
    }

    [Fact]
    public void Empty_Role_Blocks_Removed_By_Setting_And_Other2_3_Always()
    {
        var keep = AosrBookmarkMap.Build(Sample()).RemoveTablesContainingBookmarks;
        Assert.Equal(new[] { "Должность_И2", "ФИО_И2", "Должность_И3", "ФИО_И3" }, keep);

        var omit = AosrBookmarkMap.Build(Sample(omit: new HashSet<SignatoryRole> { SignatoryRole.Designer, SignatoryRole.GeneralContractor }))
            .RemoveTablesContainingBookmarks;
        Assert.Contains("Должность_Пр", omit);
        Assert.DoesNotContain("Должность_Г", omit); // роль заполнена — блок остаётся
    }

    [Fact]
    public void Missing_Act_Date_Gives_Empty_Date_Parts()
    {
        var b = AosrBookmarkMap.Build(Sample() with { ActDate = null }).Bookmarks;
        Assert.Equal(string.Empty, b["день_а"]);
        Assert.Equal(string.Empty, b["месяц_а"]);
        Assert.Equal(string.Empty, b["год_а"]);
    }
}
