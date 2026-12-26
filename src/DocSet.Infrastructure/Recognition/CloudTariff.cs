using System.Globalization;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public enum CloudBillingUnit { InputToken, OutputToken, Image, Page, Request, ReasoningToken, InputByte, Other }

public sealed record CloudRate(CloudBillingUnit Unit, decimal Amount, int Per = 1, string? Component = null,
    int? MaximumUnits = null);

public sealed record CloudTariff(string Currency, string Source, DateTimeOffset RetrievedAt, DateTimeOffset ValidUntil,
    string Version, CloudRate[] Rates, int? InputTokenLimit = null, int? ReasoningTokenLimit = null,
    bool ContractBound = false)
{
    internal bool IsValid() =>
        Currency is { Length: 3 } && Currency.All(char.IsAsciiLetterUpper) &&
        Uri.TryCreate(Source, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0 && Version is { Length: > 0 and <= 128 } &&
        ValidUntil > RetrievedAt && Rates is { Length: > 0 and <= 32 } && InputTokenLimit is null or > 0 &&
        ReasoningTokenLimit is null or >= 0 &&
        Rates.All(rate => rate is not null && Enum.IsDefined(rate.Unit) && rate.Amount is >= 0 and <= 1_000_000 &&
            rate.Per > 0 && rate.MaximumUnits is null or >= 0 &&
            (rate.Unit != CloudBillingUnit.Other || !string.IsNullOrWhiteSpace(rate.Component))) &&
        Rates.Select(rate => (rate.Unit, rate.Component)).Distinct().Count() == Rates.Length;
}

public sealed record CloudCostEstimate(string Currency, decimal? Indicative, decimal? UpperBound, string? TariffVersion,
    bool IsManual, bool IsStale, decimal? LocalReserve)
{
    public string Describe() => IsStale ? "Тариф устарел. Текущая стоимость неизвестна." :
        IsManual && LocalReserve is { } manual ? $"Ручная оценка резерва {manual:G} {Currency}. Фактическое списание может быть выше." :
        UpperBound is { } maximum ? $"Верхняя оценка {maximum:G} {Currency}. Тариф {TariffVersion}." :
        Indicative is { } estimate ? $"Ориентировочная стоимость {estimate:G} {Currency}. Верхняя граница не подтверждена." :
        "Стоимость неизвестна.";
}

internal readonly record struct CloudBillableRequest(int Pages, int Images, int PayloadBytes, int TextBytes, int OutputTokens);

internal static class CloudTariffEstimator
{
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    public static CloudCostEstimate Estimate(CloudRequestCeiling ceiling, CloudBillableRequest request, DateTimeOffset now,
        bool verifiedContract)
    {
        if (ceiling.Tariff is not { } tariff)
            return new(ceiling.Currency, ceiling.AllowManualEstimate ? ceiling.UpperBound : null, null, null, ceiling.AllowManualEstimate, false,
                ceiling.AllowManualEstimate ? ceiling.UpperBound : null);

        bool stale = tariff.ValidUntil <= now || tariff.RetrievedAt > now + FutureTolerance;
        decimal indicative = 0;
        decimal bound = 0;
        // Settings and catalogue entries contain price assertions, with no evidence of what
        // a specific provider route can charge for this multimodal payload.
        bool bounded = verifiedContract && tariff.ContractBound && !stale;
        foreach (var rate in tariff.Rates)
        {
            int? maximumUnits = rate.Unit switch
            {
                CloudBillingUnit.InputToken => tariff.InputTokenLimit,
                CloudBillingUnit.OutputToken => request.OutputTokens,
                CloudBillingUnit.Image => request.Images,
                CloudBillingUnit.Page => request.Pages,
                CloudBillingUnit.Request => 1,
                CloudBillingUnit.ReasoningToken => tariff.ReasoningTokenLimit,
                CloudBillingUnit.InputByte => request.PayloadBytes,
                _ => rate.MaximumUnits
            };
            int indicativeUnits = rate.Unit == CloudBillingUnit.InputToken
                ? (request.TextBytes + 3) / 4
                : maximumUnits ?? 0;
            indicative += rate.Amount * indicativeUnits / rate.Per;
            if (maximumUnits is { } units) bound += rate.Amount * units / rate.Per;
            else if (rate.Amount != 0) bounded = false;
        }
        decimal? upper = bounded ? bound : null;
        // Two positive rates require a verified definition of separately billed reasoning.
        // Completion usage often already includes reasoning.
        bool ambiguousOutputPrice = !verifiedContract && tariff.Rates.Any(rate => rate is { Unit: CloudBillingUnit.OutputToken, Amount: > 0 }) &&
            tariff.Rates.Any(rate => rate is { Unit: CloudBillingUnit.ReasoningToken, Amount: > 0 });
        bool manual = upper is null && ceiling.AllowManualEstimate;
        return new(ceiling.Currency, ambiguousOutputPrice ? null : indicative, upper, tariff.Version, manual, stale && !manual,
            upper is { } maximum ? maximum <= ceiling.UpperBound ? maximum : null : manual ? ceiling.UpperBound : null);
    }

    internal static CloudTariff? ReadOpenRouterCatalogTariff(System.Text.Json.JsonElement pricing, DateTimeOffset retrieved,
        string version, int? context)
    {
        if (pricing.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        var rates = new List<CloudRate>();
        foreach (var item in pricing.EnumerateObject())
        {
            string? amountText = item.Value.ValueKind == System.Text.Json.JsonValueKind.String ? item.Value.GetString() : item.Value.GetRawText();
            if (!decimal.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) ||
                amount is < 0 or > 1_000_000) return null;
            var unit = item.Name switch
            {
                "prompt" => CloudBillingUnit.InputToken,
                "completion" => CloudBillingUnit.OutputToken,
                "image" => CloudBillingUnit.Image,
                "request" => CloudBillingUnit.Request,
                "internal_reasoning" => CloudBillingUnit.ReasoningToken,
                _ => CloudBillingUnit.Other
            };
            rates.Add(new(unit, amount, Component: item.Name));
        }
        if (!rates.Any(r => r.Unit == CloudBillingUnit.InputToken) || !rates.Any(r => r.Unit == CloudBillingUnit.OutputToken))
            return null;
        var tariff = new CloudTariff("USD", "https://openrouter.ai/docs/api/api-reference/models/get-models",
            retrieved, retrieved.AddHours(24), version, rates.ToArray(), context);
        return tariff.IsValid() ? tariff : null;
    }
}
