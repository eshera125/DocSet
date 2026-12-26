using System.Text.RegularExpressions;

namespace DocSet.Application.Recognition;

public enum NumberReliability { RegistryConfirmed, ProbableMatch, LocalOnly, Ambiguous, Review }
public sealed record NumberReading(string Text, int Page, PageRegion Region, OcrConfidence? Confidence, string Method);
public sealed record NumberCandidate(string Raw, string? Normalized, RecognitionProvider Provider, FieldSource Source,
    PageRegion? Region, OcrConfidence? Confidence, string Basis);
public sealed record RegistrationNumber(RecognizedKind Kind, string Raw, string? Normalized, string Basis);

public static partial class RegistrationNumberParser
{
    private const string Latin = "ABCEHKMOPTXY";
    private const string Cyrillic = "АВСЕНКМОРТХУ";
    private const string Country = @"(?<country>[A-ZА-ЯЁ]\s*[A-ZА-ЯЁ])";
    private const string Prefix = @"(?<prefix>[ЕE]\s*[АA]\s*Э\s*[СC]|[ТT]\s*[СC]|[РP]\s*[ОO]\s*[СC]\s*[СC])";
    private const string Sign = @"(?<sign>№|N(?:[°º])?)";
    private const string Boundary = @"(?![A-ZА-ЯЁ0-9/-]|\.[A-ZА-ЯЁ0-9])";
    private const string RussianIssuer = @"[RР]\s*U";
    private const string Modern = @"(?<![A-ZА-ЯЁ0-9.])(?:" + Prefix + @"\s*(?:(?<badSign>[A-ZА-ЯЁ])\s+(?=" + RussianIssuer + @"\b))?)?(?:" + Sign + @"\s*)?" +
        RussianIssuer + @"\s*(?<kind>[СCДD])\s*[-–—−]\s*" + Country + @"\s*\.\s*(?<body>(?:[A-ZА-ЯЁ]\s*){2}(?:[0-9]\s*){2})" +
        @"\.\s*(?<object>[AАBВ])\s*\.\s*(?<serial>(?:[0-9]\s*){5})/\s*(?<year>[0-9]\s*[0-9])" + Boundary;
    private const string Gost = @"(?<![A-ZА-ЯЁ0-9.])[РP]\s*[ОO]\s*[СC]\s*[СC]\s+" + Country +
        @"\s*\.\s*(?<body>(?:[A-ZА-ЯЁ]\s*){2}(?:[0-9]\s*){2})\.\s*(?<object>[AАBВСCНHД])\s*" +
        @"(?<serial>[0-9](?:\s*[0-9]){4})" + Boundary;
    private const string CustomsUnion = @"(?<![A-ZА-ЯЁ0-9.])(?<prefix>[ТT]\s*[СC])\s*(?:" + Sign +
        @"\s*)?(?<issuer>" + RussianIssuer + @"|BY|KZ)\s*(?<kind>[СCДD])\s*[-–—−]\s*" + Country +
        @"\s*\.\s*(?<body>(?:[A-ZА-ЯЁ]\s*){2}(?:[0-9]\s*){2})\.\s*(?<object>[AАBВ])\s*\.\s*" +
        @"(?<serial>[0-9](?:\s*[0-9]){4})(?!\s*/)" + Boundary;

    // ISO alpha-2 (UNSD M49). ОКСМ использует этот алфавит; неизвестные и исторические коды оставляем для сверки.
    private static readonly HashSet<string> Countries = ("""
        AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ
        CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR
        GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT
        JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN
        MO MP MQ MR MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT
        PW PY QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL
        TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    public static bool IsRegistration(RecognizedKind kind) => kind is RecognizedKind.Certificate or RecognizedKind.Declaration;

    public static IReadOnlyList<RegistrationNumber> Find(string text, RecognizedKind kind = RecognizedKind.Other)
    {
        if (text.Length > 2000 || kind != RecognizedKind.Other && !IsRegistration(kind)) return [];
        var results = new List<RegistrationNumber>();
        foreach (var pattern in new[] { ModernPattern(), GostPattern(), CustomsUnionPattern() })
        {
            foreach (Match match in pattern.Matches(text))
            {
                bool gost = pattern == GostPattern();
                bool customs = pattern == CustomsUnionPattern();
                string objectCode = Translate(Compact(match.Groups["object"].Value), Latin, Cyrillic);
                var detected = (gost ? objectCode == "Д" : Compact(match.Groups["kind"].Value) is "Д" or "D")
                    ? RecognizedKind.Declaration : RecognizedKind.Certificate;
                if (kind != RecognizedKind.Other && kind != detected || IsOtherNumber(text[..match.Index])) continue;

                string prefix = Translate(Compact(match.Groups["prefix"].Value), Latin, Cyrillic);
                string country = Translate(Compact(match.Groups["country"].Value), Cyrillic, Latin);
                string body = Translate(Compact(match.Groups["body"].Value), Latin, Cyrillic);
                string serial = Compact(match.Groups["serial"].Value);
                string year = Compact(match.Groups["year"].Value);
                string issuer = customs ? Compact(match.Groups["issuer"].Value) : "RU";
                if (issuer == "РU") issuer = "RU";
                bool requiresSign = detected == RecognizedKind.Declaration && prefix is "ЕАЭС" or "ТС";
                bool signMatches = !match.Groups["badSign"].Success || match.Groups["badSign"].Value.Equals("N", StringComparison.OrdinalIgnoreCase);
                signMatches &= !requiresSign || match.Groups["sign"].Success || match.Groups["badSign"].Value.Equals("N", StringComparison.OrdinalIgnoreCase);
                bool valid = Countries.Contains(country) && body.All(c => char.IsAsciiDigit(c) || c is >= 'А' and <= 'Я' or 'Ё')
                    && serial != "00000" && signMatches;
                string? normalized = !valid ? null : gost ? $"РОСС {country}.{body}.{objectCode}{serial}" :
                    $"{(prefix.Length > 0 ? prefix + " " : "")}{(requiresSign ? "N " : "")}{issuer} " +
                    $"{(detected == RecognizedKind.Certificate ? "С" : "Д")}-{country}.{body}.{objectCode}.{serial}" +
                    (customs ? "" : "/" + year);
                string basis = gost ? "Формат ГОСТ Р по справке ФТС и постановлению Госстандарта № 12" :
                    customs ? "Исторический формат ТС по справке ФТС от 24.07.2014" : "Структура номера по правилам Росаккредитации";
                if (!valid) basis = "Чтение сохранено. Проверьте структуру и код страны";
                results.Add(new(detected, match.Value, normalized, basis));
            }
        }
        return results;
    }

    public static RegistrationNumber? Parse(string value, RecognizedKind kind)
    {
        string trimmed = value.Trim();
        return Find(trimmed, kind).FirstOrDefault(number => number.Raw == trimmed);
    }

    public static bool IsOtherNumber(string text) => OtherNumber().IsMatch(text);
    public static bool LooksLikeRegistration(string text) => Anchor().IsMatch(text);
    public static bool HasRegistrationLabel(string text) => RegistrationLabel().IsMatch(text);
    public static string? ReadLabelled(string text) =>
        RegistrationLabel().Match(text) is { Success: true } match && text[match.Length..].Trim() is { Length: > 0 and <= 120 } raw
            && raw.Any(char.IsAsciiDigit) ? raw : null;

    private static string Compact(string text) => new(text.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static string Translate(string text, string from, string to) =>
        new(text.Select(c => from.IndexOf(c) is int index and >= 0 ? to[index] : c).ToArray());

    [GeneratedRegex(Modern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex ModernPattern();
    [GeneratedRegex(Gost, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex GostPattern();
    [GeneratedRegex(CustomsUnion, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex CustomsUnionPattern();
    [GeneratedRegex(@"(?:\b(?:номер\s+)?бланк[а-я]*|\bпротокол[а-я]*|\bзаводск[а-я]*|\bсерийн[а-я]*\s+номер|\bзав\.\s*№|\bserial\s+number|\bномер\s+партии|\bаккредитаци[а-я]*|\bвзамен\s+(?:сертификата|декларации))[^;\n]{0,75}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex OtherNumber();
    [GeneratedRegex(@"^\s*(?:регистрационный\s+номер(?!\s+(?:аттестата|записи))|номер\s+(?:сертификата|декларации)(?:\s+о\s+соответствии)?|registration\s+number)\s*[:№]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex RegistrationLabel();
    [GeneratedRegex(@"(?:" + Prefix + @")\s*(?:" + Sign + @"\s*)?[RР][UИЦ]|\bR\s*U\s*[СCДD]\s*[-–—−]|[РP][ОO][СC][СC]\s+[A-ZА-Я]{2}\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Anchor();
}
