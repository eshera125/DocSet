namespace DocSet.Application.Recognition;

public enum CertificateRegistryType { RosaccreditationCertificates, RosaccreditationDeclarations }
public enum RegistrySearchOutcome { ManualSearch, Exact, Probable, NotFound }

public sealed record CertificateRegistrySearch(CertificateRegistryType Type, IReadOnlyList<string> Numbers);
public sealed record CertificateRegistryRecord(string Number, string? Manufacturer, string? Applicant, string? Product,
    DateOnly? RegistrationDate, DateOnly? ExpirationDate, string? CurrentStatus, Uri? RecordUrl);
public sealed record RegistryCheck(CertificateRegistryType Type, string SearchedNumber, RegistrySearchOutcome Outcome,
    CertificateRegistryRecord? Record, DateTimeOffset CheckedAt, string Source);
public sealed record CertificateRegistryResult(Uri SearchUrl, IReadOnlyList<string> Numbers, IReadOnlyList<RegistryCheck> Checks);

public interface ICertificateRegistryProvider
{
    Task<CertificateRegistryResult> SearchAsync(CertificateRegistrySearch search, CancellationToken cancellationToken);
}

public sealed class RosaccreditationRegistry : ICertificateRegistryProvider
{
    public const string SourceName = "Росаккредитация, ручная сверка";

    public Task<CertificateRegistryResult> SearchAsync(CertificateRegistrySearch search, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var numbers = search.Numbers.Select(number => number.Trim()).Where(number => number.Length is > 0 and <= 250)
            .Distinct(StringComparer.Ordinal).ToArray();
        return Task.FromResult(new CertificateRegistryResult(SearchUri(search.Type), numbers, []));
    }

    public static Uri SearchUri(CertificateRegistryType type) => type switch
    {
        CertificateRegistryType.RosaccreditationCertificates => new("https://pub.fsa.gov.ru/rss/certificate"),
        CertificateRegistryType.RosaccreditationDeclarations => new("https://pub.fsa.gov.ru/rds/declaration"),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static bool IsRecordUrl(CertificateRegistryType type, Uri? url)
    {
        var search = SearchUri(type);
        return url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } && url.Host == search.Host &&
            url.UserInfo.Length == 0 && url.AbsolutePath.StartsWith(search.AbsolutePath + "/view/", StringComparison.Ordinal) &&
            url.AbsolutePath[(search.AbsolutePath.Length + 6)..].TrimEnd('/') is { Length: > 0 } id && id.All(char.IsAsciiDigit);
    }

    public static RegistryCheck Record(CertificateRegistryType type, string searched, CertificateRegistryRecord? record,
        bool identityChecked, DateTimeOffset at)
    {
        if (record is not null && (!IsRecordUrl(type, record.RecordUrl) || string.IsNullOrWhiteSpace(record.Number)))
            throw new ArgumentException("Укажите номер и ссылку на карточку в выбранном официальном реестре.");
        bool exact = record is not null && IsExact(searched, record.Number);
        var outcome = record is null ? RegistrySearchOutcome.NotFound :
            exact && identityChecked ? RegistrySearchOutcome.Exact : RegistrySearchOutcome.Probable;
        if (outcome == RegistrySearchOutcome.Exact &&
            (record!.RegistrationDate is null || string.IsNullOrWhiteSpace(record.Manufacturer) &&
             string.IsNullOrWhiteSpace(record.Product)))
            throw new ArgumentException("Для подтверждения укажите дату записи и изготовителя или продукцию.");
        return new(type, searched, outcome, record, at, SourceName);
    }

    public static bool IsExact(string first, string second) =>
        !string.IsNullOrWhiteSpace(first) && RegistrationNumberEvidence.Key(first) == RegistrationNumberEvidence.Key(second);

    public static NumberReliability Reliability(NumberCandidate candidate, IReadOnlyList<NumberCandidate> candidates,
        IReadOnlyList<RegistryCheck> checks)
    {
        string value = candidate.Normalized ?? candidate.Raw;
        CertificateRegistryType? type = RegistrationNumberParser.Parse(value, RecognizedKind.Other)?.Kind switch
        {
            RecognizedKind.Certificate => CertificateRegistryType.RosaccreditationCertificates,
            RecognizedKind.Declaration => CertificateRegistryType.RosaccreditationDeclarations,
            _ => null
        };
        var check = checks.LastOrDefault(check => (type is null || check.Type == type) && IsExact(check.SearchedNumber, value));
        if (check is { Outcome: RegistrySearchOutcome.Exact, Record: { } record } && IsExact(record.Number, value))
            return NumberReliability.RegistryConfirmed;
        if (check?.Outcome == RegistrySearchOutcome.Probable) return NumberReliability.ProbableMatch;
        if (candidates.Select(item => RegistrationNumberEvidence.Key(item.Normalized ?? item.Raw)).Distinct().Skip(1).Any())
            return NumberReliability.Ambiguous;
        return check?.Outcome == RegistrySearchOutcome.NotFound || candidate.Normalized is null ||
            candidate.Provider == RecognitionProvider.Ollama ? NumberReliability.Review : NumberReliability.LocalOnly;
    }
}
