using System.Globalization;
using System.Text.RegularExpressions;

namespace DocSet.Application.Recognition;

public sealed class RequisiteRules : IDocumentClassifier, IRequisiteExtractor, IRequisiteValidator
{
    private static readonly (RecognizedKind Kind, string Pattern)[] Headings =
    [
        (RecognizedKind.Certificate, @"с\s*е\s*р\s*т\s*и\s*ф\s*и\s*к\s*а\s*т\s+соответствия|certificate\s+of\s+conformity"),
        (RecognizedKind.Declaration, @"д\s*е\s*к\s*л\s*а\s*р\s*а\s*ц\s*и\s*я\s+о\s+соответствии|declaration\s+of\s+conformity"),
        (RecognizedKind.Passport, @"^(?:технический\s+)?паспорт\b|^product\s+passport\b|^(?:инструкция|руководство)\b.*\bи\s+паспорт\b"),
        (RecognizedKind.Manual, @"руководство\s+по\s+эксплуатации|краткое\s+руководство|инструкция\s+по\s+эксплуатации|operating\s+manual"),
        (RecognizedKind.ExemptionLetter, @"отказное\s+письмо|exemption\s+letter"),
        (RecognizedKind.TechnicalDescription, @"техническое\s+описание|technical\s+description|technical\s+data")
    ];

    private static readonly (Requisite Field, string Pattern)[] Labels =
    [
        (Requisite.Number, @"^(?:(?:регистрационный\s+)?номер(?:\s+(?:сертификата|декларации|документа|паспорта|экземпляра))?|reg(?:istration)?\.?\s+number|number|№|no\.)\s*[:№]?\s*(.+)$"),
        (Requisite.Date, @"^(?:дата(?:\s+(?:выдачи|регистрации|выпуска|изготовления|приёмки|приемки))?|выдан(?:о)?|date(?:\s+of\s+issue)?|issued)\s*:?\s*(\d{1,4}\s*[./-]\s*\d{1,2}\s*[./-]\s*\d{2,4}|\d{1,2}\.\d{4}\b|\d{4}\b|б\s*/\s*д|без\s+даты|\?|—|-).*$"),
        (Requisite.Expiration, @"^(?:срок\s+действия(?:\s+до)?|действителен\s+до|valid\s+(?:until|through))\s*[:]?\s+(.+)$"),
        (Requisite.Manufacturer, @"^(?:производитель|изготовитель|manufacturer)(?:\s*:\s*|\s+)(.+)$"),
        (Requisite.Product, @"^(?:продукция|наименование\s+продукции|изделие|product)\s*:\s*(.+)$"),
        (Requisite.Model, @"^(?:марка|модель|марки\s+и\s+модели|model|type)\s*:\s*(.+)$"),
        (Requisite.Standards, @"^(?:(?:нормативные\s+)?(?:обозначения|документы)|standards?)\s*:\s*(.+)$")
    ];
    private const string NumericDate = @"(?:\d{1,2}\s*[./-]\s*\d{1,2}\s*[./-]\s*\d{4}|\d{4}-\d{2}-\d{2})";
    private const string MonthPattern = @"января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря";
    private const string WrittenDate = @"[«""“]?\s*(?<day>\d{1,2})\s*[»""”]?\s*(?<month>" + MonthPattern + @")\s+(?<year>\d{4})";
    private const string FullDate = "(?:" + NumericDate + "|" + WrittenDate + ")";
    private const string TechnicalNumber = @"(?<![A-ZА-ЯЁ0-9])[A-ZА-ЯЁ]{3,6}\s*\.\s*\d{5,8}\s*\.\s*\d{2,5}(?:-\d{2})?\s*(?:ПС|РЭ[Пп]?|ЭТ)\b";

    public RecognizedKind Classify(IReadOnlyList<RecognizedPage> pages) =>
        Classification(pages).Kind;

    private static (RecognizedKind Kind, FieldSource? Source) Classification(IReadOnlyList<RecognizedPage> pages)
    {
        var headings = Evidence(pages.Take(2)).Where(source => source.Block < 14).ToArray();
        foreach (var source in headings)
            foreach (var (kind, pattern) in Headings)
                if (Match(source.Quote, pattern).Success) return (kind, source);
        foreach (var pair in headings.Zip(headings.Skip(1)).Where(pair => pair.First.Page == pair.Second.Page))
        {
            string joined = pair.First.Quote + " " + pair.Second.Quote;
            foreach (var (kind, pattern) in Headings)
                if (Match(joined, pattern).Success) return (kind, pair.First with { Quote = joined });
        }
        foreach (var source in Evidence(pages.Take(1)))
        {
            if (Match(source.Quote, @"\bсертификат\s+соответствия\b.{0,10}\bвыдан\b").Success)
                return (RecognizedKind.Certificate, source);
            if (Match(source.Quote, @"\bдекларация\s+о\s+соответствии\b.{0,10}\bпринята\b").Success)
                return (RecognizedKind.Declaration, source);
        }
        var numberedLines = headings.Concat(pages.Take(2).SelectMany(page => (page.NumberReadings ?? [])
            .Select(reading => new FieldSource(page.Number, null, reading.Text))));
        var numbers = numberedLines.SelectMany(source => RegistrationNumberParser.Find(source.Quote)
            .Where(number => number.Normalized is not null).Select(number => (number.Kind, Source: source))).ToArray();
        if (numbers.Select(number => number.Kind).Distinct().Count() == 1) return numbers[0];
        return (RecognizedKind.Other, null);
    }

    internal static bool IsPassportNumberQuote(string quote, bool image) =>
        !RegistrationNumberParser.IsOtherNumber(quote) &&
        (IsExplicitPassportNumber(quote) ||
         !image && Match(quote, @"^(?:номер\s*[:№]|№|number\s*:)").Success);

    private static bool IsExplicitPassportNumber(string quote) =>
        Match(quote, @"(?:номер\s+паспорта|паспорт\s*(?:№|N)\s*)").Success || Match(quote, TechnicalNumber).Success;

    public IReadOnlyList<RecognizedField> Extract(RecognizedKind kind, IReadOnlyList<RecognizedPage> pages)
    {
        var evidence = Evidence(pages).ToArray();
        var classification = Classification(pages);
        var fields = new List<RecognizedField>
        {
            classification.Source is { } heading
                ? new(Requisite.Type, Label(kind), ValueState.Found, Verification.Review, heading)
                : new(Requisite.Type, null, ValueState.NotFound, Verification.Review),
            new(Requisite.PageCount, pages.Count.ToString(CultureInfo.InvariantCulture), ValueState.Found, Verification.FormatValid,
                Note: "Количество страниц подсчитано при чтении файла.")
        };
        foreach (var (field, pattern) in Labels)
        {
            if (field == Requisite.Number && RegistrationNumberParser.IsRegistration(kind))
            {
                fields.Add(RegistrationNumberEvidence.Resolve(
                    new(field, null, pages.Any(page => page.Unreadable) ? ValueState.Unreadable : ValueState.NotFound, Verification.Review),
                    RegistrationNumberEvidence.Read(kind, pages)));
                continue;
            }
            var sources = field is Requisite.Date or Requisite.Expiration or Requisite.Manufacturer
                ? evidence.Concat(evidence.Zip(evidence.Skip(1)).Where(pair => pair.First.Page == pair.Second.Page &&
                    (field == Requisite.Manufacturer ? Match(pair.First.Quote, @"^(?:изготовитель|производитель|manufacturer)\s*:?$").Success :
                        Match(pair.First.Quote, @"\b(?:дата\s+регистрации|срок\s+действия|дата\s+выдачи)\b").Success))
                    .Select(pair => pair.First with { Quote = pair.First.Quote + " " + pair.Second.Quote }))
                : field == Requisite.Number && kind == RecognizedKind.Passport
                    ? evidence.Where((source, index) => index == 0 || source.Page != evidence[index - 1].Page ||
                        !RegistrationNumberParser.IsOtherNumber(evidence[index - 1].Quote) || IsExplicitPassportNumber(source.Quote))
                    : evidence;
            var matches = sources.Select(source => (Source: source, Candidate: Find(kind, field, source.Quote, pattern)))
                .Where(item => item.Candidate.Value is not null).OrderByDescending(item => item.Candidate.Priority)
                .DistinctBy(item => item.Candidate.Value, StringComparer.OrdinalIgnoreCase).ToArray();
            if (matches.Length == 0)
            {
                fields.Add(new(field, null, pages.Any(page => page.Unreadable) ? ValueState.Unreadable : ValueState.NotFound,
                    Verification.Review));
                continue;
            }

            var first = matches[0];
            var value = Validate(kind, new(field, first.Candidate.Value, ValueState.Found, Verification.Review, first.Source,
                first.Candidate.Value is { } literal && !first.Source.Quote.Contains(literal, StringComparison.OrdinalIgnoreCase)
                    ? "Формат приведён по цитате. Сверьте с оригиналом." : null));
            fields.Add(matches.Skip(1).All(item => item.Candidate.Priority < first.Candidate.Priority) ? value :
                value with { Verification = Verification.Review, Note = "Найдено несколько разных значений. Сверьте страницы." });
        }
        return fields.OrderBy(field => field.Field).ToArray();
    }

    private static (string? Value, int Priority) Find(RecognizedKind kind, Requisite field, string text, string label)
    {
        bool official = RegistrationNumberParser.IsRegistration(kind);
        if (field == Requisite.Number)
        {
            if (RegistrationNumberParser.IsOtherNumber(text)) return default;
            var explicitPassport = Match(text, @"^(?:технический\s+)?(?:номер\s+паспорта\s*[:№]?\s*|паспорт\s*(?:№|N)\s*)(.+)$");
            if (kind == RecognizedKind.Passport && explicitPassport.Success &&
                explicitPassport.Groups[1].Value.Any(char.IsAsciiDigit)) return (explicitPassport.Groups[1].Value.Trim(), 4);
            var technical = Match(text, TechnicalNumber);
            if (technical.Success) return (technical.Value, 3);
        }
        if (field is Requisite.Date or Requisite.Expiration)
        {
            var range = Match(text, @"(" + FullDate + @")\s*(?:г\.?\s*)?(?:по|до|ne|to|until|[-–])\s*(" + FullDate + @")");
            if (range.Success && official)
                return (NormalizeDate(range.Groups[field == Requisite.Date ? 1 : 2].Value), 3);
            if (field == Requisite.Date)
            {
                string marking = official
                    ? @"дата\s+регистрации(?!\s+аттестата)|дата\s+выдачи|срок\s+действия\s*с|действ[а-я]+\s+с\b"
                    : @"дата\s+(?:изготовления|при[её]мки|выпуска|выдачи)|выдан[ао]?\b";
                var markedDate = Match(text, @"\b(?:" + marking + @")\s*[\p{L}\s:«»"".]{0,45}(" + FullDate + ")");
                if (markedDate.Success) return (NormalizeDate(markedDate.Groups[1].Value), 4);
                if (official)
                {
                    var start = Match(text, @"^(?:с|from)\s+(" + FullDate + ")");
                    if (start.Success) return (NormalizeDate(start.Groups[1].Value), 2);
                }
            }
            if (field == Requisite.Expiration && official)
            {
                var until = Match(text, @"\b(?:действ[а-я]+.*?\b(?:по|до)|дата\s+окончания[^0-9]{0,35}|по)\s+(" + FullDate + @")");
                if (until.Success) return (NormalizeDate(until.Groups[1].Value), 3);
            }
        }
        var match = Match(text, label);
        if (!match.Success) return default;
        var value = match.Groups[1].Value.Trim();
        if (field == Requisite.Manufacturer)
        {
            var context = Match(value, @"(?:[.,;]\s*|\s+)(?:место\s+нахождения|адрес|ОГРН|ИНН)\b");
            if (context.Success) value = value[..context.Index].TrimEnd();
        }
        if (field == Requisite.Number && !value.Any(char.IsAsciiDigit) &&
            !Match(value, @"^(?:б\s*/\s*н|без\s+номера|\?|—|-)$").Success)
            return default;
        var date = field is Requisite.Date or Requisite.Expiration ? Match(value, FullDate) : null;
        return (date is { Success: true } ? NormalizeDate(date.Value) : value, 1);
    }

    private static string NormalizeDate(string value)
    {
        var written = Match(value, "^" + WrittenDate + "$");
        if (!written.Success)
        {
            string compact = Regex.Replace(value, @"\s+", "");
            return Match(compact, @"^\d{1,2}[/-]\d{1,2}[/-]\d{4}$").Success
                ? compact.Replace('/', '.').Replace('-', '.') : compact;
        }
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        string month = written.Groups["month"].Value.ToLower(culture);
        int index = Array.IndexOf(culture.DateTimeFormat.MonthGenitiveNames, month);
        return index < 0 ? value : $"{int.Parse(written.Groups["day"].Value):00}.{index + 1:00}.{written.Groups["year"].Value}";
    }

    public RecognizedField Validate(RecognizedKind kind, RecognizedField value)
    {
        string text = value.Value?.Trim() ?? "";
        if (text.Length == 0 || value.State != ValueState.Found) return value;
        bool official = kind is RecognizedKind.Certificate or RecognizedKind.Declaration;
        if (value.Field == Requisite.Number && Match(text, @"^(?:б\s*/\s*н|без\s+номера)$").Success)
            return value with { Value = "б/н", State = ValueState.Absent, Verification = official ? Verification.Invalid : Verification.Review };
        if (value.Field == Requisite.Date && Match(text, @"^(?:б\s*/\s*д|без\s+даты)$").Success)
            return value with { Value = "б/д", State = ValueState.Absent, Verification = official ? Verification.Invalid : Verification.Review };
        if (text is "?" or "—" or "-" || text.Contains('\uFFFD'))
            return value with { State = ValueState.Unreadable, Verification = Verification.Invalid };
        if (value.Field is Requisite.Date or Requisite.ValidFrom or Requisite.Expiration)
        {
            bool valid = official ? IsDate(text, fullOnly: true) :
                text.Split(';', StringSplitOptions.TrimEntries).All(part => IsDate(part, fullOnly: false));
            return value with { Verification = valid ? Verification.FormatValid : Verification.Invalid,
                Note = valid ? value.Note : "Проверьте календарную дату и формат." };
        }
        if (value.Field == Requisite.Number)
        {
            if (official && RegistrationNumberParser.Parse(text, kind)?.Normalized is not null)
                return value with { Verification = Verification.FormatValid };
            if (official && RegistrationNumberParser.Parse(text, RecognizedKind.Other) is { } number && number.Kind != kind)
                return value with { Verification = Verification.Invalid, Note = "Номер относится к другому типу документа." };
            bool valid = official
                ? text.Length <= 250 && text.Any(char.IsAsciiDigit) && !RegistrationNumberParser.IsOtherNumber(text) &&
                    Match(text, @"^[A-ZА-ЯЁ0-9№][A-ZА-ЯЁ0-9 №°.,:;/_–—−-]*$").Success
                : Match(text, @"^[A-ZА-ЯЁ0-9№][A-ZА-ЯЁ0-9 №.,:;/_–-]{0,249}$").Success;
            if (kind == RecognizedKind.Passport && RegistrationNumberParser.IsOtherNumber(text)) valid = false;
            return value with { Verification = valid ? official ? Verification.Review : Verification.FormatValid : Verification.Invalid,
                Note = valid ? value.Note : "Проверьте формат номера по оригиналу." };
        }
        return value;
    }

    private static bool IsDate(string text, bool fullOnly)
    {
        if (DateOnly.TryParseExact(text, ["d.M.yyyy", "dd.MM.yyyy", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.Year is >= 1900 and <= 2199;
        return !fullOnly && Match(text, @"^(?:(?:0[1-9]|1[0-2])\.)?(?:19|20|21)\d{2}$").Success;
    }

    internal static IEnumerable<FieldSource> Evidence(IEnumerable<RecognizedPage> pages) =>
        pages.SelectMany(page => page.Blocks.SelectMany((block, index) =>
            block.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => new FieldSource(page.Number, index, line))));

    private static Match Match(string text, string pattern) =>
        Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string Label(RecognizedKind kind) => kind switch
    {
        RecognizedKind.Certificate => "Сертификат соответствия",
        RecognizedKind.Declaration => "Декларация о соответствии",
        RecognizedKind.Passport => "Паспорт",
        RecognizedKind.Label => "Этикетка",
        RecognizedKind.Manual => "Руководство по эксплуатации",
        RecognizedKind.ExemptionLetter => "Отказное письмо",
        RecognizedKind.TechnicalDescription => "Техническое описание",
        _ => "Иной документ"
    };

    public static string Label(Requisite field) => field switch
    {
        Requisite.Type => "Тип документа",
        Requisite.Number => "Номер",
        Requisite.Date => "Дата документа",
        Requisite.ValidFrom => "Действует с",
        Requisite.Expiration => "Действует до",
        Requisite.Manufacturer => "Изготовитель",
        Requisite.Product => "Продукция",
        Requisite.Model => "Марка / модель",
        Requisite.Standards => "Нормативные обозначения",
        _ => "Страниц"
    };
}
