using DocSet.Application.Recognition;

namespace DocSet.Application.Tests;

public sealed class RecognitionRulesTests
{
    private readonly RequisiteRules _rules = new();

    [Fact]
    public void Recognizes_explicit_absence_but_keeps_unknown_and_unreadable_distinct()
    {
        var pages = new[] { Page("ПАСПОРТ", "Номер: б/н", "Дата: б/д", "Модель: X-120") };
        var fields = _rules.Extract(_rules.Classify(pages), pages);
        Assert.Contains(fields, field => field.Field == Requisite.Number && field.State == ValueState.Absent &&
            field.Value == "б/н" && field.Source?.Page == 1 && field.Verification == Verification.Review);
        Assert.Contains(fields, field => field.Field == Requisite.Date && field.State == ValueState.Absent && field.Value == "б/д");
        Assert.Contains(fields, field => field.Field == Requisite.Manufacturer && field.State == ValueState.NotFound);
        var damaged = _rules.Extract(RecognizedKind.Passport, [Page("ПАСПОРТ", "Номер: ?"), new(2, RecognitionProvider.LocalOcr, [], Unreadable: true)]);
        Assert.Contains(damaged, field => field.Field == Requisite.Number && field.State == ValueState.Unreadable && field.Value != "б/н");
        Assert.Contains(damaged, field => field.Field == Requisite.Date && field.State == ValueState.Unreadable && field.Value is null);
    }

    [Fact]
    public void Official_registration_requires_format_and_dates_are_validated()
    {
        var pages = new[] { Page("ДЕКЛАРАЦИЯ О СООТВЕТСТВИИ", "ЕАЭС N RU Д-RU.РА01.В.00001/24",
            "Срок действия с 29.02.2024 по 28.02.2029", "Изготовитель: Учебный завод") };
        var kind = _rules.Classify(pages);
        Assert.Equal(RecognizedKind.Declaration, kind);
        var fields = _rules.Extract(kind, pages).ToDictionary(field => field.Field);
        Assert.Equal("ЕАЭС N RU Д-RU.РА01.В.00001/24", fields[Requisite.Number].Value);
        Assert.Equal(Verification.FormatValid, fields[Requisite.Number].Verification);
        Assert.Equal("29.02.2024", fields[Requisite.Date].Value);
        Assert.Equal("28.02.2029", fields[Requisite.Expiration].Value);
        Assert.Equal(Verification.Invalid, _rules.Validate(kind, fields[Requisite.Date] with { Value = "31.02.2024" }).Verification);
        Assert.Equal(Verification.Invalid, _rules.Validate(kind, fields[Requisite.Number] with { Value = "ПА-О1?" }).Verification);
        Assert.Equal(Verification.Invalid, _rules.Validate(kind, fields[Requisite.Number] with { Value = "б/н" }).Verification);
    }

    [Fact]
    public void Proposed_numbered_pages_require_confirmation_and_conflicting_numbers_stay_separate()
    {
        RecognitionResult Result(int index, string number)
        {
            var pages = new[] { Page("ПАСПОРТ", "Номер: " + number) };
            return new(Guid.NewGuid(), new($"партия_стр{index}.png", $"партия_стр{index}.png", index.ToString(), 1),
                RecognizedKind.Passport, pages, _rules.Extract(RecognizedKind.Passport, pages), [], [], new());
        }
        var first = Result(1, "P-101");
        var second = Result(2, "P-101");
        var group = Assert.Single(PageGrouping.Propose([second, first]));
        Assert.True(group.ConfirmGrouping);
        Assert.Equal(new[] { first.Id, second.Id }, group.Sources.Select(item => item.Id));
        Assert.Equal(2, PageGrouping.Propose([first, Result(2, "P-200")]).Count);
    }

    private static RecognizedPage Page(params string[] lines) =>
        new(1, RecognitionProvider.LocalPdfText, lines.Select(line => new TextBlock(line)).ToArray());
}
