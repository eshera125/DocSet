using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DocSet.Domain.Library;

public enum DocumentDateMeaning { Issue, Registration, ValidFrom, Preparation, Acceptance, Production, Expiration, Edition }
public enum DocumentDatePrecision { Day, Month, Year }
public enum DocumentDateState { Recorded, NotStated, NotApplicable, Unreadable, Indefinite }
public enum MaterialDateSlot { Document, From, Until }

public sealed partial record MaterialDateValue(int Year, int? Month = null, int? Day = null)
{
    [JsonIgnore]
    public DocumentDatePrecision Precision => Day.HasValue ? DocumentDatePrecision.Day :
        Month.HasValue ? DocumentDatePrecision.Month : DocumentDatePrecision.Year;

    public override string ToString() => Day.HasValue ? $"{Day:00}.{Month:00}.{Year:0000}" :
        Month.HasValue ? $"{Month:00}.{Year:0000}" : $"{Year:0000}";

    public bool IsAfter(MaterialDateValue end) => Earliest() > end.Latest();

    private DateOnly Earliest() => new(Year, Month ?? 1, Day ?? 1);
    private DateOnly Latest() => new(Year, Month ?? 12, Day ?? DateTime.DaysInMonth(Year, Month ?? 12));

    public static MaterialDateValue? Parse(string input)
    {
        string text = Regex.Replace(input.Trim(), @"\s*([./-])\s*", "$1");
        if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "d.M.yyyy", "d/M/yyyy", "d-M-yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is >= 1900 and <= 2200)
            return new(date.Year, date.Month, date.Day);
        if (Written().Match(text) is { Success: true } written)
        {
            var names = CultureInfo.GetCultureInfo("ru-RU").DateTimeFormat;
            string name = written.Groups["name"].Value.TrimEnd('.');
            int month = Enumerable.Range(0, 12).Where(i => new[] { names.MonthNames[i], names.MonthGenitiveNames[i],
                names.AbbreviatedMonthNames[i], names.AbbreviatedMonthGenitiveNames[i] }
                .Any(item => string.Equals(item.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase)))
                .Select(i => i + 1).FirstOrDefault();
            if (month == 0) return null;
            string year = written.Groups["year"].Value;
            return Parse(written.Groups["day"].Success ? $"{written.Groups["day"].Value}.{month}.{year}" : $"{month}.{year}");
        }
        var partial = Partial().Match(text);
        if (!partial.Success || !int.TryParse(partial.Groups["year"].Value, out int y) || y is < 1900 or > 2200) return null;
        if (!partial.Groups["month"].Success) return new(y);
        return int.TryParse(partial.Groups["month"].Value, out int m) && m is >= 1 and <= 12 ? new(y, m) : null;
    }

    [GeneratedRegex("^(?:(?:[«\"“„]?\\s*(?<day>\\d{1,2})\\s*[»\"”]?)[ \\t]+)?(?<name>[а-яё]{3,10}\\.?)\\s+(?<year>\\d{4})(?:\\s*г\\.?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Written();

    [GeneratedRegex(@"^(?:(?<month>\d{1,2})[./-](?<year>\d{4})|(?<year>\d{4})(?:-(?<month>\d{1,2}))?)(?:\s*г\.?)?$")]
    private static partial Regex Partial();
}

public sealed record MaterialDate(MaterialDateValue? Value, DocumentDateMeaning? Meaning = null, string Original = "",
    int? Page = null, string? Quote = null, bool NeedsReview = false, DocumentDateState State = DocumentDateState.Recorded,
    int? Block = null);

public sealed partial record MaterialDocumentDates(MaterialDate? DocumentDate = null, MaterialDate? ValidFrom = null,
    MaterialDate? ValidUntil = null, string LegacyOriginal = "", bool LegacyNeedsReview = false, bool PreserveLegacyDisplay = false)
{
    public static readonly MaterialDocumentDates Empty = new();

    public MaterialDate? Get(MaterialDateSlot slot) => slot switch
    {
        MaterialDateSlot.Document => DocumentDate,
        MaterialDateSlot.From => ValidFrom,
        _ => ValidUntil
    };

    public MaterialDocumentDates WithDate(MaterialDateSlot slot, MaterialDate? value) => slot switch
    {
        MaterialDateSlot.Document => this with { DocumentDate = value, PreserveLegacyDisplay = false },
        MaterialDateSlot.From => this with { ValidFrom = value, PreserveLegacyDisplay = false },
        _ => this with { ValidUntil = value, PreserveLegacyDisplay = false }
    };

    [JsonIgnore]
    public MaterialDateSlot PrimarySlot => DocumentDate?.Value is null && ValidFrom?.Value is not null
        ? MaterialDateSlot.From : MaterialDateSlot.Document;

    public static string EditText(MaterialDate? date) => date?.Value?.ToString() ?? (date?.State switch
    {
        DocumentDateState.NotStated => "б/д",
        DocumentDateState.NotApplicable => "не применимо",
        DocumentDateState.Indefinite => "бессрочно",
        _ => ""
    });

    public string ForOutput(bool inSentence = false)
    {
        if (PreserveLegacyDisplay)
            return inSentence && LegacyOriginal.Length > 0 && LegacyOriginal[0] is >= '0' and <= '3'
                ? "от " + LegacyOriginal : LegacyOriginal;
        string text = Display();
        if (ValidUntil?.State == DocumentDateState.Indefinite)
            text = text.Length == 0 ? "бессрочно" : text + ", бессрочно";
        if (DocumentDate?.Value is null) return text;
        string prefix = DocumentDate.Meaning switch
        {
            DocumentDateMeaning.Acceptance => "дата приёмки ",
            DocumentDateMeaning.Production => "дата изготовления ",
            DocumentDateMeaning.Edition => "редакция от ",
            _ => inSentence ? "от " : ""
        };
        return prefix + text;
    }

    public static string? ParseInput(string text, DocumentDateMeaning? meaning, out MaterialDate? result)
    {
        text = text.Trim();
        result = null;
        if (text.Length == 0) return null;
        if (meaning == DocumentDateMeaning.Expiration)
        {
            if (text.Equals("бессрочно", StringComparison.OrdinalIgnoreCase))
            {
                result = new(null, meaning, text, State: DocumentDateState.Indefinite);
                return null;
            }
            if (text.Equals("не применимо", StringComparison.OrdinalIgnoreCase))
            {
                result = new(null, meaning, text, State: DocumentDateState.NotApplicable);
                return null;
            }
        }
        if (text.Equals("б/д", StringComparison.OrdinalIgnoreCase) || text.Equals("без даты", StringComparison.OrdinalIgnoreCase))
        {
            result = new(null, meaning, text, State: DocumentDateState.NotStated);
            return null;
        }
        var value = MaterialDateValue.Parse(text);
        if (value is null) return "Введите дату в формате ДД.ММ.ГГГГ, ММ.ГГГГ или ГГГГ." +
            (meaning == DocumentDateMeaning.Expiration ? " Для явного отсутствия срока укажите «бессрочно» или «не применимо»." : "");
        result = new(value, meaning, text);
        return null;
    }

    public static string DateMeaningLabel(DocumentDateMeaning? meaning) => meaning switch
    {
        DocumentDateMeaning.Issue => "Дата выдачи",
        DocumentDateMeaning.Registration => "Дата регистрации",
        DocumentDateMeaning.Preparation => "Дата оформления",
        DocumentDateMeaning.Acceptance => "Дата приёмки",
        DocumentDateMeaning.Production => "Дата изготовления",
        DocumentDateMeaning.Edition => "Дата редакции",
        DocumentDateMeaning.ValidFrom => "Действует с",
        DocumentDateMeaning.Expiration => "Действует до",
        _ => "Дата документа"
    };

    public static MaterialDocumentDates FromLegacy(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty with { LegacyOriginal = text ?? "", PreserveLegacyDisplay = true };
        if (MaterialDateValue.Parse(text) is { } single)
            return new(new(single, Original: text), LegacyOriginal: text, PreserveLegacyDisplay: true);
        if (ParseInput(text, null, out var noDate) is null && noDate?.State == DocumentDateState.NotStated)
            return new(noDate, LegacyOriginal: text, PreserveLegacyDisplay: true);
        var range = ExplicitPeriod().Match(text);
        if (range.Success && MaterialDateValue.Parse(range.Groups[1].Value) is { } from &&
            MaterialDateValue.Parse(range.Groups[2].Value) is { } until && !from.IsAfter(until))
            return new(ValidFrom: new(from, DocumentDateMeaning.ValidFrom, range.Groups[1].Value),
                ValidUntil: new(until, DocumentDateMeaning.Expiration, range.Groups[2].Value),
                LegacyOriginal: text, PreserveLegacyDisplay: true);
        return new(LegacyOriginal: text, LegacyNeedsReview: true, PreserveLegacyDisplay: true);
    }

    public string Display()
    {
        if (PreserveLegacyDisplay) return LegacyOriginal;
        var issue = DocumentDate?.Value;
        var from = ValidFrom?.Value;
        var until = ValidUntil?.Value;
        string period = from is not null ? $"с {from}" : "";
        if (until is not null) period = (period.Length == 0 ? "" : period + " ") + $"по {until}";
        if (issue is null)
            return DocumentDate is { State: DocumentDateState.NotStated, Original: "б/д" or "без даты" } noDate && period.Length == 0
                ? noDate.Original : period;
        return period.Length == 0 ? issue.ToString() : $"{issue} ({period})";
    }

    [GeneratedRegex(@"^\s*(?:срок\s+действия\s*[:–-]?\s*с|действ(?:ует|ителен|ительна|ительно)\s+с)\s+(.+?)\s+(?:по|до)\s+(.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitPeriod();
}
