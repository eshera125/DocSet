using DocSet.Application.Recognition;

namespace DocSet.Application.Tests;

public sealed class RegistrationNumberTests
{
    [Theory]
    [InlineData("EAЭC N RU Д-RU.PA01.B.\n00123/26", RecognizedKind.Declaration, "ЕАЭС N RU Д-RU.РА01.В.00123/26")]
    [InlineData("ТС № RU Д-CN.PA01.A.00123/18", RecognizedKind.Declaration, "ТС N RU Д-CN.РА01.А.00123/18")]
    [InlineData("РОСС RU C-СN.AБ02.B.12345/26", RecognizedKind.Certificate, "РОСС RU С-CN.АБ02.В.12345/26")]
    [InlineData("РОСС RU.HЕ06.H10101", RecognizedKind.Certificate, "РОСС RU.НЕ06.Н10101")]
    [InlineData("TC № BY Д-CN.AГ03.B.10101", RecognizedKind.Declaration, "ТС N BY Д-CN.АГ03.В.10101")]
    public void Resolves_script_by_normative_slot_and_preserves_reading(string raw, RecognizedKind kind, string expected)
    {
        var parsed = RegistrationNumberParser.Parse(raw, kind);
        Assert.Equal(raw, parsed?.Raw);
        Assert.Equal(expected, parsed?.Normalized);
    }

    [Theory]
    [InlineData("RU С-XX.АБ02.В.12345/26")]
    [InlineData("RU С-RU.QБ02.В.12345/26")]
    [InlineData("RU С-RU.АБ02.В.00000/26")]
    [InlineData("RU С-RU.АБ02.В.12О45/26")]
    public void Keeps_unknown_letters_codes_and_digits_for_review(string raw) =>
        Assert.Null(RegistrationNumberParser.Parse(raw, RecognizedKind.Certificate)?.Normalized);

    [Fact]
    public void Joins_adjacent_blocks_and_does_not_read_replaced_certificate_or_form_number()
    {
        var top = new PageRegion(.25, .15, .55, .02);
        var bottom = new PageRegion(.27, .18, .49, .02);
        var pages = new RecognizedPage[]
        {
            new(1, RecognitionProvider.LocalOcr,
            [
                new("СЕРТИФИКАТ СООТВЕТСТВИЯ"), new("ЕАЭС RU С-RU.АБ02.В.", top), new("12345/26", bottom),
                new("Номер бланка 0055555"), new("Выдан взамен сертификата соответствия № ЕАЭС RU С-RU.АБ02.В.12344/25"),
                new("Протокол испытаний № RU С-RU.АБ02.В.00010/25")
            ])
        };
        var rules = new RequisiteRules();
        var field = rules.Extract(rules.Classify(pages), pages).Single(field => field.Field == Requisite.Number);
        Assert.Equal("ЕАЭС RU С-RU.АБ02.В.12345/26", field.Value);
        var candidate = Assert.Single(field.NumberCandidates!);
        Assert.Contains("\n", candidate.Raw);
        Assert.Equal(.15, candidate.Region?.Y);
    }

    [Fact]
    public void Passport_number_is_never_filled_from_factory_serial()
    {
        var rules = new RequisiteRules();
        var pages = new[] { new RecognizedPage(1, RecognitionProvider.LocalOcr,
            [new("Паспорт"), new("Заводской номер: 11256"), new("Паспорт № ПС-001")]) };
        Assert.Equal("ПС-001", rules.Extract(RecognizedKind.Passport, pages).Single(field => field.Field == Requisite.Number).Value);
        var serialOnly = pages[0] with { Blocks = pages[0].Blocks.Take(2).ToArray() };
        Assert.Null(rules.Extract(RecognizedKind.Passport, [serialOnly]).Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal(Verification.Invalid, rules.Validate(RecognizedKind.Passport, new(Requisite.Number,
            "Заводской номер 11256", ValueState.Found, Verification.Review)).Verification);
    }

    [Fact]
    public void Registry_number_and_validity_are_separate_for_each_reading()
    {
        const string first = "ЕАЭС RU С-RU.АБ02.В.12345/26";
        const string second = "ЕАЭС RU С-RU.АБ02.В.12346/26";
        var type = CertificateRegistryType.RosaccreditationCertificates;
        var local = new NumberCandidate(first, first, RecognitionProvider.LocalOcr, new(1, 1, first), null, null, "OCR");
        var vision = new NumberCandidate(second, second, RecognitionProvider.Ollama, new(1, null, second), null, null, "Изображение");
        var candidates = new[] { local, vision };
        var disputed = RegistrationNumberEvidence.Resolve(new(Requisite.Number, first, ValueState.Found, Verification.FormatValid), candidates);
        Assert.Null(disputed.Value);
        Assert.Equal(NumberReliability.Ambiguous, RosaccreditationRegistry.Reliability(local, candidates, []));
        var official = new CertificateRegistryRecord(first, "Учебный завод", "Заявитель", "Изделие", new(2026, 1, 1),
            new(2028, 1, 1), "Приостановлен", new("https://pub.fsa.gov.ru/rss/certificate/view/100"));
        var checkedAt = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.FromHours(3));
        var exact = RosaccreditationRegistry.Record(type, first, official, true, checkedAt);
        Assert.Equal(NumberReliability.RegistryConfirmed, RosaccreditationRegistry.Reliability(local, candidates, [exact]));
        Assert.Equal("Приостановлен", exact.Record?.CurrentStatus);
        Assert.Equal(NumberReliability.Ambiguous, RosaccreditationRegistry.Reliability(vision, candidates, [exact]));
        var similar = RosaccreditationRegistry.Record(type, second, official, true, checkedAt);
        Assert.Equal(NumberReliability.ProbableMatch, RosaccreditationRegistry.Reliability(vision, candidates, [similar]));
        var missing = RosaccreditationRegistry.Record(type, first, null, false, checkedAt);
        Assert.Null(missing.Record);
        Assert.Equal(NumberReliability.Review, RosaccreditationRegistry.Reliability(local, [local], [missing]));
        Assert.False(RosaccreditationRegistry.IsExact(first, first.Replace('В', 'B')));
        Assert.False(RosaccreditationRegistry.IsRecordUrl(type, new("https://pub.fsa.gov.ru.example/rss/certificate/view/100")));
    }
}
