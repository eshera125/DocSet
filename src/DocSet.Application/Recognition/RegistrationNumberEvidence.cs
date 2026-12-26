namespace DocSet.Application.Recognition;

public sealed record NumberSearchRegion(int Page, PageRegion Region, int Rotation, bool Multiline);

public static class RegistrationNumberEvidence
{
    public static IReadOnlyList<NumberCandidate> Read(RecognizedKind kind, IReadOnlyList<RecognizedPage> pages)
    {
        if (!RegistrationNumberParser.IsRegistration(kind)) return [];
        var candidates = new List<NumberCandidate>();
        foreach (var page in pages)
        {
            for (int index = 0; index < page.Blocks.Count; index++)
            {
                var current = page.Blocks[index];
                var previous = index > 0 ? page.Blocks[index - 1] : null;
                if (previous is not null && Neighbors(previous.Region, current.Region) &&
                    RegistrationNumberParser.IsOtherNumber(previous.Text) &&
                    !RegistrationNumberParser.HasRegistrationLabel(current.Text)) continue;
                Add(current.Text, index, current.Region, current.Confidence, "Строка документа");
                if (index + 1 < page.Blocks.Count && Neighbors(current.Region, page.Blocks[index + 1].Region) &&
                    (RegistrationNumberParser.LooksLikeRegistration(current.Text) ||
                     RegistrationNumberParser.HasRegistrationLabel(current.Text)))
                {
                    var next = page.Blocks[index + 1];
                    Add(current.Text + "\n" + next.Text, index,
                        current.Region is not null && next.Region is not null ? Union(current.Region, next.Region) : current.Region,
                        null, "Две соседние строки", allowLabelOnly: current.Text.TrimEnd().EndsWith(':') ||
                        current.Text.TrimEnd().EndsWith('№'));
                }
            }
            foreach (var reading in page.NumberReadings ?? [])
                Add(reading.Text, null, reading.Region, reading.Confidence, reading.Method, RecognitionProvider.LocalOcr);

            void Add(string text, int? block, PageRegion? region, OcrConfidence? confidence, string method,
                RecognitionProvider? origin = null, bool allowLabelOnly = true)
            {
                var parsed = RegistrationNumberParser.Find(text, kind);
                foreach (var number in parsed)
                    candidates.Add(new(number.Raw, number.Normalized, origin ?? page.Provider, new(page.Number, block, text),
                        region, confidence, $"{method}. {number.Basis}."));
                if (parsed.Count == 0 && allowLabelOnly && RegistrationNumberParser.ReadLabelled(text) is { } observed)
                    candidates.Add(new(observed, null, origin ?? page.Provider, new(page.Number, block, text), region, confidence,
                        $"{method}. Номер указан в подписанном поле, требуется сверка формата."));
            }
        }
        return candidates.Distinct().ToArray();
    }

    public static RecognizedField Resolve(RecognizedField field, IReadOnlyList<NumberCandidate> candidates)
    {
        var values = candidates.Where(candidate => candidate.Normalized is not null)
            .GroupBy(candidate => candidate.Normalized, StringComparer.Ordinal).ToArray();
        var distinct = candidates.Select(candidate => Key(candidate.Normalized ?? candidate.Raw)).Distinct(StringComparer.Ordinal).ToArray();
        if (values.Length == 1 && distinct.Length == 1)
        {
            var candidate = values[0].First();
            return new(Requisite.Number, candidate.Normalized, ValueState.Found, Verification.FormatValid,
                candidate.Source, candidate.Basis, candidates, field.RegistryChecks);
        }
        if (distinct.Length == 1)
        {
            var candidate = candidates[0];
            return new(Requisite.Number, candidate.Raw, ValueState.Found, Verification.Review, candidate.Source,
                candidate.Basis, candidates, field.RegistryChecks);
        }
        return field with
        {
            Value = null,
            Source = null,
            State = candidates.Count > 0 ? ValueState.Unreadable : field.State,
            Verification = Verification.Review,
            Note = candidates.Count > 0 ? "Найдены разные чтения номера. Выберите вариант после сверки с оригиналом." : field.Note,
            NumberCandidates = candidates
        };
    }

    public static IReadOnlyList<NumberSearchRegion> Locate(RecognizedKind kind, IReadOnlyList<RecognizedPage> pages)
    {
        var regions = new List<NumberSearchRegion>();
        foreach (var page in pages.Take(2))
        {
            var anchors = page.Blocks.Select((block, index) => (block, index)).Where(item => item.block.Region is not null &&
                !RegistrationNumberParser.IsOtherNumber(item.block.Text) &&
                (RegistrationNumberParser.HasRegistrationLabel(item.block.Text) ||
                 RegistrationNumberParser.LooksLikeRegistration(item.block.Text)))
                .OrderByDescending(item => RegistrationNumberParser.LooksLikeRegistration(item.block.Text))
                .ThenByDescending(item => RegistrationNumberParser.HasRegistrationLabel(item.block.Text)).Take(2);
            bool found = false;
            foreach (var (block, index) in anchors)
            {
                if (index > 0 && Neighbors(page.Blocks[index - 1].Region, block.Region) &&
                    RegistrationNumberParser.IsOtherNumber(page.Blocks[index - 1].Text) &&
                    !RegistrationNumberParser.HasRegistrationLabel(block.Text)) continue;
                var area = block.Region!;
                var next = page.Blocks.ElementAtOrDefault(index + 1);
                bool complete = RegistrationNumberParser.Find(block.Text, kind).Any(number => number.Normalized is not null);
                found |= complete;
                bool multiline = !complete && next?.Region is not null && Neighbors(area, next.Region) &&
                    !RegistrationNumberParser.IsOtherNumber(next.Text);
                if (multiline) area = Union(area, next!.Region!);
                regions.Add(new(page.Number, Expand(area, .045, .006), page.Rotation, multiline));
            }
            if (page.Number == 1 && RegistrationNumberParser.IsRegistration(kind) && !found && page.Rotation == 0)
            {
                var fallback = kind == RecognizedKind.Declaration ? new PageRegion(.38, .64, .57, .31) :
                    new PageRegion(.21, .08, .65, .16);
                regions.Add(new(page.Number, fallback, 0, true));
            }
        }
        return regions.Distinct().ToArray();
    }

    public static string Key(string value) => new(value.Normalize().ToUpperInvariant().Where(c => !char.IsWhiteSpace(c))
        .Select(c => c is '–' or '—' or '−' ? '-' : c).ToArray());

    private static bool Neighbors(PageRegion? first, PageRegion? second)
    {
        if (first is null || second is null) return true;
        // OCR отдаёт порядок чтения, координаты при повороте остаются на исходной странице.
        double horizontal = Math.Max(0, Math.Max(first.X, second.X) - Math.Min(first.X + first.Width, second.X + second.Width));
        double vertical = Math.Max(0, Math.Max(first.Y, second.Y) - Math.Min(first.Y + first.Height, second.Y + second.Height));
        return horizontal <= .035 && vertical <= .035;
    }

    private static PageRegion Union(PageRegion first, PageRegion second)
    {
        double x = Math.Min(first.X, second.X);
        double y = Math.Min(first.Y, second.Y);
        return new(x, y, Math.Max(first.X + first.Width, second.X + second.Width) - x,
            Math.Max(first.Y + first.Height, second.Y + second.Height) - y);
    }

    private static PageRegion Expand(PageRegion area, double horizontal, double vertical)
    {
        double x = Math.Max(0, area.X - horizontal);
        double y = Math.Max(0, area.Y - vertical);
        return new(x, y, Math.Min(1, area.X + area.Width + horizontal) - x,
            Math.Min(1, area.Y + area.Height + vertical) - y);
    }
}
