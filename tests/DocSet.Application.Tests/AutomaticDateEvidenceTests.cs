using System.Text.Json;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Tests;

public sealed class AutomaticDateEvidenceTests
{
    [Fact]
    public void Declaration_registration_and_expiration_are_independent()
    {
        var result = Parse("declaration", "Декларация о соответствии",
            Date("2024-02-09", "registration", "Дата регистрации 09.02.2024; действует по 06.02.2029"),
            until: Date("2029-02-06", "expiration", "Дата регистрации 09.02.2024; действует по 06.02.2029"));
        Assert.Equal("09.02.2024", result[Requisite.Date].Value);
        Assert.Equal("06.02.2029", result[Requisite.Expiration].Value);
        Assert.Equal(ValueState.NotFound, result[Requisite.ValidFrom].State);
    }

    [Fact]
    public void Full_declaration_labels_identify_registration_and_end_without_inferring_start()
    {
        var fields = Parse("declaration", "Декларация о соответствии",
            Date("2024-02-09", "registration", "Дата регистрации декларации о соответствии: 09.02.2024"),
            until: Date("2029-02-06", "expiration",
                "Декларация о соответствии действительна с даты регистрации по 06.02.2029 включительно"));
        Assert.Equal("09.02.2024", fields[Requisite.Date].Value);
        Assert.Equal("06.02.2029", fields[Requisite.Expiration].Value);
        Assert.Null(fields[Requisite.ValidFrom].StructuredDate);
        Assert.Equal("Требуется сверка реквизитов (дата окончания действия).",
            MaterialDocumentCompleteness.MissingReason("Декларация о соответствии", "Д-123",
                new(fields[Requisite.Date].StructuredDate,
                    ValidUntil: fields[Requisite.Expiration].StructuredDate! with { NeedsReview = true })));
    }

    [Fact]
    public void Technical_designation_in_the_number_slot_keeps_its_own_meaning()
    {
        const string code = "АЦДР.426469.027 РЭ";
        var fields = Parse("manual", "Руководство по эксплуатации",
            number: new { page = 1, quote = code, value = code, meaning = "document" });
        Assert.Equal(code, fields[Requisite.Number].Value);
        Assert.Equal("designation", Assert.Single(fields[Requisite.Number].NumberCandidates!).Basis);
        var product = Parse("manual", "Руководство по эксплуатации", number:
            new { page = 1, quote = "АЦДР.426469.027", value = "АЦДР.426469.027", meaning = "document" });
        Assert.Equal(Verification.Invalid, product[Requisite.Number].Verification);
    }

    [Theory]
    [InlineData("passport", "Паспорт", "acceptance", "2026-03-17", "Дата приёмки «17» марта 2026", "«17» марта 2026", DocumentDatePrecision.Day)]
    [InlineData("passport", "Этикетка", "production", "2024-12", "Дата изготовления 12.2024", "12.2024", DocumentDatePrecision.Month)]
    [InlineData("technical_description", "Техническое описание", "edition", "2026", "Год издания 2026", "2026", DocumentDatePrecision.Year)]
    public void Preserves_original_spelling_and_precision(string kind, string title, string meaning, string value,
        string quote, string spelling, DocumentDatePrecision precision)
    {
        var result = Parse(kind, title, Date(value, meaning, quote));
        Assert.Equal(Verification.FormatValid, result[Requisite.Date].Verification);
        Assert.Equal(spelling, result[Requisite.Date].StructuredDate!.Original);
        Assert.Equal(precision, result[Requisite.Date].StructuredDate!.Value!.Precision);
        Assert.Null(result[Requisite.Expiration].StructuredDate);
    }

    [Theory]
    [InlineData("issue", "2029-02-06", "Дата выдачи 09.02.2024; действует по 06.02.2029")]
    [InlineData("issue", "2024-02-09", "Дата изготовления 09.02.2024")]
    [InlineData("issue", "2026-03", "Дата выдачи «17» марта 2026")]
    public void Rejects_the_wrong_label_or_precision(string meaning, string value, string quote)
    {
        var date = Parse("passport", "Паспорт", Date(value, meaning, quote))[Requisite.Date];
        Assert.Equal(Verification.Invalid, date.Verification);
        Assert.Equal(value, date.RawValue);
        Assert.Equal(quote, date.Source!.Quote);
    }

    [Fact]
    public void Certificate_supports_independent_bounds_on_different_pages()
    {
        const string begins = "Действует с 17.03.2026";
        const string ends = "по 16.03.2029";
        var pages = new[] { Page(1, "Сертификат соответствия", begins), Page(2, ends) };
        var fields = Parse("certificate", "Сертификат соответствия",
            from: Date("2026-03-17", "valid_from", begins), until: Date("2029-03-16", "expiration", ends, 2), pages: pages);
        Assert.Equal("17.03.2026", fields[Requisite.ValidFrom].Value);
        Assert.Equal("16.03.2029", fields[Requisite.Expiration].Value);
        Assert.Equal(2, fields[Requisite.Expiration].Source!.Page);
        Assert.Null(fields[Requisite.Date].Value);

        var unrelated = Parse("certificate", "Сертификат соответствия", from: Date("2026-03-17", "valid_from", begins),
            until: Date("2029-03-16", "expiration", ends, 2), pages: [pages[0], Page(2, "Иной контекст")]);
        Assert.Equal(Verification.Invalid, unrelated[Requisite.Expiration].Verification);
    }

    [Fact]
    public void Certificate_keeps_the_document_date_separate_from_a_split_validity_label()
    {
        const string period = "Срок действия с 17.03.2026";
        const string end = "по 16.03.2029";
        var fields = Parse("certificate", "Сертификат соответствия",
            Date("2026-03-17", "registration", period), from: Date("2026-03-17", "valid_from", period),
            until: Date("2029-03-16", "expiration", end),
            pages: [Page(1, "17.03.2026 We 16.03.2029", "Срок действия с")]);
        Assert.Equal(Verification.Invalid, fields[Requisite.Date].Verification);
        Assert.Equal("17.03.2026", fields[Requisite.ValidFrom].Value);
        Assert.Equal("16.03.2029", fields[Requisite.Expiration].Value);
        Assert.True(fields[Requisite.Expiration].DependsOnValidFrom);

        var withoutLink = Parse("certificate", "Сертификат соответствия",
            from: Date("2026-03-17", "valid_from", period), until: Date("2029-03-16", "expiration", end),
            pages: [Page(1, "17.03.2026", "Независимый реквизит 16.03.2029")]);
        Assert.Equal(Verification.Invalid, withoutLink[Requisite.Expiration].Verification);

        var completeQuote = Parse("certificate", "Сертификат соответствия", Date("2026-03-16", "issue", "Дата выдачи 16.03.2026"),
            from: Date("2026-03-17", "valid_from", period), until: Date("2029-03-16", "expiration", period + " " + end));
        Assert.Equal(DocumentDateMeaning.Issue, completeQuote[Requisite.Date].DateMeaning);
        Assert.Equal("16.03.2026", completeQuote[Requisite.Date].Value);
        Assert.Equal("17.03.2026", completeQuote[Requisite.ValidFrom].Value);
        Assert.Equal("16.03.2029", completeQuote[Requisite.Expiration].Value);
    }

    [Fact]
    public void Does_not_use_start_as_end_and_marks_reversed_bounds_for_review()
    {
        var fields = Parse("certificate", "Сертификат соответствия",
            from: Date("2026-03-17", "valid_from", "Действует с 17.03.2026"),
            until: Date("2026-03-17", "expiration", "Действует с 17.03.2026"));
        Assert.Equal(Verification.FormatValid, fields[Requisite.ValidFrom].Verification);
        Assert.Equal(Verification.Invalid, fields[Requisite.Expiration].Verification);

        var reversed = Parse("certificate", "Сертификат соответствия",
            from: Date("2026-03-17", "valid_from", "Действует с 17.03.2026"),
            until: Date("2025-03-17", "expiration", "Действует до 17.03.2025", 2), pages: [Page(1), Page(2)]);
        Assert.All(new[] { Requisite.ValidFrom, Requisite.Expiration }, key =>
        {
            Assert.Equal(Verification.Review, reversed[key].Verification);
            Assert.True(reversed[key].StructuredDate!.NeedsReview);
        });
    }

    [Theory]
    [InlineData("not_stated", "Срок действия не указан", ValueState.Absent)]
    [InlineData("not_applicable", "Срок действия не применим", ValueState.NotApplicable)]
    [InlineData("unreadable", "Действует до:", ValueState.Unreadable)]
    public void Absence_status_requires_label_and_evidence(string state, string quote, ValueState expected)
    {
        var fields = Parse("passport", "Паспорт", until: new { page = 1, quote, state });
        Assert.Equal(expected, fields[Requisite.Expiration].State);
        Assert.Null(fields[Requisite.Expiration].StructuredDate!.Value);
        Assert.Equal(ValueState.NotFound, fields[Requisite.ValidFrom].State);
    }

    [Fact]
    public void Validity_state_requires_a_statement_about_the_document()
    {
        var fields = Parse("certificate", "Сертификат соответствия",
            until: new { page = 1, state = "not_applicable", quote = "Срок действия на листе 2. Адрес: не применимо." });
        Assert.Equal(Verification.Invalid, fields[Requisite.Expiration].Verification);
        Assert.Null(fields[Requisite.Expiration].StructuredDate);
    }

    [Fact]
    public void Label_is_a_distinct_result_and_does_not_require_a_validity_end()
    {
        var fields = Parse("label", "Этикетка", number: new { page = 1, quote = "Номер этикетки: Э-123",
            value = "Э-123", meaning = "document" });
        Assert.Equal("Этикетка", fields[Requisite.Type].Value);
        Assert.Equal(Verification.FormatValid, fields[Requisite.Type].Verification);
        Assert.Null(MaterialDocumentCompleteness.MissingReason("Этикетка", null, MaterialDocumentDates.Empty));
        Assert.Null(MaterialDocumentCompleteness.MissingReason("Руководство по эксплуатации", null, MaterialDocumentDates.Empty));
    }

    [Fact]
    public void Registers_normalized_value_with_distinct_raw_reading_and_quote()
    {
        const string raw = "ЕАЭС N РU D-RU.PA01.B.00123/26";
        const string quote = "Регистрационный номер ЕАЭС N RU Д-RU.РА01.В.\n00123/26";
        var number = new { page = 1, quote, value = raw, meaning = "registration" };
        var field = Parse("declaration", "Декларация о соответствии", number: number)[Requisite.Number];
        Assert.Equal("ЕАЭС N RU Д-RU.РА01.В.00123/26", field.Value);
        Assert.Equal(raw, Assert.Single(field.NumberCandidates!).Raw);
        Assert.Equal(quote, field.Source!.Quote);
        foreach (string other in new[] { "Номер партии ", "Номер аттестата аккредитации ", "Взамен декларации " })
        {
            var rejected = Parse("declaration", "Декларация о соответствии",
                number: new { page = 1, quote = other + raw, value = raw, meaning = "registration" });
            Assert.Equal(Verification.Invalid, rejected[Requisite.Number].Verification);
        }
        Assert.Null(RegistrationNumberParser.Parse(raw.Replace("00123", "О0123"), RecognizedKind.Declaration)?.Normalized);
        Assert.Null(RegistrationNumberParser.Parse(raw.Replace("PA01", "P401"), RecognizedKind.Declaration)?.Normalized);
        Assert.Null(RegistrationNumberParser.Parse(raw.Replace("PA01", "PAO1"), RecognizedKind.Declaration)?.Normalized);
    }

    [Theory]
    [InlineData("ПС")]
    [InlineData("РЭ")]
    [InlineData("РЭП")]
    [InlineData("ЭТ")]
    [InlineData("ФО")]
    public void Recovers_the_full_document_designation_and_rechecks_history(string suffix)
    {
        const string stem = "ТЕСТ.123456.010";
        string quote = $"{stem} {suffix}";
        var newRead = Parse("passport", "Паспорт", number: new { page = 1, quote, value = stem, meaning = "designation" })[Requisite.Number];
        Assert.Equal(quote, newRead.Value);
        Assert.Equal(stem, newRead.RawValue);
        var saved = newRead with { Value = null, Verification = Verification.Invalid, State = ValueState.NotFound,
            Note = "Значение номера отсутствует в цитате." };
        Assert.Equal(quote, AutomaticRequisiteSchema.RecheckSavedNumber(saved, new HashSet<int> { 1 }, RecognizedKind.Passport).Value);
    }

    [Fact]
    public void Document_designation_and_serial_in_adjacent_clauses_are_independent()
    {
        const string designation = "ТЕСТ.123456.010 ПС";
        const string local = "Номер паспорта: " + designation + "; заводской номер 711023";
        var field = Parse("passport", "Паспорт", number: new { page = 1, quote = local,
            value = "ТЕСТ.123456.010", meaning = "document" })[Requisite.Number];
        Assert.Equal(designation, field.Value);
        Assert.Equal(designation, Assert.Single(AutomaticRequisiteSchema.FindDocumentNumbers(local, designation: true)));
        var serial = Parse("passport", "Паспорт", number: new { page = 1, quote = local,
            value = "711023", meaning = "document" })[Requisite.Number];
        Assert.Equal(Verification.Invalid, serial.Verification);
    }

    [Theory]
    [InlineData("Документ number: A-1234", "1234", "document")]
    [InlineData("Номер паспорта: А-1234.55", "А-1234", "document")]
    [InlineData("Номер паспорта: АК-01234", "К-01234", "document")]
    [InlineData("ТЕСТ.123456.010 ПС", "ТЕСТ.123456.01", "designation")]
    [InlineData("ТЕСТ.123456.010 ПС", "ТЕСТ.123456.010 РЭ", "designation")]
    [InlineData("Заводской номер: ТЕСТ.123456.010 ПС", "ТЕСТ.123456.010", "designation")]
    [InlineData("Обозначение изделия: ТЕСТ.123456.010 ПС", "ТЕСТ.123456.010", "designation")]
    public void Rejects_fragments_and_non_document_numbers(string quote, string value, string meaning)
    {
        var field = Parse("passport", "Паспорт", number: new { page = 1, quote, value, meaning })[Requisite.Number];
        Assert.Equal(Verification.Invalid, field.Verification);
    }

    [Fact]
    public void Combined_passport_uses_the_number_on_its_title_and_the_date_inside_acceptance()
    {
        const string cover = "Инструкция по эксплуатации и паспорт";
        const string designation = "ТЕСТ.123456.010 ПС";
        const string heading = "12 Свидетельство о приёмке";
        var pages = new[] { Page(1, cover, designation, "Заводской номер: 300018"), Page(2,
            "11 Свидетельство об упаковывании", "05.2026", heading, "Отметка ОТК", "27.05.2026") };
        var fields = Parse("manual", cover, Date("2026-05-27", "acceptance", "27.05.2026", 2), pages: pages,
            number: new { page = 1, quote = designation, value = "ТЕСТ.123456.010", meaning = "designation" });
        Assert.Equal("Паспорт", fields[Requisite.Type].Value);
        Assert.Equal(designation, fields[Requisite.Number].Value);
        Assert.Equal(LocalEvidence.Confirmed, fields[Requisite.Date].LocalEvidence);
        Assert.Equal(heading, fields[Requisite.Date].Source!.Context);
        Assert.Null(fields[Requisite.Expiration].StructuredDate);

        var packaging = Parse("passport", cover, Date("2026-05", "acceptance", "05.2026", 2), pages: pages)[Requisite.Date];
        Assert.Equal(LocalEvidence.Conflict, packaging.LocalEvidence);
        Assert.Equal(Verification.Review, packaging.Verification);
    }

    [Fact]
    public void Bare_date_cannot_borrow_a_heading_across_the_fold_or_across_a_new_section()
    {
        const string heading = "Свидетельство о приёмке";
        var right = new[] { new TextBlock("Свидетельство об упаковывании", new(.54, .15, .40, .03)),
            new("27.05.2026", new(.54, .25, .23, .03)) };
        var left = new[] { new TextBlock(heading, new(.07, .1, .30, .03)),
            new("Отметка контролёра ОТК", new(.07, .28, .30, .03)) };
        var spread = new RecognizedPage(2, RecognitionProvider.LocalOcr, [.. left, .. right]);
        var candidate = new { page = 2, quote = "27.05.2026", context = heading, value = "2026-05-27", meaning = "acceptance" };
        var field = Parse("passport", "Паспорт", candidate, pages: [Page(1, "Паспорт"), spread])[Requisite.Date];
        Assert.Equal(Verification.Invalid, field.Verification);
        field = Parse("passport", "Паспорт", candidate, pages:
            [Page(1, "Паспорт"), Page(2, heading, "13 Свидетельство об упаковывании", "27.05.2026")])[Requisite.Date];
        Assert.Equal(Verification.Invalid, field.Verification);
    }

    [Fact]
    public void Distinct_context_label_is_checked_against_adjacent_blocks()
    {
        var candidate = new { page = 1, quote = "05.2026", context = "Дата изготовления", value = "2026-05", meaning = "production" };
        var accepted = Parse("passport", "Паспорт", candidate, pages: [Page(1, "Паспорт", "Дата изготовления", "05.2026")])[Requisite.Date];
        Assert.Equal(LocalEvidence.Confirmed, accepted.LocalEvidence);
        Assert.Equal(DocumentDatePrecision.Month, accepted.DatePrecision);
        var rejected = Parse("passport", "Паспорт", candidate, pages:
            [Page(1, "Паспорт", "Дата изготовления", "Гарантийный талон", "05.2026")])[Requisite.Date];
        Assert.Equal(Verification.Invalid, rejected.Verification);
    }

    [Fact]
    public void Rotated_acceptance_stamp_with_a_garbled_year_keeps_the_review_flag()
    {
        var page = new RecognizedPage(2, RecognitionProvider.LocalOcr,
        [
            new("11 Свидетельство об упаковывании", new(.21, .55, .02, .35)),
            new("05.2026", new(.39, .64, .02, .16)),
            new("12 Свидетельство о приёмке", new(.46, .55, .02, .35)),
            new("Контролёр ОТК", new(.64, .58, .02, .30)),
            new("—/ 27 05 9096 1", new(.70, .63, .02, .26)),
            new("(число, месяц, год)", new(.73, .77, .02, .19))
        ], Rotation: 180);
        var field = Parse("passport", "Паспорт", Date("2026-05-27", "acceptance", "27. 05. 2026", 2),
            pages: [Page(1, "Паспорт"), page])[Requisite.Date];
        Assert.Equal("27.05.2026", field.Value);
        Assert.Equal(LocalEvidence.NoConfirmation, field.LocalEvidence);
        Assert.True(field.StructuredDate!.NeedsReview);
    }

    private static object Date(string value, string meaning, string quote, int page = 1) => new { page, quote, value, meaning };

    private static RecognizedPage Page(int page, params string[] blocks) =>
        new(page, RecognitionProvider.LocalPdfText, blocks.Select(text => new TextBlock(text)).ToArray());

    private static Dictionary<Requisite, RecognizedField> Parse(string type, string title, object? date = null,
        object? from = null, object? until = null, RecognizedPage[]? pages = null, object? number = null)
    {
        pages ??= [Page(1, title)];
        var json = JsonSerializer.Serialize(new { type, type_source = new { page = 1, quote = title }, number,
            date, valid_from = from, expiration = until, ambiguous = false });
        return AutomaticRequisiteSchema.Parse(json, pages.Select(page => page.Number).ToHashSet(), pages).Fields
            .ToDictionary(field => field.Field);
    }
}
