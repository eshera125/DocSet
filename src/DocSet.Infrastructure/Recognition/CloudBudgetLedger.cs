using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.Json;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public sealed record CloudBudgetLimit(string Currency, [property: JsonRequired] decimal Monthly);
public sealed record CloudRequestCeiling(Guid ProfileId, string Model, string Endpoint, string Currency,
    [property: JsonRequired] decimal UpperBound, [property: JsonRequired] decimal? Monthly,
    [property: JsonRequired] decimal? PerOperation, int MaxPages = 8, int MaxRequestMiB = 16,
    int MaxOutputTokens = 8192, bool? EnableThinking = null, decimal? PerBatch = null,
    CloudTariff? Tariff = null, bool AllowManualEstimate = false);
public sealed record CloudBudgetSettings([property: JsonRequired] CloudBudgetLimit[] UserLimits,
    [property: JsonRequired] CloudRequestCeiling[] Ceilings);
public sealed record CloudBudgetQuote(CloudFinancialApproval? Approval, CloudCostEstimate Cost,
    decimal? Available, decimal? PerOperation, decimal? PerBatch,
    bool CanDispatch = true, CloudFailure? Failure = null);
public sealed record CloudSpendSummary(string Currency, Guid ProfileId, CloudProviderKind? Provider, string Model,
    decimal Confirmed, decimal ActiveReserve, decimal UnknownReserve, decimal CarriedReserve, int Requests,
    int Succeeded, int Failed, int Unknown, long? InputTokens, long? OutputTokens);
public enum CloudChargeState { Reserved, NotSent, Sending, Unknown, Confirmed }
public sealed record CloudCharge(Guid Id, Guid OperationId, Guid AttemptId, Guid ProfileId, string Model,
    string Currency, [property: JsonRequired] DateTimeOffset Created, [property: JsonRequired] decimal Reserved,
    [property: JsonRequired] CloudChargeState State,
    decimal? Actual = null, int? InputTokens = null, int? OutputTokens = null, string? ResponseId = null,
    bool ResponseReceived = false, DateTimeOffset? ReconciledAt = null, Guid? GroupId = null,
    string? RequestFingerprint = null, CloudProviderKind? Provider = null, string? TariffVersion = null,
    decimal? Indicative = null, int? Images = null, int? ReasoningTokens = null, DateTimeOffset? ChargedAt = null,
    DateTimeOffset? ConfirmedAt = null, string? CostSource = null, string? ReconciliationBasis = null,
    CloudFailure? Failure = null, int? HttpStatus = null, bool? InferenceSucceeded = null,
    decimal? ReportedAmount = null, string? ReportedCurrency = null, Guid? RepeatOf = null, decimal? AuthorizedBatchMaximum = null,
    CloudProcessingMode? ProcessingMode = null, bool HasMonetaryLimit = true, bool HasMonetaryReserve = true,
    CloudAdmissionStrategy? AdmissionStrategy = null);

/// <summary>Local Windows user ledger. A pending charge remains effective across workspace restore.</summary>
public sealed class CloudBudgetLedger
{
    private sealed record Journal([property: JsonRequired] CloudBudgetSettings Settings,
        [property: JsonRequired] List<CloudCharge> Charges, int Version = 0);
    private const int CurrentVersion = 4;
    private const string ProviderManagedTerms = "provider-managed/v1";
    private static readonly JsonSerializerOptions JournalJson = new() { AllowDuplicateProperties = false };
    private readonly string _directory;
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Func<CloudProfile, CloudTariff, CloudBillableRequest, bool>? _verifyFixtureTariff;

    public CloudBudgetLedger(string directory, TimeProvider? clock = null) : this(directory, clock, null) { }

    // Synthetic transport fixtures can exercise budget arithmetic under a known billing contract.
    internal CloudBudgetLedger(string directory, TimeProvider? clock,
        Func<CloudProfile, CloudTariff, CloudBillableRequest, bool>? verifyFixtureTariff)
    {
        _directory = directory;
        _path = Path.Combine(directory, "budget.json");
        _clock = clock ?? TimeProvider.System;
        _verifyFixtureTariff = verifyFixtureTariff;
    }

    private CloudCostEstimate Estimate(CloudProfile profile, CloudRequestCeiling ceiling, CloudBillableRequest request) =>
        CloudTariffEstimator.Estimate(ceiling, request, _clock.GetUtcNow(), ceiling.Tariff is { } tariff &&
            _verifyFixtureTariff?.Invoke(profile, tariff, request) == true);

    public (CloudBudgetSettings Settings, IReadOnlyList<CloudCharge> Charges) Read()
    {
        using var gate = Lock();
        var journal = Recover(ReadJournal());
        return (journal.Settings, journal.Charges);
    }

    public CloudRequestCeiling? Estimate(CloudProfile profile) => FindCeiling(Read().Settings, profile);

    public CloudBudgetQuote? Quote(CloudProfile profile, int? pages = null, bool automatic = false,
        CloudProcessingMode? mode = null, bool batch = false,
        CloudAdmissionStrategy admission = CloudAdmissionStrategy.BudgetManaged)
    {
        using var gate = Lock();
        var journal = Recover(ReadJournal());
        if (admission == CloudAdmissionStrategy.ProviderManaged)
            return new(null, new CloudCostEstimate("USD", null, null, null, IsManual: false, IsStale: false, LocalReserve: null),
                null, null, null, CanDispatch: true, Failure: null);
        var ceiling = FindCeiling(journal.Settings, profile);
        if (ceiling is null && mode is null) return null;
        ceiling ??= DefaultCeiling(journal.Settings, profile);
        var now = _clock.GetUtcNow();
        var request = MaximumRequest(profile, pages);
        var estimate = Estimate(profile, ceiling, request);
        var approval = estimate.LocalReserve is { } amount && (mode == CloudProcessingMode.Controlled ||
            mode != CloudProcessingMode.LocalOnly && (!automatic || estimate.UpperBound is not null))
            ? new CloudFinancialApproval(Terms(ceiling), estimate.Currency, amount) : null;
        var available = Available(journal, ceiling, now, mode);
        if (mode is null)
            return new(approval, estimate, Math.Max(0, available ?? 0), ceiling.PerOperation, ceiling.PerBatch ?? ceiling.PerOperation);

        CloudFailure? failure = null;
        try
        {
            var price = Price(journal, profile, request, automatic, approval, false, mode);
            estimate = price.Estimate;
            if (approval is null && estimate.LocalReserve is { } reserve)
                approval = new(Terms(ceiling), estimate.Currency, reserve);
            CheckLimits(journal, price.Ceiling, Guid.Empty, batch ? Guid.Empty : null, price.Estimate.LocalReserve,
                now, [], null, mode);
        }
        catch (CloudRequestException error) { failure = error.Failure; }
        return new(approval, estimate, available is { } money ? Math.Max(0, money) : null, ceiling.PerOperation,
            ceiling.PerBatch, failure is null, failure);
    }

    private static CloudRequestCeiling DefaultCeiling(CloudBudgetSettings settings, CloudProfile profile)
    {
        // Keep a configured profile limit in force when a model's tariff no longer matches.
        var existing = settings.Ceilings.Where(item => item.ProfileId == profile.Id).ToArray();
        var currencies = existing.Select(item => item.Currency).Distinct().ToArray();
        if (currencies.Length > 1) throw new CloudRequestException(CloudFailure.UnknownPrice);
        var currency = currencies.SingleOrDefault() ?? "USD";
        return new(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, currency, 0,
            existing.Min(item => item.Monthly), existing.Min(item => item.PerOperation),
            profile.MaxPages, profile.MaxRequestMiB, profile.MaxOutputTokens, profile.EnableThinking,
            PerBatch: existing.Min(item => item.PerBatch));
    }

    private static CloudBillableRequest MaximumRequest(CloudProfile profile, int? pages = null)
    {
        int selected = Math.Clamp(pages ?? profile.MaxPages, 1, profile.MaxPages);
        return new(selected, selected, profile.MaxRequestMiB * 1024 * 1024,
            selected * 48_000, profile.MaxOutputTokens);
    }

    private static string Terms(CloudRequestCeiling ceiling) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ceiling)));

    private static CloudRequestCeiling? FindCeiling(CloudBudgetSettings settings, CloudProfile profile)
    {
        string endpoint = CloudEndpoints.Validate(profile).AbsoluteUri;
        return settings.Ceilings.SingleOrDefault(item =>
            item.ProfileId == profile.Id && item.Model == profile.Model && item.Endpoint == endpoint &&
            item.MaxPages >= profile.MaxPages && item.MaxRequestMiB >= profile.MaxRequestMiB &&
            item.MaxOutputTokens >= profile.MaxOutputTokens && item.EnableThinking == profile.EnableThinking);
    }

    public void Configure(CloudBudgetSettings settings)
    {
        ValidateSettings(settings);
        using var gate = Lock();
        Write(ReadJournal() with { Settings = settings });
    }

    public void SetLimit(CloudBudgetLimit user, CloudRequestCeiling ceiling) => SetOptionalLimits(ceiling, user.Monthly);

    public void SetOptionalLimits(CloudRequestCeiling ceiling, decimal? userMonthly)
    {
        using var gate = Lock();
        var journal = ReadJournal();
        var userLimits = journal.Settings.UserLimits.Where(item => item.Currency != ceiling.Currency).ToList();
        if (userMonthly is { } monthly) userLimits.Add(new(ceiling.Currency, monthly));
        var settings = new CloudBudgetSettings(userLimits.ToArray(),
            [.. journal.Settings.Ceilings.Where(item => (item.ProfileId, item.Model, item.Endpoint) !=
                (ceiling.ProfileId, ceiling.Model, ceiling.Endpoint))
                .Select(item => item.ProfileId == ceiling.ProfileId && item.Currency == ceiling.Currency
                    ? item with { Monthly = ceiling.Monthly } : item), ceiling]);
        ValidateSettings(settings);
        Write(journal with { Settings = settings });
    }

    private static void ValidateSettings(CloudBudgetSettings settings)
    {
        if (settings.UserLimits is null || settings.Ceilings is null ||
            settings.UserLimits.Any(limit => limit is null || !IsCurrency(limit.Currency) || !IsAmount(limit.Monthly)) ||
            settings.UserLimits.Select(limit => limit.Currency).Distinct().Count() != settings.UserLimits.Length ||
            settings.Ceilings.Any(limit => limit is null || limit.ProfileId == Guid.Empty || !CloudEndpoints.IsModelId(limit.Model) ||
                !IsCurrency(limit.Currency) || !IsAmount(limit.UpperBound) ||
                limit.AllowManualEstimate && limit.UpperBound == 0 || !IsOptionalAmount(limit.Monthly) || !IsOptionalAmount(limit.PerOperation) ||
                limit.PerBatch is { } batch && !IsAmount(batch) ||
                limit.Tariff is { } tariff && (!tariff.IsValid() || tariff.Currency != limit.Currency) ||
                !Uri.TryCreate(limit.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                limit.MaxPages is < 1 or > CloudProfile.PageLimit || limit.MaxRequestMiB is < 1 or > CloudProfile.RequestLimitMiB ||
                limit.MaxOutputTokens is < 256 or > CloudProfile.OutputTokenLimit) ||
            settings.Ceilings.Select(limit => (limit.ProfileId, limit.Model, limit.Endpoint)).Distinct().Count() != settings.Ceilings.Length)
            throw new ArgumentException("Некорректные лимиты или верхняя оценка стоимости.");
    }

    internal Reservation Reserve(CloudProfile profile, Guid operationId, Guid attemptId,
        CloudBillableRequest request, bool automatic = false, Guid? groupId = null,
        string? fingerprint = null, Guid? legacyOperationId = null, CloudFinancialApproval? approval = null,
        CloudRepeatApproval? repeat = null, bool requireApproval = false, decimal? authorizedBatchMaximum = null,
        CloudProcessingMode? mode = null, CloudAdmissionStrategy admission = CloudAdmissionStrategy.BudgetManaged,
        Guid? policyRevision = null)
    {
        if (!Enum.IsDefined(admission))
            throw new CloudRequestException(CloudFailure.Configuration);
        using var gate = Lock();
        var journal = Recover(ReadJournal());
        bool providerManaged = admission == CloudAdmissionStrategy.ProviderManaged;
        CloudRequestCeiling? ceiling = null;
        CloudCostEstimate? estimate = null;
        string terms;
        string currency;
        decimal? amount;
        if (providerManaged)
        {
            terms = ProviderManagedTerms;
            currency = "USD";
            amount = null;
        }
        else
        {
            (ceiling, estimate, terms) = Price(journal, profile, request, automatic, approval, requireApproval, mode);
            currency = ceiling.Currency;
            amount = estimate.LocalReserve;
        }
        var now = _clock.GetUtcNow();
        var matches = journal.Charges.Where(charge => charge.OperationId == operationId ||
            legacyOperationId == charge.OperationId ||
            fingerprint is not null && fingerprint == charge.RequestFingerprint).ToArray();
        if (operationId == Guid.Empty || attemptId == Guid.Empty || groupId == Guid.Empty ||
            !providerManaged && authorizedBatchMaximum is { } batch && (!IsAmount(batch) || groupId is null))
            throw new CloudRequestException(CloudFailure.Configuration);
        if (journal.Charges.Any(charge => charge.AttemptId == attemptId) ||
            matches.Any(charge => charge.State is CloudChargeState.Sending or CloudChargeState.Reserved) ||
            fingerprint is not null && journal.Charges.Any(charge => charge.RequestFingerprint is null &&
                charge.ProfileId == profile.Id && charge.Model == profile.Model &&
                charge.State is CloudChargeState.Sending or CloudChargeState.Reserved))
            throw new CloudRequestException(CloudFailure.AutomaticAttemptExists);

        var previous = matches.LastOrDefault(charge => charge.State is CloudChargeState.Unknown or CloudChargeState.Confirmed);
        // F/F.1 kept only a payload-derived key. When it cannot be mapped, require a scoped
        // human decision before associating an additional charge with this model and profile.
        var legacyUnmapped = previous is null && fingerprint is not null ? journal.Charges.LastOrDefault(charge =>
            charge.RequestFingerprint is null && charge.ProfileId == profile.Id && charge.Model == profile.Model &&
            charge.State is CloudChargeState.Unknown or CloudChargeState.Confirmed) : null;
        if (legacyUnmapped is not null) previous = legacyUnmapped;
        if (previous is not null && (repeat is null ||
            repeat.PreviousReservationId != previous.Id || repeat.OperationId != operationId || repeat.ProfileId != profile.Id ||
            repeat.AttemptId != attemptId || fingerprint is null || repeat.RequestFingerprint != fingerprint ||
            repeat.Terms != terms || repeat.Currency != currency || repeat.Maximum != amount || repeat.ExpiresAt <= now ||
            repeat.ExpiresAt > now.AddMinutes(5) || repeat.LegacyUnmapped != (legacyUnmapped is not null) ||
            repeat.PolicyRevision != policyRevision ||
            !MatchesPreviousCharge(repeat, previous) ||
            journal.Charges.Any(charge => charge.OperationId == operationId && charge.RepeatOf == previous.Id &&
                charge.State != CloudChargeState.NotSent)))
        {
            decimal? available = providerManaged ? null : Available(journal, ceiling!, now, mode);
            throw new CloudRequestException(CloudFailure.AutomaticAttemptExists, repeatApproval: new(
                operationId, attemptId, previous.Id, terms, amount, now.AddMinutes(5), profile.Id, currency, previous.Failure,
                previous.State == CloudChargeState.Confirmed, available is { } money ? Math.Max(0, money) : null, legacyUnmapped is not null,
                fingerprint, HeldForApproval(previous), previous.Currency, policyRevision));
        }
        if (previous is null && repeat is not null)
            throw new CloudRequestException(CloudFailure.PriceChanged);
        if (journal.Charges.Count(charge => charge.State is CloudChargeState.Reserved or CloudChargeState.Sending) >= 2)
            throw new CloudRequestException(CloudFailure.CloudBusy);
        if (!providerManaged)
            CheckLimits(journal, ceiling!, operationId, groupId, amount, now, matches, authorizedBatchMaximum, mode);

        var entry = new CloudCharge(Guid.NewGuid(), operationId, attemptId, profile.Id, profile.Model, currency,
            now, amount ?? 0, CloudChargeState.Reserved, GroupId: groupId, RequestFingerprint: fingerprint, Provider: profile.Provider,
            TariffVersion: estimate?.TariffVersion, Indicative: estimate?.Indicative, Images: request.Images,
            RepeatOf: legacyUnmapped is null ? previous?.Id : null,
            AuthorizedBatchMaximum: providerManaged ? null : authorizedBatchMaximum,
            ProcessingMode: providerManaged ? null : mode,
            HasMonetaryLimit: !providerManaged && HasLimit(journal, ceiling!, groupId, authorizedBatchMaximum, mode),
            HasMonetaryReserve: !providerManaged && amount is not null,
            AdmissionStrategy: providerManaged ? CloudAdmissionStrategy.ProviderManaged : null);
        var owner = RecognitionStorageLock.Acquire(OwnerPath(entry.Id));
        try
        {
            journal.Charges.Add(entry);
            Write(journal);
            return new(this, owner, entry.Id, profile, request, automatic, terms, repeat, mode, admission, policyRevision);
        }
        catch { owner.Dispose(); throw; }
    }

    private static bool MatchesPreviousCharge(CloudRepeatApproval approval, CloudCharge charge) =>
        charge.State is CloudChargeState.Confirmed or CloudChargeState.Unknown &&
        approval.PreviousCostKnown == (charge.State == CloudChargeState.Confirmed) &&
        approval.PreviousHeld == HeldForApproval(charge) && approval.PreviousCurrency == charge.Currency &&
        approval.PreviousFailure == charge.Failure;

    private static decimal? HeldForApproval(CloudCharge charge) =>
        charge.State == CloudChargeState.Confirmed || charge.HasMonetaryReserve ? Held(charge) : null;

    private (CloudRequestCeiling Ceiling, CloudCostEstimate Estimate, string Terms) Price(
        Journal journal, CloudProfile profile, CloudBillableRequest request, bool automatic,
        CloudFinancialApproval? approval, bool requireApproval, CloudProcessingMode? mode)
    {
        if (mode == CloudProcessingMode.LocalOnly) throw new CloudRequestException(CloudFailure.ConsentRevoked);
        var ceiling = FindCeiling(journal.Settings, profile);
        if (ceiling is null && mode != CloudProcessingMode.Controlled)
            throw new CloudRequestException(CloudFailure.UnknownPrice);
        ceiling ??= DefaultCeiling(journal.Settings, profile);
        var estimate = Estimate(profile, ceiling, request);
        if (mode != CloudProcessingMode.Controlled &&
            (estimate.LocalReserve is null || (automatic || mode == CloudProcessingMode.Strict) && estimate.UpperBound is null))
            throw new CloudRequestException(CloudFailure.UnknownPrice);
        if (mode == CloudProcessingMode.Controlled && estimate.LocalReserve is null && !estimate.IsStale &&
            estimate.Indicative is > 0 and <= 1_000_000_000m)
            estimate = estimate with { LocalReserve = estimate.Indicative };
        string terms = Terms(ceiling);
        if ((requireApproval && mode != CloudProcessingMode.Controlled || approval is not null) &&
            (approval is null || approval.Terms != terms || approval.Currency != estimate.Currency ||
             estimate.LocalReserve is not { } amount || approval.Maximum < amount))
            throw new CloudRequestException(CloudFailure.PriceChanged);
        return (ceiling, estimate, terms);
    }

    private static bool HasLimit(Journal journal, CloudRequestCeiling ceiling, Guid? groupId,
        decimal? authorizedBatchMaximum, CloudProcessingMode? mode) =>
        mode != CloudProcessingMode.Controlled || ceiling.PerOperation is not null || ProfileMonthlyLimit(journal, ceiling) is not null ||
        journal.Settings.UserLimits.Any(limit => limit.Currency == ceiling.Currency) ||
        groupId is not null && (ceiling.PerBatch is not null || authorizedBatchMaximum is not null);

    private static decimal? ProfileMonthlyLimit(Journal journal, CloudRequestCeiling ceiling) =>
        journal.Settings.Ceilings.Where(item => item.ProfileId == ceiling.ProfileId && item.Currency == ceiling.Currency).Min(item => item.Monthly);

    private static void CheckLimits(Journal journal, CloudRequestCeiling ceiling, Guid operationId, Guid? groupId,
        decimal? amount, DateTimeOffset now, IEnumerable<CloudCharge>? matching, decimal? authorizedBatchMaximum,
        CloudProcessingMode? mode)
    {
        var charges = journal.Charges.Where(charge => charge.Currency == ceiling.Currency);
        var operation = matching is null ? charges.Where(charge => charge.OperationId == operationId) :
            matching.Where(charge => charge.Currency == ceiling.Currency);
        var batch = groupId is null ? [] : charges.Where(charge => charge.GroupId == groupId).ToArray();
        decimal? batchLimit = groupId is null ? null : new decimal?[]
        {
            ceiling.PerBatch ?? (mode == CloudProcessingMode.Controlled ? null : ceiling.PerOperation),
            authorizedBatchMaximum, batch.Min(charge => charge.AuthorizedBatchMaximum)
        }.Min();
        var available = Available(journal, ceiling, now, mode);
        var userLimit = journal.Settings.UserLimits.SingleOrDefault(limit => limit.Currency == ceiling.Currency);
        if ((mode == CloudProcessingMode.Controlled || mode == CloudProcessingMode.Strict) &&
            (available <= 0 || ceiling.PerOperation == 0 || batchLimit == 0 || userLimit?.Monthly == 0))
            throw new CloudRequestException(CloudFailure.BudgetExceeded);
        if (amount is null && (HasLimit(journal, ceiling, groupId, authorizedBatchMaximum, mode) || batchLimit is not null))
            throw new CloudRequestException(CloudFailure.UnknownPrice);
        if ((available is not null && charges.Any(charge => CountsAgainstMonth(charge, now) &&
                (charge.ProfileId == ceiling.ProfileId || userLimit is not null) && Unpriced(charge))) ||
            (ceiling.PerOperation is not null && operation.Any(Unpriced)) ||
            (batchLimit is not null && batch.Any(Unpriced)))
            throw new CloudRequestException(CloudFailure.UnknownPrice);
        if (available < amount || operation.Sum(Held) + amount > ceiling.PerOperation || batch.Sum(Held) + amount > batchLimit)
            throw new CloudRequestException(CloudFailure.BudgetExceeded);
    }

    private static bool Unpriced(CloudCharge charge) => !charge.HasMonetaryReserve &&
        charge.State is CloudChargeState.Reserved or CloudChargeState.Sending or CloudChargeState.Unknown;

    private static decimal? Available(Journal journal, CloudRequestCeiling ceiling, DateTimeOffset now, CloudProcessingMode? mode)
    {
        var user = journal.Settings.UserLimits.SingleOrDefault(item => item.Currency == ceiling.Currency);
        if (mode != CloudProcessingMode.Controlled && (user is null || ceiling.Monthly is null || ceiling.PerOperation is null))
            return -1;
        decimal total = 0, profile = 0;
        foreach (var charge in journal.Charges)
        {
            if (charge.Currency != ceiling.Currency || !CountsAgainstMonth(charge, now)) continue;
            total += Held(charge);
            if (charge.ProfileId == ceiling.ProfileId) profile += Held(charge);
        }
        decimal? profileLimit = ProfileMonthlyLimit(journal, ceiling);
        return new[] { user?.Monthly - total, profileLimit - profile }.Min();
    }

    public static DateTimeOffset FinancialDate(CloudCharge charge) => (charge.ChargedAt ?? charge.Created).ToUniversalTime();

    public static bool InMonth(CloudCharge charge, DateTimeOffset period)
    {
        var month = period.ToUniversalTime();
        var date = FinancialDate(charge);
        return date.Year == month.Year && date.Month == month.Month;
    }

    public static bool CountsAgainstMonth(CloudCharge charge, DateTimeOffset period) =>
        charge.State is CloudChargeState.Reserved or CloudChargeState.Sending or CloudChargeState.Unknown || InMonth(charge, period);

    public void Reconcile(Guid id, decimal actual, string basis = "Счёт провайдера", DateTimeOffset? chargedAt = null)
    {
        if (!IsAmount(actual)) throw new ArgumentOutOfRangeException(nameof(actual));
        var now = _clock.GetUtcNow();
        if (string.IsNullOrWhiteSpace(basis) || basis.Length > 250 || basis.Any(char.IsControl) ||
            chargedAt == default(DateTimeOffset) || chargedAt > now)
            throw new ArgumentException("Укажите основание и фактическую дату списания.", nameof(basis));
        Transition(id, current => current.State == CloudChargeState.Unknown
            ? current with { State = CloudChargeState.Confirmed, Actual = actual, ReconciledAt = now,
                ConfirmedAt = now, ReconciliationBasis = basis.Trim(), ChargedAt = chargedAt, CostSource = "manual-invoice" }
            : throw new InvalidOperationException("Сверка доступна только для неизвестного исхода."));
    }

    public static IReadOnlyList<CloudSpendSummary> Summarize(IEnumerable<CloudCharge> charges, DateTimeOffset period,
        Guid? profileId = null, string? model = null, bool includeCarried = false) =>
        charges.Where(charge => (profileId is null || charge.ProfileId == profileId) &&
                (string.IsNullOrEmpty(model) || charge.Model.Contains(model, StringComparison.OrdinalIgnoreCase)) &&
                charge.State != CloudChargeState.NotSent &&
                (InMonth(charge, period) || includeCarried && CountsAgainstMonth(charge, period) &&
                 FinancialDate(charge) < period.ToUniversalTime()))
            .GroupBy(charge => (charge.Currency, charge.ProfileId, charge.Provider, charge.Model))
            .OrderBy(group => group.Key.Currency).ThenBy(group => group.Key.Model, StringComparer.Ordinal)
            .Select(group =>
            {
                var inPeriod = group.Where(charge => InMonth(charge, period)).ToArray();
                var sent = inPeriod.Where(charge => charge.State != CloudChargeState.Reserved).ToArray();
                return new CloudSpendSummary(group.Key.Currency, group.Key.ProfileId, group.Key.Provider, group.Key.Model,
                    inPeriod.Where(charge => charge.State == CloudChargeState.Confirmed).Sum(Held),
                    inPeriod.Where(charge => charge.State is CloudChargeState.Reserved or CloudChargeState.Sending).Sum(Held),
                    inPeriod.Where(charge => charge.State == CloudChargeState.Unknown).Sum(Held),
                    group.Where(charge => !InMonth(charge, period)).Sum(Held),
                    sent.Length, sent.Count(charge => charge.InferenceSucceeded == true),
                    sent.Count(charge => charge.InferenceSucceeded == false), inPeriod.Count(charge => charge.State == CloudChargeState.Unknown),
                    SumKnown(sent.Select(charge => charge.InputTokens)), SumKnown(sent.Select(charge => charge.OutputTokens)));
            }).ToArray();

    private static long? SumKnown(IEnumerable<int?> counts)
    {
        long? total = null;
        foreach (var count in counts)
            if (count is { } known) total = (total ?? 0L) + known;
        return total;
    }

    public static decimal Held(CloudCharge charge) => charge.State switch
    {
        CloudChargeState.NotSent => 0,
        CloudChargeState.Confirmed => charge.Actual!.Value,
        _ => charge.Reserved
    };

    internal sealed class Reservation(CloudBudgetLedger ledger, FileStream owner, Guid id, CloudProfile profile,
        CloudBillableRequest request, bool automatic, string terms, CloudRepeatApproval? repeat, CloudProcessingMode? mode,
        CloudAdmissionStrategy admission, Guid? policyRevision) : IDisposable
    {
        private bool _disposed;

        public void MarkSending()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var gate = ledger.Lock();
            var journal = ledger.ReadJournal();
            int index = journal.Charges.FindIndex(item => item.Id == id && item.State == CloudChargeState.Reserved);
            if (index < 0) throw new InvalidOperationException("Резервирование уже использовано.");
            var charge = journal.Charges[index];
            var now = ledger._clock.GetUtcNow();
            if (admission == CloudAdmissionStrategy.ProviderManaged)
            {
                if (repeat is not null && (repeat.ExpiresAt <= now || repeat.PolicyRevision != policyRevision ||
                    journal.Charges.Find(item => item.Id == repeat.PreviousReservationId) is not { } previous ||
                    !MatchesPreviousCharge(repeat, previous)))
                    throw new CloudRequestException(CloudFailure.PriceChanged);
                journal.Charges[index] = charge with { State = CloudChargeState.Sending };
                ledger.Write(journal);
                return;
            }
            var (ceiling, estimate, currentTerms) = ledger.Price(journal, profile, request, automatic, null, false, mode);
            decimal? amount = estimate.LocalReserve;
            if (terms != currentTerms || amount != (charge.HasMonetaryReserve ? charge.Reserved : null))
                throw new CloudRequestException(CloudFailure.PriceChanged);
            if (repeat is not null && (repeat.ExpiresAt <= now || repeat.PolicyRevision != policyRevision ||
                journal.Charges.Find(item => item.Id == repeat.PreviousReservationId) is not { } priorCharge ||
                !MatchesPreviousCharge(repeat, priorCharge)))
                throw new CloudRequestException(CloudFailure.PriceChanged);
            var withoutCurrent = journal with { Charges = [.. journal.Charges.Where(item => item.Id != id)] };
            var matching = withoutCurrent.Charges.Where(item => item.OperationId == charge.OperationId ||
                charge.RequestFingerprint is not null && item.RequestFingerprint == charge.RequestFingerprint ||
                item.Id == charge.RepeatOf);
            CheckLimits(withoutCurrent, ceiling, charge.OperationId, charge.GroupId, amount,
                now, matching, charge.AuthorizedBatchMaximum, mode);
            journal.Charges[index] = charge with { State = CloudChargeState.Sending };
            ledger.Write(journal);
        }

        public void Complete(CloudUsage? usage, CloudResponseMetadata? metadata, CloudFailure? failure = null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ledger.Transition(id, charge =>
            {
                if (charge.State != CloudChargeState.Sending) return charge;
                decimal? reported = usage?.ActualUsd is >= 0 ? usage.ActualUsd : null;
                decimal? actual = charge.Currency == "USD" ? reported : null;
                return charge with
                {
                    State = actual is not null ? CloudChargeState.Confirmed : CloudChargeState.Unknown,
                    Actual = actual, InputTokens = usage?.InputTokens, OutputTokens = usage?.OutputTokens,
                    ResponseId = metadata?.ResponseId, ResponseReceived = metadata is not null,
                    ReasoningTokens = usage?.ReasoningTokens,
                    HttpStatus = metadata?.HttpStatus is >= 100 and <= 599 ? metadata.HttpStatus : null, Failure = failure,
                    InferenceSucceeded = failure is null && metadata is not null,
                    ConfirmedAt = actual is not null ? ledger._clock.GetUtcNow() : null,
                    CostSource = actual is not null ? "provider-response" : null,
                    ReportedAmount = reported, ReportedCurrency = reported is null ? null : "USD"
                };
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { ledger.Transition(id, Close); }
            finally { owner.Dispose(); }
        }
    }

    private Journal Recover(Journal journal)
    {
        bool changed = false;
        for (int i = 0; i < journal.Charges.Count; i++)
        {
            var charge = journal.Charges[i];
            if (charge.State is not (CloudChargeState.Reserved or CloudChargeState.Sending)) continue;
            using var owner = RecognitionStorageLock.TryAcquire(OwnerPath(charge.Id));
            if (owner is null) continue;
            journal.Charges[i] = Close(charge);
            changed = true;
        }
        if (changed) Write(journal);
        return journal;
    }

    private static CloudCharge Close(CloudCharge charge) => charge.State switch
    {
        CloudChargeState.Reserved => charge with { State = CloudChargeState.NotSent },
        CloudChargeState.Sending => charge with { State = CloudChargeState.Unknown },
        _ => charge
    };

    private void Transition(Guid id, Func<CloudCharge, CloudCharge> transition)
    {
        using var gate = Lock();
        var journal = ReadJournal();
        int index = journal.Charges.FindIndex(item => item.Id == id);
        if (index < 0) throw new InvalidDataException("Финансовое резервирование отсутствует.");
        var updated = transition(journal.Charges[index]);
        if (updated == journal.Charges[index]) return;
        journal.Charges[index] = updated;
        Write(journal);
    }

    private static bool IsCurrency(string? currency) => currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper);
    private static bool IsAmount(decimal amount) => amount is >= 0 and <= 1_000_000_000m;
    private static bool IsOptionalAmount(decimal? amount) => amount is null || IsAmount(amount.Value);
    private string OwnerPath(Guid id) => Path.Combine(_directory, $"inference-{id:N}.lock");
    private FileStream Lock() => RecognitionStorageLock.Acquire(_path + ".lock");

    private Journal ReadJournal()
    {
        Journal journal;
        try
        {
            if (File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Финансовый журнал расположен по ссылке.");
            using var stream = File.OpenRead(_path);
            journal = JsonSerializer.Deserialize<Journal>(stream, JournalJson) ?? throw new InvalidDataException();
            ValidateSettings(journal.Settings ?? throw new InvalidDataException());
            if (journal.Version is < 0 or > CurrentVersion || journal.Charges is null)
                throw new InvalidDataException();
            // A future charge could move spend out of the current UTC period.
            ValidateCharges(journal.Charges, _clock.GetUtcNow(), journal.Version);
            return journal;
        }
        catch (FileNotFoundException) { return new(new([], []), [], CurrentVersion); }
        catch (DirectoryNotFoundException) { return new(new([], []), [], CurrentVersion); }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException)
        { throw new InvalidDataException("Повреждён финансовый журнал AI.", error); }
    }

    private static void ValidateCharges(IEnumerable<CloudCharge> charges, DateTimeOffset latest, int journalVersion)
    {
        var prior = new Dictionary<Guid, CloudCharge>();
        var attempts = new HashSet<Guid>();
        foreach (var charge in charges)
        {
            if (charge is null || charge.Id == Guid.Empty || charge.OperationId == Guid.Empty ||
                charge.AttemptId == Guid.Empty || charge.ProfileId == Guid.Empty || charge.GroupId == Guid.Empty ||
                !CloudEndpoints.IsModelId(charge.Model) || !IsCurrency(charge.Currency) || !IsAmount(charge.Reserved) ||
                (!charge.HasMonetaryReserve && (charge.Reserved != 0 || charge.HasMonetaryLimit)) ||
                charge.ProcessingMode is { } mode && mode is not (CloudProcessingMode.Controlled or CloudProcessingMode.Strict) ||
                charge.AdmissionStrategy is { } admission && (!Enum.IsDefined(admission) || journalVersion < 4) ||
                charge.AdmissionStrategy == CloudAdmissionStrategy.ProviderManaged &&
                    (charge.HasMonetaryReserve || charge.HasMonetaryLimit || charge.Reserved != 0 ||
                     charge.ProcessingMode is not null || charge.AuthorizedBatchMaximum is not null) ||
                charge.AuthorizedBatchMaximum is { } batch && (!IsAmount(batch) || charge.GroupId is null) ||
                charge.RequestFingerprint is { } hash && (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) ||
                !IsChargeStateConsistent(charge) || !IsChargeDateConsistent(charge, latest) ||
                charge.RepeatOf is { } repeat && (!prior.TryGetValue(repeat, out var previous) ||
                    !IsRelatedPreviousCharge(charge, previous)) ||
                !prior.TryAdd(charge.Id, charge) || !attempts.Add(charge.AttemptId))
                throw new InvalidDataException();
        }
    }

    private static bool IsRelatedPreviousCharge(CloudCharge charge, CloudCharge previous) =>
        previous.State is CloudChargeState.Unknown or CloudChargeState.Confirmed &&
        (charge.OperationId == previous.OperationId || charge.RequestFingerprint is { } fingerprint &&
            (string.Equals(fingerprint, previous.RequestFingerprint, StringComparison.OrdinalIgnoreCase) ||
             previous.RequestFingerprint is null && new Guid(Convert.FromHexString(fingerprint).AsSpan(0, 16)) == previous.OperationId));

    private static bool IsChargeDateConsistent(CloudCharge charge, DateTimeOffset latest) =>
        charge.Created != default && charge.Created <= latest &&
        (charge.ConfirmedAt is null || charge.ConfirmedAt >= charge.Created && charge.ConfirmedAt <= latest) &&
        (charge.ReconciledAt is null || charge.ReconciledAt >= charge.Created && charge.ReconciledAt <= latest &&
            (charge.ConfirmedAt is null || charge.ReconciledAt <= charge.ConfirmedAt)) &&
        (charge.ChargedAt is null || charge.ChargedAt != default(DateTimeOffset) &&
            charge.ReconciledAt is { } reconciled && charge.ChargedAt <= reconciled);

    private static bool IsChargeStateConsistent(CloudCharge charge)
    {
        if (!Enum.IsDefined(charge.State) || charge.Provider is { } provider && !Enum.IsDefined(provider) ||
            charge.Failure is { } failure && !Enum.IsDefined(failure) ||
            charge.InputTokens is < 0 || charge.OutputTokens is < 0 || charge.ReasoningTokens is < 0 ||
            charge.Images is < 0 || charge.Indicative is < 0 || charge.ReportedAmount is < 0 ||
            (charge.ReportedAmount is null) != (charge.ReportedCurrency is null) ||
            charge.ReportedCurrency is { } currency && !IsCurrency(currency) ||
            charge.HttpStatus is { } status && (status is < 100 or > 599 || !charge.ResponseReceived) ||
            charge.ResponseId is not null && !charge.ResponseReceived ||
            charge.InferenceSucceeded == true && (!charge.ResponseReceived || charge.Failure is not null)) return false;

        if (charge.State == CloudChargeState.Confirmed)
            return charge.Actual is >= 0 && (charge.ReconciliationBasis is null || charge.ReconciledAt is not null) &&
                (charge.CostSource != "provider-response" || charge.ReportedCurrency == charge.Currency &&
                    charge.ReportedAmount == charge.Actual && charge.ConfirmedAt is not null) &&
                (charge.CostSource != "manual-invoice" || charge.ReconciledAt is not null &&
                    !string.IsNullOrWhiteSpace(charge.ReconciliationBasis));
        if (charge.Actual is not null || charge.ConfirmedAt is not null || charge.ReconciledAt is not null ||
            charge.CostSource is not null || charge.ReconciliationBasis is not null) return false;
        if (charge.State == CloudChargeState.Unknown)
            return charge.ReportedCurrency != charge.Currency;
        return !charge.ResponseReceived && charge.InputTokens is null && charge.OutputTokens is null &&
            charge.ReasoningTokens is null && charge.ReportedAmount is null && charge.Failure is null &&
            charge.InferenceSucceeded is null;
    }

    private void Write(Journal journal) => JsonRecognitionStore.WriteAtomic(_path, journal with { Version = CurrentVersion });
}
