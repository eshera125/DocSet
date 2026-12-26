using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

public sealed record PageRequisiteSignal(Requisite Field, int Strength, FieldSource Source, string Reason);
public sealed record PageAssessment(int Page, bool Appendix, bool Readable, RecognizedKind Heading,
    IReadOnlyList<PageRequisiteSignal> Signals);
public sealed record DocumentPageGroup(int FirstPage, int LastPage, RecognizedKind Kind, IReadOnlyList<int> SelectedPages,
    IReadOnlyList<Requisite> MissingSignals, bool IncludesUnreadPage, IReadOnlyDictionary<int, string> SelectionReasons);
public sealed record DocumentPageSelection(RecognitionSource Source, IReadOnlyList<RecognizedPage> Pages,
    IReadOnlyList<PageAssessment> Assessments, IReadOnlyList<DocumentPageGroup> Groups, bool IncompleteSearch,
    bool PossibleOverlappingDocuments)
{
    // Исторический порог J2.2 для сравнения локального отбора.
    public bool CanApplyToSingleCard => Groups.Count == 1 && !IncompleteSearch && !PossibleOverlappingDocuments &&
        (Pages.Count == 1 ? Groups[0].Kind != RecognizedKind.Other || Groups[0].IncludesUnreadPage :
            Groups[0].Kind != RecognizedKind.Other && !Groups[0].IncludesUnreadPage &&
            Groups[0].MissingSignals.All(requisite => requisite == Requisite.ValidFrom));

    public string? CloudRestriction(DocumentPageGroup? group, int maxPages = CloudProfile.PageLimit)
    {
        if (group is null) return "Выберите один экземпляр.";
        if (!Groups.Contains(group) || group.FirstPage < 1 || group.LastPage < group.FirstPage ||
            group.LastPage > Pages.Count || group.SelectedPages.Count == 0 ||
            group.SelectedPages.Distinct().Count() != group.SelectedPages.Count ||
            group.SelectedPages.Any(page => page < group.FirstPage || page > group.LastPage || Pages[page - 1].Number != page) ||
            Groups.Any(other => other != group && other.FirstPage <= group.LastPage && other.LastPage >= group.FirstPage))
            return "Границы экземпляра или физические листы не определены.";
        if (PossibleOverlappingDocuments && (Groups.Count == 1 ||
            Pages.Skip(group.FirstPage - 1).Take(group.LastPage - group.FirstPage + 1).Any(DocumentPageSelector.HasOverlappingPage)))
            return "На одном листе есть несколько экземпляров без границ областей.";
        if (group.Kind == RecognizedKind.Other && DocumentPageSelector.IsDrawing(Pages[group.FirstPage - 1]))
            return "Исполнительная схема или чертёж.";
        if (group.SelectedPages.Count > maxPages) return "Превышен лимит листов профиля.";
        return null;
    }
}

public sealed class DocumentPageSelector(IPdfTextExtractor pdfText, IPageImages images, IImageOcr ocr)
{
    private const int OcrBudget = 24;
    private const int AdditionalOcrBudget = 8;
    private static readonly RequisiteRules Rules = new();
    private static readonly PageStructureAnalyzer Structure = new();

    public async Task<DocumentPageSelection> PrepareAsync(string path, CancellationToken cancellationToken)
    {
        path = Path.GetFullPath(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".pdf" or ".jpg" or ".jpeg" or ".png"))
            throw new InvalidDataException("Выберите PDF, JPEG или PNG.");
        await using var file = File.OpenRead(path);
        if (file.Length is 0 or > RecognitionLimits.MaxFileBytes)
            throw new InvalidDataException("Поддерживаются файлы размером до 150 МБ.");
        var source = new RecognitionSource(path, Path.GetFileName(path),
            Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false)), file.Length);
        IReadOnlyList<RecognizedPage> layer = [];
        if (extension == ".pdf")
        {
            file.Position = 0;
            try { layer = pdfText.Read(file, cancellationToken); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) { }
        }
        using var raster = await images.OpenAsync(path, cancellationToken).ConfigureAwait(false);
        int count = raster.Count;
        if (count is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new InvalidDataException($"Поддерживаются файлы от 1 до {RecognitionLimits.MaxPagesPerFile} страниц.");
        var pages = Enumerable.Range(1, count).Select(page => layer.ElementAtOrDefault(page - 1) is
            { Unreadable: false, Blocks.Count: > 0 } text ? Structure.Analyze(text) :
            new RecognizedPage(page, RecognitionProvider.LocalPdfText, [], Unreadable: true)).ToArray();
        var candidates = SearchOrder(count).Where(page => pages[page - 1].Unreadable).ToArray();
        foreach (int page in candidates.Take(OcrBudget))
            await ScanAsync(page).ConfigureAwait(false);

        var firstPass = Select(source, pages);
        if (firstPass.Groups.Any(group => group.MissingSignals.Count > 0) || firstPass.Groups[0].Kind == RecognizedKind.Other)
            foreach (int page in candidates.Skip(OcrBudget).Take(AdditionalOcrBudget))
                await ScanAsync(page).ConfigureAwait(false);
        // Неполный текстовый слой может пропустить заголовок, записанный как изображение.
        if (firstPass.Groups[0].Kind == RecognizedKind.Other && pages[0] is { Provider: RecognitionProvider.LocalPdfText, Unreadable: false })
        {
            var original = pages[0];
            await ScanAsync(1).ConfigureAwait(false);
            if (Assess(pages[0], first: true).Heading == RecognizedKind.Other) pages[0] = original;
        }
        return Select(source, pages);

        async Task ScanAsync(int page)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var image = await raster.RenderAsync(page, cancellationToken).ConfigureAwait(false);
                pages[page - 1] = Structure.Analyze(await ocr.ReadAsync(image, page, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                pages[page - 1] = new(page, RecognitionProvider.LocalOcr, [],
                    "Локальный OCR недоступен.", Unreadable: true, OcrFailed: true);
            }
        }
    }

    private static IEnumerable<int> SearchOrder(int count) =>
        Enumerable.Range(1, count).OrderBy(page => Math.Min(page - 1, count - page)).ThenBy(page => page);

    private static string? TitleRegistration(PageAssessment assessment, RecognizedPage page)
    {
        if (!RegistrationNumberParser.IsRegistration(assessment.Heading) ||
            !assessment.Signals.Any(signal => signal.Field == Requisite.Type && signal.Strength == 100) ||
            !assessment.Signals.Any(signal => signal.Field == Requisite.Number && signal.Strength >= 75)) return null;
        var numbers = RegistrationNumberEvidence.Read(assessment.Heading, [page])
            .Select(candidate => candidate.Normalized).OfType<string>().Distinct().Take(2).ToArray();
        return numbers.Length == 1 ? numbers[0] : null;
    }

    public static DocumentPageSelection Select(RecognitionSource source, IReadOnlyList<RecognizedPage> pages)
    {
        if (pages.Count == 0 || pages.Where((page, index) => page.Number != index + 1).Any())
            throw new ArgumentException("Нужны страницы оригинала, последовательно пронумерованные с единицы.", nameof(pages));
        var assessments = pages.Select((page, index) => Assess(page, index == 0)).ToArray();
        var starts = new List<int> { 1 };
        RecognizedKind kind = GroupKind(assessments);
        string? serial = Serial(pages[0]);
        string? registrationNumber = TitleRegistration(assessments[0], pages[0]);
        bool seenPassportTitle = HasPassportDesignation(assessments[0]);
        for (int index = 1; index < assessments.Length; index++)
        {
            var next = assessments[index];
            if (next.Appendix) continue;
            string? nextSerial = Serial(pages[index]);
            bool newSerial = nextSerial is not null && nextSerial != serial;
            bool acceptance = pages[index].Blocks.Any(block => AcceptanceTitle.IsMatch(block.Text.Trim()));
            bool passportTitle = HasPassportDesignation(next);
            bool independentPassport = next.Heading == RecognizedKind.Passport &&
                next.Signals.Any(signal => signal.Field == Requisite.Type && signal.Strength == 100) &&
                (newSerial || passportTitle && seenPassportTitle || acceptance && next.Signals.Any(signal => signal.Field == Requisite.Number));
            bool differentSerial = newSerial && serial is not null &&
                kind is RecognizedKind.Passport or RecognizedKind.Manual;
            string? nextRegistration = TitleRegistration(next, pages[index]);
            bool completeRegistration = RegistrationNumberParser.IsRegistration(next.Heading) &&
                next.Signals.Any(signal => signal.Field == Requisite.Type && signal.Strength == 100) &&
                next.Signals.Any(signal => signal.Field == Requisite.Date && signal.Strength >= 75) &&
                next.Signals.Any(signal => signal.Field == Requisite.Expiration) &&
                next.Signals.Any(signal => signal.Field == Requisite.Number && signal.Strength >= 75);
            bool registration = registrationNumber is not null && nextRegistration is not null
                ? registrationNumber != nextRegistration : completeRegistration;
            if (independentPassport || registration || differentSerial)
            {
                starts.Add(next.Page);
                kind = next.Heading == RecognizedKind.Other ? kind : next.Heading;
                serial = nextSerial;
                registrationNumber = nextRegistration;
                seenPassportTitle = passportTitle;
            }
            else
            {
                serial ??= nextSerial;
                registrationNumber ??= nextRegistration;
                seenPassportTitle |= passportTitle;
            }
        }
        for (int index = 1; index < assessments.Length; index++)
        {
            if (starts.Contains(index + 1) || assessments[index].Appendix ||
                assessments[index].Signals.Any(signal => signal.Field == Requisite.Expiration)) continue;
            if (!pages[index - 1].Blocks.Where(block => block.Role != PageBlockRole.Footer).TakeLast(3)
                .Any(block => AutomaticRequisiteSchema.FindDates(block.Text).Any(date => date.Meaning == DocumentDateMeaning.ValidFrom)))
                continue;
            var evidence = RequisiteRules.Evidence([pages[index]]).Where(source => source.Block < 3).FirstOrDefault(source =>
                AutomaticRequisiteSchema.FindDates(source.Quote, allowContinuation: true)
                    .Any(date => date.Meaning == DocumentDateMeaning.Expiration));
            if (evidence is not null)
                assessments[index] = assessments[index] with
                {
                    Signals = [.. assessments[index].Signals,
                        new(Requisite.Expiration, 80, evidence, "Продолжение срока действия с предыдущего листа")]
                };
        }
        var groups = starts.Select((start, index) => Choose(assessments[(start - 1)..
            (index + 1 < starts.Count ? starts[index + 1] - 1 : assessments.Length)])).ToArray();
        bool overlapping = pages.Any(HasOverlappingPage);
        return new(source, pages, assessments, groups,
            pages.Count > 1 && assessments.Any(page => !page.Readable && !page.Appendix), overlapping);

        static bool HasPassportDesignation(PageAssessment page) => page.Heading == RecognizedKind.Passport &&
            page.Signals.Any(signal => signal.Field == Requisite.Type && signal.Strength == 100) &&
            page.Signals.Any(signal => signal.Field == Requisite.Number &&
                AutomaticRequisiteSchema.FindDocumentNumbers(signal.Source.Quote, designation: true).Any());
    }

    internal static bool HasOverlappingPage(RecognizedPage page)
    {
        var serials = page.Blocks.SelectMany(block => SerialPattern.Matches(block.Text))
            .Select(match => match.Groups[1].Value).Where(value => !StandardNumber.IsMatch(value));
        if (serials.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() > 1) return true;
        int forms = page.Blocks.Where(block => !IsContentsEntry(block)).SelectMany(block => block.Text.Split('\n'))
            .Count(line => AcceptanceTitle.IsMatch(line.Trim()));
        return forms > 1 || page.Blocks.SelectMany(block => RegistrationNumberParser.Find(block.Text))
            .Where(number => number.Normalized is not null).Select(number => number.Normalized).Distinct().Take(2).Count() > 1;

        bool IsContentsEntry(TextBlock block) => block.Region is { } box &&
            page.Blocks.Count(neighbor => neighbor.Region is { } region && Math.Abs(region.X - box.X) < .08 &&
                Math.Abs(region.Y - box.Y) < .10 && ContentsItem.IsMatch(neighbor.Text.Trim())) >= 2;
    }

    internal static bool IsDrawing(RecognizedPage page)
    {
        var lines = page.Blocks.SelectMany(block => block.Text.Split('\n')).Select(text => text.Trim()).ToArray();
        return lines.Any(line => DrawingTitle.IsMatch(line)) ||
            new[] { "Стадия", "Лист", "Листов" }.All(label => lines.Contains(label, StringComparer.OrdinalIgnoreCase));
    }

    private static string? Serial(RecognizedPage page) => page.Blocks.Select(block => SerialPattern.Match(block.Text))
        .FirstOrDefault(match => match.Success)?.Groups[1].Value.ToUpperInvariant();

    internal static IReadOnlyList<Requisite> Required(RecognizedKind kind) => RegistrationNumberParser.IsRegistration(kind)
        ? [Requisite.Type, Requisite.Number, Requisite.Date, Requisite.ValidFrom, Requisite.Expiration]
        : [Requisite.Type, Requisite.Number, Requisite.Date];

    private static RecognizedKind GroupKind(IEnumerable<PageAssessment> pages) =>
        pages.Where(page => page is { Appendix: false, Heading: not RecognizedKind.Other })
            .Select(page => page.Heading).FirstOrDefault();

    private static DocumentPageGroup Choose(PageAssessment[] group)
    {
        var kind = GroupKind(group);
        var main = group.Where(page => !page.Appendix).ToArray();
        if (main.Length == 0) main = [group[0]];
        var required = Required(kind);
        var best = required.ToDictionary(field => field, field => main.SelectMany(page => page.Signals)
            .Where(signal => signal.Field == field).Select(signal => signal.Strength).DefaultIfEmpty().Max());
        var candidates = main.Select(page =>
        {
            int mask = 0;
            int strength = 0;
            for (int i = 0; i < required.Count; i++)
            {
                var field = required[i];
                int score = page.Signals.Where(signal => signal.Field == field).Select(signal => signal.Strength)
                    .DefaultIfEmpty().Max();
                if (score == 0 || score < best[field] - 15) continue;
                mask |= 1 << i;
                strength += score;
            }
            return (page.Page, Mask: mask, Strength: strength);
        }).Where(page => page.Mask != 0).ToArray();

        // Динамический выбор по маске полей: сначала покрытие, затем число листов и сила подсказок.
        var plans = new Dictionary<int, (int[] Pages, int Strength)> { [0] = ([], 0) };
        foreach (var candidate in candidates)
            foreach (var (mask, plan) in plans.ToArray())
            {
                int coverage = mask | candidate.Mask;
                if (plan.Pages.Length == 3 || coverage == mask) continue;
                int size = plan.Pages.Length + 1;
                int strength = plan.Strength + candidate.Strength;
                if (plans.TryGetValue(coverage, out var current) &&
                    (current.Pages.Length < size || current.Pages.Length == size && current.Strength >= strength)) continue;
                plans[coverage] = ([.. plan.Pages, candidate.Page], strength);
            }
        var winner = plans.OrderByDescending(plan => System.Numerics.BitOperations.PopCount((uint)plan.Key))
            .ThenBy(plan => plan.Value.Pages.Length).ThenByDescending(plan => plan.Value.Strength).First();
        var selected = winner.Value.Pages;
        if (selected.Length == 0) selected = [main[0].Page];
        if (kind == RecognizedKind.TechnicalDescription && selected.Length < 3 && !selected.Contains(main[0].Page))
            selected = [main[0].Page, .. selected];
        var missing = required.Where((_, index) => (winner.Key & (1 << index)) == 0).ToArray();
        if (RegistrationNumberParser.IsRegistration(kind))
        {
            // Сигналы обеих дат полезны при отборе, но для начала периода достаточно одной из них.
            bool hasStart = !missing.Contains(Requisite.ValidFrom);
            missing = missing.Where(field => field != Requisite.ValidFrom && (field != Requisite.Date || !hasStart)).ToArray();
        }
        if (missing.Length > 0 && selected.Length < 3 &&
            main.FirstOrDefault(page => !page.Readable && !selected.Contains(page.Page)) is { } unreadable)
            selected = [.. selected, unreadable.Page];
        var reasons = selected.ToDictionary(page => page, page =>
        {
            var assessment = main.Single(item => item.Page == page);
            return kind == RecognizedKind.TechnicalDescription && page == main[0].Page && !winner.Value.Pages.Contains(page)
                ? "Первый лист технического описания для проверки титула." :
                !assessment.Readable ? "Резервный лист без пригодного текста." :
                assessment.Signals.Count == 0 ? "Первый лист. Локальных признаков реквизитов нет." :
                string.Join(", ", assessment.Signals.Select(signal => signal.Reason).Distinct(StringComparer.Ordinal));
        });
        return new(group[0].Page, group[^1].Page, kind, selected.Order().ToArray(), missing,
            main.Any(page => !page.Readable), reasons);
    }

    private static PageAssessment Assess(RecognizedPage page, bool first)
    {
        var lines = RequisiteRules.Evidence([page]).ToArray();
        bool OnTop(FieldSource line, double fraction, int fallback) => line.Block is { } index &&
            (page.Blocks[index].Region is { } box ? UprightY(box, page.Rotation) < fraction : index < fallback);
        var titleLines = lines.Where(line => OnTop(line, .32, 12)).Take(25).ToArray();
        bool acceptance = lines.Any(line => AcceptanceTitle.IsMatch(line.Quote));
        var title = lines.Select(line => (Line: line, Kind: ClassifyHeading(line.Quote.TrimStart('|', ' ', '¦'))))
            .FirstOrDefault(item => item.Kind != RecognizedKind.Other &&
                (OnTop(item.Line, .66, 20) || acceptance && item.Kind == RecognizedKind.Passport && PassportTitle.IsMatch(item.Line.Quote)));
        var kind = title.Kind;
        bool appendix = !first && titleLines.Any(line => AppendixPattern.IsMatch(line.Quote)) &&
            !acceptance;
        var signals = new List<PageRequisiteSignal>();
        if (title.Line is { } heading)
            signals.Add(new(Requisite.Type, 100, heading, "Заголовок документа"));
        else if (!appendix && Rules.Classify([page]) is var inferred && inferred != RecognizedKind.Other)
        {
            kind = inferred;
            signals.Add(new(Requisite.Type, 65, lines[0], "Тип по контексту и формату номера"));
        }
        foreach (var field in Rules.Extract(kind, [page]).Where(field => field.State == ValueState.Found))
        {
            if (field.Source is not { } evidence || field.Field is not (Requisite.Number or Requisite.Date or Requisite.Expiration))
                continue;
            if (field.Field == Requisite.Number && !RegistrationNumberParser.IsRegistration(kind) &&
                (RegistrationNumberParser.IsOtherNumber(evidence.Quote) || !NumberLabel.IsMatch(evidence.Quote))) continue;
            if (NoisePattern.IsMatch(evidence.Quote)) continue;
            signals.Add(new(field.Field, 85, evidence, "Значение связано с реквизитом"));
        }
        foreach (var line in lines)
        {
            if (NoisePattern.IsMatch(line.Quote)) continue;
            if ((NumberLabel.IsMatch(line.Quote) || AutomaticRequisiteSchema.FindDocumentNumbers(line.Quote, designation: true).Any()) &&
                !RegistrationNumberParser.IsOtherNumber(line.Quote))
                signals.Add(new(Requisite.Number, first && !RegistrationNumberParser.IsRegistration(kind) ? 92 : 65,
                    line, "Обозначение документа или метка номера"));
            if (DateLabel.IsMatch(line.Quote) || AcceptanceTitle.IsMatch(line.Quote) ||
                first && kind == RecognizedKind.Manual && EditionYear.IsMatch(line.Quote))
                signals.Add(new(Requisite.Date, DayOrYear.IsMatch(line.Quote) ? 85 : 78, line, "Дата или область оформления"));
            if (ExpirationLabel.IsMatch(line.Quote) && !ValidityStartOnly.IsMatch(line.Quote))
            {
                signals.Add(new(Requisite.Expiration, DayOrYear.IsMatch(line.Quote) ? 80 : 60, line, "Срок действия"));
                if (RegistrationNumberParser.IsRegistration(kind) && ValidFromLabel.IsMatch(line.Quote))
                    signals.Add(new(Requisite.Date, 76, line, "Начало срока действия"));
            }
            foreach (var date in AutomaticRequisiteSchema.FindDates(line.Quote))
            {
                if (date.Meaning == DocumentDateMeaning.ValidFrom)
                    signals.Add(new(Requisite.ValidFrom, 90, line, "Начало срока действия"));
                if (date.Meaning == DocumentDateMeaning.Expiration)
                    signals.Add(new(Requisite.Expiration, 90, line, "Окончание срока действия"));
            }
        }
        var best = signals.GroupBy(signal => signal.Field)
            .Select(values => values.OrderByDescending(signal => signal.Strength).First()).ToArray();
        return new(page.Number, appendix, !page.Unreadable && lines.Length > 0, kind, best);
    }

    private static double UprightY(PageRegion box, int rotation) => rotation switch
    {
        90 => box.X,
        180 => 1 - box.Y - box.Height,
        270 => 1 - box.X - box.Width,
        _ => box.Y
    };

    internal static RecognizedKind ClassifyHeading(string text)
    {
        if (PassportTitle.IsMatch(text) || IsCombinedPassportTitle(text) || IsLabelTitle(text)) return RecognizedKind.Passport;
        if (OfficialTitle.IsMatch(text))
            return text.Contains("деклара", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("declaration", StringComparison.OrdinalIgnoreCase)
                ? RecognizedKind.Declaration : RecognizedKind.Certificate;
        if (ManualTitle.IsMatch(text)) return RecognizedKind.Manual;
        if (TechnicalTitle.IsMatch(text)) return RecognizedKind.TechnicalDescription;
        if (ExemptionTitle.IsMatch(text)) return RecognizedKind.ExemptionLetter;
        return RecognizedKind.Other;
    }

    internal static bool IsLabelTitle(string text) => LabelTitle.IsMatch(text);
    internal static bool IsCombinedPassportTitle(string text) => CombinedPassportTitle.IsMatch(text.TrimStart('|', ' ', '¦'));

    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex PassportTitle = new(@"^(?:(?:технический\s+)?паспорт(?:\s+(?:изделия|на\s+кабельное\b.*|№.*))?\s*$|product passport\b)", MatchOptions);
    private static readonly Regex CombinedPassportTitle = new(@"^(?:инструкция|руководство)\b[\s\S]{0,36}\bи\s+паспорт\s*$", MatchOptions);
    private static readonly Regex LabelTitle = new(@"^этикетка(?:\s+[\p{L}\d.-]+)?\s*$", MatchOptions);
    private static readonly Regex OfficialTitle = new(@"^(?:сертификат\s+соответствия|декларация\s+о\s+соответствии|certificate of conformity|declaration of conformity)\s*[№\p{L}\d. /\-]{0,45}$", MatchOptions);
    private static readonly Regex ManualTitle = new(@"^(?:краткое\s+руководство\s*$|(?:руководство|инструкция)\s+по\s+(?:эксплуатации|монтажу)(?:\s+(?:[А-ЯA-Z]{2,7}\s*[.,]\s*\d.*))?\s*$|operating manual\b)", MatchOptions);
    private static readonly Regex TechnicalTitle = new(@"^(?:техническое описание|technical description|data sheet|data and features)\b", MatchOptions);
    private static readonly Regex ExemptionTitle = new(@"^(?:отказное письмо|exemption letter)\b", MatchOptions);
    private static readonly Regex AppendixPattern = new(@"^(?:приложение\b|annex\b|appendix\b)", MatchOptions);
    private static readonly Regex DrawingTitle = new(@"^(?:исполнительная\s+схема|рабочий\s+черт[её]ж)\b", MatchOptions);
    private static readonly Regex NoisePattern = new(@"(?:\.{4,}\s*\d+\s*$|оглавление|гарантийный талон|гарантийный срок|период хранения|срок службы|редакция\s+от|государственный регистрационный номер|аттестат[а-я]*\s+аккредитации|образцов\s+\(?проб)", MatchOptions);
    private static readonly Regex NumberLabel = new(@"\b(?:регистрационный\s+номер|номер\s+(?:документа|паспорта|декларации|сертификата)|registration number)\b|\bпаспорт.{0,40}№|\bобозначение\s+(?:документа|паспорта)|\b[\p{L}]{2,7}\s*[.,]\s*\d{4,8}\s*[.,]\s*\d{2,5}(?:[-.]\d{1,3})?\s*(?:ПС|РЭП?|ЭТ)\b|^WN\s+\d{3}\s+\d{3}\s+\d{4,6}\b", MatchOptions);
    private static readonly Regex DateLabel = new(@"\b(?:дата\s+(?:регистрации|выдачи|оформления|изготовления|изг\b|выпуска|при[её]мки|упаковывания)|декларация.{0,12}зарегистрирована|date of issue|issued on|выпущен[оа]?)\b", MatchOptions);
    private static readonly Regex AcceptanceTitle = new(@"^(?:[\d.]+\s*)?(?:свидетельство\s+о\s+при[её]мке|[а-я]*тельство\s+о\s+при[её]мке)\b", MatchOptions);
    private static readonly Regex ExpirationLabel = new(@"\b(?:(?:срок|cpok)\s+(?:действия|действия\s+сертификата)|действител\w*.{0,65}\s+(?:до|по)|действует\s+(?:с|до|по)|valid until|valid through|даты регистрации по)\b", MatchOptions);
    private static readonly Regex ValidityStartOnly = new(@"\b(?:срок\s+действия(?:\s+(?:сертификата|декларации))?\s*:?\s*с|действу\w*\s+с|действител\w*\s+с)\b(?!.*\b(?:по|до)\b)", MatchOptions);
    private static readonly Regex ValidFromLabel = new(@"\b(?:срок\s+действия(?:\s+\w+){0,2}\s+с|valid from)\b", MatchOptions);
    private static readonly Regex DayOrYear = new(@"\b(?:\d{1,2}[./-]\d{1,2}|(?:19|20)\d{2})\b", MatchOptions);
    private static readonly Regex EditionYear = new(@"^(?:19|20)\d{2}\s*(?:г\.?)?$", MatchOptions);
    private static readonly Regex SerialPattern = new(@"\b(?:(?:заводской|серийный)\s*(?:номер|№)|зав\s*\.?\s*(?:номер|№|(?=\[)))\s*[:№\[(]?\s*([\p{L}]{0,4}[\d][\p{L}\d\-]{2,})", MatchOptions);
    private static readonly Regex StandardNumber = new(@"^(?:ТУ|ГОСТ|ОСТ|СТО)\d{3,}-\d", MatchOptions);
    private static readonly Regex ContentsItem = new(@"^(?:комплектность|гарантии\s+изготовителя|сведения\s+об?\s+(?:утилизации|упаковывании|транспортировке))\s*$", MatchOptions);
}
