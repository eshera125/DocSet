using DocSet.Application.Recognition;

namespace DocSet.Application.Tests;

public sealed class DocumentPageSelectionTests
{
    private static readonly RecognitionSource Source = new("fixture.pdf", "fixture.pdf", "", 1);

    [Theory]
    [InlineData("СЕРТИФИКАТ СООТВЕТСТВИЯ", RecognizedKind.Certificate)]
    [InlineData("Декларация о соответствии", RecognizedKind.Declaration)]
    [InlineData("Паспорт", RecognizedKind.Passport)]
    [InlineData("Этикетка", RecognizedKind.Passport)]
    [InlineData("Руководство по эксплуатации", RecognizedKind.Manual)]
    [InlineData("Техническое описание", RecognizedKind.TechnicalDescription)]
    [InlineData("Отказное письмо", RecognizedKind.ExemptionLetter)]
    [InlineData("Схема монтажа", RecognizedKind.Other)]
    public void Classifies_primary_title(string title, RecognizedKind expected)
    {
        var group = Assert.Single(DocumentPageSelector.Select(Source, [Page(1, title)]).Groups);
        Assert.Equal(expected, group.Kind);
    }

    [Fact]
    public void Selects_title_and_acceptance_even_on_spread_with_appendix()
    {
        var result = DocumentPageSelector.Select(Source,
        [
            Page(1, "Паспорт", "Номер паспорта: П-34"),
            Page(2, "Технические характеристики"),
            Page(3, "Приложение 1", "Свидетельство о приёмке", "Дата приёмки 01.02.2026"),
            Page(4, "Приложение 2", "Дата оформления 02.01.2026")
        ]);
        Assert.Equal([1, 3], Assert.Single(result.Groups).SelectedPages);
        Assert.True(result.Assessments[3].Appendix);
        Assert.True(result.CanApplyToSingleCard);
    }

    [Fact]
    public void Multiple_passports_are_split_and_cannot_use_one_card()
    {
        var result = DocumentPageSelector.Select(Source,
        [
            Page(1, "Паспорт", "Номер паспорта: П-34", "Прибор зав. № 100815", "Дата выпуска 01.02.2026"),
            Page(2, "Технические характеристики"),
            Page(3, "Паспорт", "Номер паспорта: П-35", "Прибор зав. № 100816", "Дата выпуска 1999")
        ]);
        Assert.Equal([(1, 2), (3, 3)], result.Groups.Select(group => (group.FirstPage, group.LastPage)));
        Assert.Equal([1], result.Groups[0].SelectedPages);
        Assert.Equal([3], result.Groups[1].SelectedPages);
        Assert.False(result.CanApplyToSingleCard);
        Assert.All(result.Groups, group => Assert.Null(result.CloudRestriction(group)));
        Assert.NotNull(result.CloudRestriction(null));
    }

    [Fact]
    public void Multiple_acceptance_forms_on_one_page_are_ambiguous()
    {
        var result = DocumentPageSelector.Select(Source,
            [Page(1, "Паспорт", "Свидетельство о приёмке", "Свидетельство о приемке")]);
        Assert.True(result.PossibleOverlappingDocuments);
        Assert.False(result.CanApplyToSingleCard);
        Assert.NotNull(result.CloudRestriction(Assert.Single(result.Groups)));
    }

    [Fact]
    public void Different_registration_numbers_on_title_pages_separate_incomplete_certificates()
    {
        var result = DocumentPageSelector.Select(Source,
        [
            Page(1, "Сертификат соответствия", "Регистрационный номер: ЕАЭС RU С-RU.АБ12.В.12345/26",
                "Дата выдачи 01.02.2026", "Действует до 31.01.2029"),
            Page(2, "Сертификат соответствия", "Регистрационный номер: ЕАЭС RU С-RU.АБ12.В.12346/26")
        ]);
        Assert.Equal([(1, 1), (2, 2)], result.Groups.Select(group => (group.FirstPage, group.LastPage)));
        Assert.NotNull(result.CloudRestriction(null));
    }

    [Fact]
    public void Absence_of_text_is_not_absence_of_fields()
    {
        var unread = new RecognizedPage(2, RecognitionProvider.LocalOcr, [], Unreadable: true);
        var result = DocumentPageSelector.Select(Source, [Page(1, "Паспорт"), unread, Page(3, "Приложение 1")]);
        Assert.Contains(2, result.Groups[0].SelectedPages);
        Assert.Contains(Requisite.Date, result.Groups[0].MissingSignals);
        Assert.True(result.IncompleteSearch);
        Assert.False(result.CanApplyToSingleCard);
        Assert.True(DocumentPageSelector.Select(Source, [unread with { Number = 1 }]).CanApplyToSingleCard);
    }

    [Fact]
    public void Serial_is_not_a_document_number()
    {
        var result = DocumentPageSelector.Select(Source, [Page(1, "Паспорт", "Заводской номер: 101292", "Дата выпуска 12.2024")]);
        Assert.Contains(Requisite.Number, Assert.Single(result.Groups).MissingSignals);
        Assert.True(result.CanApplyToSingleCard);
    }

    [Fact]
    public void Selects_a_linked_validity_continuation_on_the_next_physical_page()
    {
        var result = DocumentPageSelector.Select(Source,
        [
            Page(1, "Сертификат соответствия", "Действует с 01.02.2026"),
            Page(2, "по 31.01.2029"),
            Page(3, "Иной текст")
        ]);
        Assert.Equal([1, 2], Assert.Single(result.Groups).SelectedPages);
        Assert.Contains(result.Assessments[1].Signals, signal => signal.Field == Requisite.Expiration);
    }

    [Fact]
    public void Separate_passport_covers_keep_acceptance_pages_in_their_own_groups()
    {
        var result = DocumentPageSelector.Select(Source,
        [
            Page(1, "Паспорт", "ТЕСТ.123456.010 ПС"),
            Page(2, "Свидетельство о приёмке", "Дата приёмки 01.02.2026"),
            Page(3, "Паспорт", "ТЕСТ.123456.010 ПС"),
            Page(4, "Свидетельство о приёмке", "Дата приёмки 02.02.2026")
        ]);
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal([1, 2], result.Groups[0].SelectedPages);
        Assert.Equal([3, 4], result.Groups[1].SelectedPages);
    }

    private static RecognizedPage Page(int number, params string[] lines) =>
        new(number, RecognitionProvider.LocalPdfText, lines.Select(line => new TextBlock(line)).ToArray());
}
