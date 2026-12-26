using System.Text.RegularExpressions;
using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

internal static partial class AutomaticDateContext
{
    internal sealed record MatchResult(LocalEvidence Evidence, FieldSource Source, string Label, string? Note = null);

    internal static bool HasAcceptanceSection(RecognizedPage page) => !page.Unreadable &&
        page.Blocks.Any(block => block.Role != PageBlockRole.Footer && block.Confidence is not { Percent: < 65 } &&
            block.Text.Split('\n').Any(line => AcceptanceHeading().IsMatch(line)));

    internal static MatchResult? Check(RecognizedPage page, FieldSource source, DocumentDateMeaning meaning, MaterialDateValue value)
    {
        if (page.Unreadable || source.Context is { } context &&
            SectionBoundary().IsMatch(context) && !AcceptanceHeading().IsMatch(context)) return null;
        var lines = page.Blocks.SelectMany((block, index) => block.Text.Split('\n')
            .Select(text => new Line(index, text.Trim(), block.Region)))
            .Where(line => line.Text.Length > 0 && page.Blocks[line.Block].Role != PageBlockRole.Footer &&
                page.Blocks[line.Block].Confidence is not { Percent: < 65 }).ToArray();
        if (lines.Length == 0) return null;
        var layout = new Layout(lines);
        var found = new List<(Line Line, Line Label, MaterialDateValue? Value)>();
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!line.Text.Any(char.IsDigit)) continue;
            var label = meaning == DocumentDateMeaning.Acceptance ? AcceptanceSection(i) : null;
            bool explicitLabel = false;
            if (label is null && i > 0 && source.Context is { } quotedLabel &&
                SameText(quotedLabel, lines[i - 1].Text) && layout.SameSide(lines[i - 1], line) &&
                layout.Near(lines[i - 1], line, .075) &&
                AutomaticRequisiteSchema.FindDates(quotedLabel + " " + source.Quote)
                    .Any(candidate => candidate.Meaning == meaning && candidate.Value == value))
            {
                label = lines[i - 1];
                explicitLabel = true;
            }
            if (label is null) continue;
            var labeled = AutomaticRequisiteSchema.FindDates(line.Text).ToArray();
            if (labeled.Length > 0)
            {
                found.AddRange(labeled.Where(candidate => candidate.Meaning == meaning)
                    .Select(candidate => (line, label, (MaterialDateValue?)candidate.Value)));
                continue;
            }
            if (UnrelatedLine().IsMatch(line.Text)) continue;
            bool dateCaption = !explicitLabel && lines.Skip(Math.Max(0, i - 2)).Take(5).Any(nearby =>
                layout.SameSide(line, nearby) && layout.Near(line, nearby, .055) && DateCaption().IsMatch(nearby.Text));
            foreach (var token in AutomaticRequisiteSchema.DateValues(line.Text))
            {
                if (explicitLabel || dateCaption || StandaloneDate(line.Text, token.Original))
                    found.Add((line, label, token.Value));
            }
            if (!dateCaption || StampedDate().Match(line.Text) is not { Success: true } stamp) continue;
            var stamped = MaterialDateValue.Parse($"{stamp.Groups["day"]}.{stamp.Groups["month"]}.{stamp.Groups["year"]}");
            if (stamped is not null)
                found.Add((line, label, stamped));
            else if (value is { Day: { } day, Month: { } month } &&
                int.Parse(stamp.Groups["day"].Value) == day && int.Parse(stamp.Groups["month"].Value) == month &&
                int.Parse(stamp.Groups["year"].Value) is < 1900 or > 2200 && layout.HasPositions &&
                lines.Skip(Math.Max(0, i - 5)).Take(6).Any(nearby => QualityControl().IsMatch(nearby.Text) &&
                    layout.SameSide(line, nearby) && layout.Near(nearby, line, .12)))
                found.Add((line, label, null));
        }

        var distinct = found.Select(candidate => candidate.Value).OfType<MaterialDateValue>().Distinct().ToArray();
        if (distinct.Length > 1 || distinct is [var other] && other != value)
        {
            var conflict = found.First(candidate => candidate.Value is not null && candidate.Value != value);
            return Result(conflict.Line, conflict.Label, LocalEvidence.Conflict,
                "В разделе найдена другая или конкурирующая дата. Сверьте её с оригиналом.");
        }
        if (distinct.Length == 1)
        {
            var exact = found.First(candidate => candidate.Value == value);
            return Result(exact.Line, exact.Label, LocalEvidence.Confirmed);
        }
        if (found is [(var lineWithStamp, var heading, null)])
            return Result(lineWithStamp, heading, LocalEvidence.NoConfirmation,
                "Раздел о приёмке и день с месяцем подтверждены. Сверьте год по штампу оригинала.");
        return null;

        Line? AcceptanceSection(int index)
        {
            var valueLine = lines[index];
            for (int before = index - 1; before >= 0; before--)
            {
                var candidate = lines[before];
                if (!layout.SameSide(candidate, valueLine)) continue;
                if (!layout.Near(candidate, valueLine, .38)) continue;
                if (AcceptanceHeading().IsMatch(candidate.Text)) return candidate;
                if (SectionBoundary().IsMatch(candidate.Text)) return null;
                if (!layout.HasPositions && index - before >= 16) return null;
            }
            return null;
        }

        MatchResult Result(Line line, Line label, LocalEvidence evidence, string? note = null) =>
            new(evidence, new(page.Number, line.Block, line.Text, label.Text), label.Text, note);
    }

    private static bool SameText(string left, string right) =>
        AutomaticLocalEvidence.Normalize(left) == AutomaticLocalEvidence.Normalize(right);

    private static bool StandaloneDate(string line, string date) =>
        line.Replace(date, "", StringComparison.Ordinal).Trim(' ', '\t', '.', ':', '«', '»', '(', ')') is "" or "г" ||
        QualityControl().IsMatch(line) && line.Length <= date.Length + 18;

    private sealed record Line(int Block, string Text, PageRegion? Region);

    private sealed class Layout
    {
        private readonly bool _vertical;
        private readonly bool _reverse;
        private readonly bool _spread;

        internal Layout(Line[] lines)
        {
            var boxes = lines.Where(line => line.Text.Count(char.IsLetter) >= 8).Select(line => line.Region)
                .OfType<PageRegion>().ToArray();
            HasPositions = boxes.Length >= 2;
            _vertical = boxes.Count(box => box.Height > box.Width * 2) > boxes.Length / 2;
            int sample = Math.Max(1, boxes.Length / 4);
            _reverse = HasPositions && boxes.Take(sample).Average(Along) > boxes.TakeLast(sample).Average(Along);
            _spread = boxes.Count(box => CrossEnd(box) < .52) >= 2 && boxes.Count(box => CrossStart(box) > .48) >= 2;
        }

        internal bool HasPositions { get; }

        internal bool SameSide(Line left, Line right)
        {
            if (!_spread) return true;
            return left.Region is { } a && right.Region is { } b && Side(a) is { } side && Side(b) == side;
        }

        internal bool Near(Line before, Line after, double distance)
        {
            if (before.Region is not { } a || after.Region is not { } b) return Math.Abs(before.Block - after.Block) <= 16;
            double gap = (_reverse ? -1 : 1) * (Along(b) - Along(a));
            return gap >= -.06 && gap <= distance;
        }

        private double Along(PageRegion box) => _vertical ? box.X + box.Width / 2 : box.Y + box.Height / 2;
        private double CrossStart(PageRegion box) => _vertical ? box.Y : box.X;
        private double CrossEnd(PageRegion box) => _vertical ? box.Y + box.Height : box.X + box.Width;
        private bool? Side(PageRegion box)
        {
            double center = (CrossStart(box) + CrossEnd(box)) / 2;
            return Math.Abs(center - .5) < .04 ? null : center > .5;
        }
    }

    [GeneratedRegex(@"^\s*(?:\d{1,2}[.)]?\s+)?свидетельство\s+о\s+при[её]мке\b(?!.*\.{4})", RegexOptions.IgnoreCase)]
    private static partial Regex AcceptanceHeading();
    [GeneratedRegex(@"^\s*(?:(?:\d{1,2}[.)]?\s+)?(?:свидетельство\s+о[б]?\s|приложение\b|примечание\b)|\d{1,2}[.)]?\s+(?=[А-ЯЁ]))", RegexOptions.IgnoreCase)]
    private static partial Regex SectionBoundary();
    [GeneratedRegex(@"число\s*[,./]?\s*месяц", RegexOptions.IgnoreCase)]
    private static partial Regex DateCaption();
    [GeneratedRegex(@"\b(?:ОТК|контрол[её]р)\b", RegexOptions.IgnoreCase)]
    private static partial Regex QualityControl();
    [GeneratedRegex(@"(?<!\d)(?<day>[0-3]?\d)[. /-]+(?<month>[01]?\d)[. /-]+(?<year>\d{4})(?!\d)")]
    private static partial Regex StampedDate();
    [GeneratedRegex(@"\b(?:поверк\w*|гаранти\w*|упаков\w*|срок\s+службы|заводской\s+номер|зав\.\s*номер|номер\s+партии|протокол\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnrelatedLine();
}
