using System.Text;
using System.Text.RegularExpressions;
using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

internal static class AutomaticLocalEvidence
{
    internal static RecognizedField BindLocalBlock(RecognizedField field, RecognizedPage page, RecognizedKind kind)
    {
        if (field is not { Verification: Verification.FormatValid, Source: { } source }) return field;
        if (field.StructuredDate is { Value: { } contextualValue, Meaning: { } contextualMeaning } contextualDate &&
            AutomaticDateContext.Check(page, source, contextualMeaning, contextualValue) is { } context)
        {
            bool confirmed = context.Evidence == LocalEvidence.Confirmed;
            return field with
            {
                Source = source with { Block = confirmed ? context.Source.Block : null, Context = context.Label },
                LocalSource = context.Source,
                LocalEvidence = context.Evidence,
                Verification = context.Evidence == LocalEvidence.Conflict ? Verification.Review : Verification.FormatValid,
                StructuredDate = contextualDate with { Block = confirmed ? context.Source.Block : null, NeedsReview = !confirmed },
                Note = context.Note
            };
        }
        if (field.StructuredDate is { Value: not null } contextual && source.Context is not null &&
            !AutomaticRequisiteSchema.FindDates(source.Quote, field.DependsOnValidFrom)
                .Any(candidate => candidate.Meaning == contextual.Meaning && candidate.Value == contextual.Value))
        {
            return field with
            {
                Verification = Verification.Invalid, Source = source with { Block = null }, LocalEvidence = null, LocalSource = null,
                StructuredDate = contextual with { Block = null, NeedsReview = true }, Note = AutomaticRequisiteSchema.MissingDateEvidence
            };
        }
        var blocks = page.Blocks;
        var texts = Enumerable.Range(0, blocks.Count).Select(index => (Index: index, Text: blocks[index].Text)).ToArray();
        var windows = texts.Concat(texts.SkipLast(1).Select(item =>
            (item.Index, Text: item.Text + "\n" + blocks[item.Index + 1].Text))).ToArray();
        string quote = Normalize(source.Quote);
        if (quote.Length == 0) return field with
        {
            Verification = Verification.Invalid, LocalEvidence = null, Note = "Цитата не содержит свидетельства."
        };
        var exact = texts.Where(item => ContainsQuote(item.Text)).ToArray();
        if (exact.Length == 0) exact = windows.Skip(texts.Length)
            .Where(item => ContainsQuote(item.Text)).ToArray();

        var strong = page.Unreadable ? [] : texts.Where(item => blocks[item.Index].Role != PageBlockRole.Footer &&
            blocks[item.Index].Confidence is not { Percent: < 65 }).ToArray();
        var evidence = field.Field switch
        {
            Requisite.Type => strong.Where(item => blocks[item.Index].Role == PageBlockRole.Heading || item.Index < 4)
                .Select(item => (item.Index, Kind: DocumentPageSelector.ClassifyHeading(item.Text.TrimStart('|', ' ', '¦'))))
                .Where(item => item.Kind != RecognizedKind.Other)
                .Select(item => (item.Index, item.Kind == kind, item.Kind != kind)).ToArray(),
            Requisite.Number => LocalNumbers(),
            _ => LocalDates()
        };
        int? conflict = evidence.Where(item => item.Item3).Select(item => (int?)item.Index).FirstOrDefault();
        int? block = conflict.HasValue ? null : exact.Length == 1 ? exact[0].Index :
            evidence.Where(item => item.Item2).Select(item => (int?)item.Index).FirstOrDefault();
        var check = conflict.HasValue ? LocalEvidence.Conflict : block.HasValue ? LocalEvidence.Confirmed :
            page.OcrFailed ? LocalEvidence.OcrError : LocalEvidence.NoConfirmation;
        return field with
        {
            Source = source with { Block = block },
            LocalEvidence = check,
            Verification = conflict.HasValue ? Verification.Review : Verification.FormatValid,
            LocalSource = (conflict ?? block) is { } localIndex ? new(page.Number, localIndex, blocks[localIndex].Text) : null,
            StructuredDate = field.StructuredDate is { } date
                ? date with { Block = block, NeedsReview = check != LocalEvidence.Confirmed } : null,
            Note = check switch
            {
                LocalEvidence.Conflict => "Локальное чтение содержит другое значение этого реквизита.",
                LocalEvidence.OcrError => "Ошибка локального OCR. Свидетельство Vision требует сверки.",
                LocalEvidence.NoConfirmation => "Локальное подтверждение отсутствует. Свидетельство Vision требует сверки.",
                _ => null
            }
        };

        bool ContainsQuote(string text)
        {
            return field.Field == Requisite.Number ? AutomaticRequisiteSchema.ContainsNumber(text, source.Quote) :
                Normalize(text).Contains(quote, StringComparison.Ordinal);
        }

        (int Index, bool Match, bool Conflict)[] LocalNumbers()
        {
            if (field.Value is not { } value || strong.Length == 0) return [];
            if (RegistrationNumberParser.IsRegistration(kind))
            {
                var localPage = page with { Blocks = strong.Select(item => blocks[item.Index]).ToArray(), NumberReadings = null };
                return RegistrationNumberEvidence.Read(kind, [localPage])
                    .Where(number => number.Normalized is not null && number.Source.Block is not null)
                    .Select(number => (strong[number.Source.Block!.Value].Index, number.Normalized == value,
                        number.Normalized != value)).ToArray();
            }
            bool designation = field.NumberCandidates?.FirstOrDefault()?.Basis == "designation";
            return strong.SelectMany(item => AutomaticRequisiteSchema.FindDocumentNumbers(item.Text, designation)
                .Select(number => (item.Index, Normalize(number) == Normalize(value), Normalize(number) != Normalize(value))))
                .ToArray();
        }

        (int Index, bool Match, bool Conflict)[] LocalDates()
        {
            if (field.StructuredDate is not { } date || strong.Length == 0) return [];
            var candidates = windows.Where(item => strong.Any(local => local.Index == item.Index) &&
                (item.Text == blocks[item.Index].Text || strong.Any(local => local.Index == item.Index + 1)))
                .SelectMany(item => AutomaticRequisiteSchema.FindDates(item.Text).Select(candidate => (item.Index, candidate)));
            return candidates.Where(item => item.candidate.Meaning == date.Meaning ||
                    date.Meaning is null && field.Field == Requisite.Date &&
                    item.candidate.Meaning is not (DocumentDateMeaning.ValidFrom or DocumentDateMeaning.Expiration))
                .Select(item => (item.Index, item.candidate.Value == date.Value,
                    date.Value is null || item.candidate.Value.IsAfter(date.Value) || date.Value.IsAfter(item.candidate.Value)))
                .ToArray();
        }
    }

    internal static string Normalize(string value, bool preserveSpaces = false)
    {
        const string latin = "ABCEHKMOPTXY";
        const string cyrillic = "АВСЕНКМОРТХУ";
        var result = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            if (character is '\u00ad' or '\u200b' || !preserveSpaces && char.IsWhiteSpace(character)) continue;
            char upper = char.ToUpperInvariant(character);
            int index = cyrillic.IndexOf(upper);
            result.Append(index >= 0 ? latin[index] : upper is '‐' or '‑' or '–' or '—' or '−' ? '-' : upper);
        }
        string normalized = result.ToString();
        return preserveSpaces
            ? Regex.Replace(Regex.Replace(normalized, @"\s*([./-])\s*", "$1"), @"\s+", " ").Trim()
            : normalized;
    }
}
