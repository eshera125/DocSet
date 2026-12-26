using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public sealed record OpenRouterModel(string Id, string Name, string Author, bool ImageInput, bool JsonObject,
    bool JsonSchema, int ContextLength, bool TextOutput, CloudTariff? Tariff = null);

public sealed record OpenRouterCatalogSnapshot(DateTimeOffset? UpdatedAt, IReadOnlyList<OpenRouterModel> Models,
    bool Cached = false, string? Notice = null)
{
    public IEnumerable<OpenRouterModel> Search(string query, bool visionOnly, IReadOnlyDictionary<string, DateTimeOffset> recent)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Models.Where(model => (!visionOnly || model.ImageInput) && terms.All(term =>
                model.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                model.Author.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                model.Id.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(model => recent.GetValueOrDefault(model.Id))
            .ThenBy(model => model.Name, StringComparer.CurrentCultureIgnoreCase);
    }
}

public sealed record OpenRouterCompatibility(bool ImageInput, bool TextOutput, bool JsonObject, bool JsonSchema, bool PolicyRoute,
    OpenRouterRoute? ObjectRoute, OpenRouterRoute? SchemaRoute)
{
    public OpenRouterRoute? Route(CloudOutputFormat output) => output == CloudOutputFormat.JsonSchema ? SchemaRoute : ObjectRoute;

    public string Explanation(CloudOutputFormat output)
    {
        if (!ImageInput) return "Модель не принимает изображения. Выберите Vision-модель.";
        if (!TextOutput) return "Модель не возвращает текст. Для извлечения реквизитов выберите Vision-модель с текстовым ответом.";
        if (!PolicyRoute) return "OpenRouter не сообщил о доступном маршруте Zero Data Retention. Выберите другую модель или профиль.";
        var route = Route(output);
        if (route is not null) return $"Найден маршрут {route.Tag} с Zero Data Retention. При отправке действует запрет сбора данных.";
        string format = output == CloudOutputFormat.JsonSchema ? "JSON Schema" : "JSON Object";
        return $"Для {format} не найден маршрут, совместимый с настройками запроса и Zero Data Retention." +
            (output == CloudOutputFormat.JsonSchema && ObjectRoute is not null
                ? " Выберите JSON Object или другой профиль." : " Выберите другую модель или профиль.");
    }
}

public sealed class OpenRouterCatalog(CloudVisionHttp http, string directory)
{
    private readonly string _cache = Path.Combine(directory, "openrouter-models.json");

    public OpenRouterCatalogSnapshot ReadCache()
    {
        try
        {
            return AiTestingJson.Read<OpenRouterCatalogSnapshot>(_cache) is { Models.Count: > 0 } saved &&
                saved.Models.All(model => model is not null && model.Id is not null && model.Name is not null && model.Author is not null) && saved.Models.Select(model => model.Id).Distinct().Count() == saved.Models.Count
                ? saved with { Cached = true } : new(null, []);
        }
        catch (Exception error) when (AiTestingJson.IsFileError(error))
        { return new(null, [], Notice: "Сохранённый каталог недоступен. Можно ввести ID вручную."); }
    }

    public async Task<OpenRouterCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var json = await http.GetOpenRouterMetadataAsync("models", null, cancellationToken).ConfigureAwait(false);
            var retrieved = DateTimeOffset.UtcNow;
            var rawModels = json.RootElement.GetProperty("data");
            if (rawModels.ValueKind != JsonValueKind.Array) throw new CloudRequestException(CloudFailure.InvalidResponse);
            var models = rawModels.EnumerateArray().Select(item => ReadModel(item, retrieved))
                .OfType<OpenRouterModel>().DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
            if (models.Length == 0) throw new CloudRequestException(CloudFailure.InvalidResponse);
            var previous = ReadCache().Models.ToDictionary(item => item.Id, StringComparer.Ordinal);
            models = models.Select(model => model.Tariff is null && previous.GetValueOrDefault(model.Id)?.Tariff is { } saved
                ? model with { Tariff = saved } : model).ToArray();
            var snapshot = new OpenRouterCatalogSnapshot(retrieved, models);
            try { AiTestingJson.Write(_cache, snapshot); }
            catch (Exception error) when (AiTestingJson.IsFileError(error))
            { return snapshot with { Notice = "Каталог загружен. Не удалось сохранить копию для работы без сети." }; }
            return snapshot;
        }
        catch (Exception error) when (error is CloudRequestException or InvalidOperationException or KeyNotFoundException)
        {
            var saved = ReadCache();
            return saved with { Notice = saved.Cached ? "Каталог OpenRouter недоступен. Показана сохранённая копия." :
                "Каталог OpenRouter недоступен. Введите ID модели вручную." };
        }
    }

    public async Task<OpenRouterCompatibility> CheckAsync(CloudProfile profile, CancellationToken cancellationToken)
    {
        if (profile.Provider != CloudProviderKind.OpenRouter || !CloudEndpoints.IsModelId(profile.Model) || profile.Model.Count(c => c == '/') != 1)
            throw new CloudRequestException(CloudFailure.ModelUnavailable);
        try
        {
            using var json = await http.GetOpenRouterMetadataAsync($"models/{profile.Model}/endpoints", profile,
                cancellationToken).ConfigureAwait(false);
            var data = json.RootElement.GetProperty("data");
            if (String(data, "id") != profile.Model) throw new CloudRequestException(CloudFailure.ModelUnavailable);
            var endpoints = ReadRoutes(data.GetProperty("endpoints"), profile.Model).ToArray();
            if (endpoints.Length == 0) throw new CloudRequestException(CloudFailure.ModelUnavailable);
            bool image = HasModality(data, "input_modalities", "image");
            bool text = HasModality(data, "output_modalities", "text");
            bool jsonObject = endpoints.Any(route => route.JsonObject);
            bool jsonSchema = endpoints.Any(route => route.JsonSchema);
            if (!image || !text) return new(image, text, jsonObject, jsonSchema, false, null, null);

            using var zdr = await http.GetOpenRouterMetadataAsync("endpoints/zdr", profile,
                cancellationToken).ConfigureAwait(false);
            var privateEndpoints = ReadRoutes(zdr.RootElement.GetProperty("data"), profile.Model).ToLookup(route => route.Tag);
            var policyRoutes = (from route in endpoints
                from eligible in privateEndpoints[route.Tag]
                select new Endpoint(route.Tag, route.JsonObject && eligible.JsonObject, route.JsonSchema && eligible.JsonSchema,
                    route.MaxTokens && eligible.MaxTokens, route.MaxCompletionTokens && eligible.MaxCompletionTokens,
                    Math.Min(route.OutputLimit, eligible.OutputLimit))).ToArray();
            OpenRouterRoute? Pick(Func<Endpoint, bool> supports) => policyRoutes
                .Where(route => supports(route) && (route.MaxTokens || route.MaxCompletionTokens) &&
                    route.OutputLimit >= profile.MaxOutputTokens)
                .OrderBy(route => route.Tag, StringComparer.Ordinal)
                .Select(route => new OpenRouterRoute(route.Tag, route.MaxTokens ? CloudTokenParameter.MaxTokens : CloudTokenParameter.MaxCompletionTokens))
                .FirstOrDefault();
            return new(true, true, jsonObject, jsonSchema, policyRoutes.Length > 0, Pick(route => route.JsonObject), Pick(route => route.JsonSchema));
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
        { throw new CloudRequestException(CloudFailure.InvalidResponse); }
    }

    private sealed record Endpoint(string Tag, bool JsonObject, bool JsonSchema, bool MaxTokens, bool MaxCompletionTokens, int OutputLimit);

    private static IEnumerable<Endpoint> ReadRoutes(JsonElement data, string model)
    {
        foreach (var item in data.EnumerateArray())
        {
            if (String(item, "model_id") != model || String(item, "tag") is not { } tag || !CloudEndpoints.IsModelId(tag) ||
                Number(item, "status") != 0 || item.TryGetProperty("input_modalities", out var input) &&
                input.ValueKind == JsonValueKind.Array && !Contains(input, "image")) continue;
            item.TryGetProperty("supported_parameters", out var parameters);
            yield return new(tag, Contains(parameters, "response_format"), Contains(parameters, "structured_outputs"),
                Contains(parameters, "max_tokens"), Contains(parameters, "max_completion_tokens"),
                Number(item, "max_completion_tokens") ?? int.MaxValue);
        }
    }

    private static OpenRouterModel? ReadModel(JsonElement item, DateTimeOffset retrieved)
    {
        string? id = String(item, "id");
        if (id is null || !CloudEndpoints.IsModelId(id) || id.Count(c => c == '/') != 1) return null;
        string? name = String(item, "name");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl)) name = id;
        string author = id[..id.IndexOf('/')];
        item.TryGetProperty("supported_parameters", out var parameters);
        var pricing = CloudVisionPayload.Property(item, "pricing");
        var context = Number(item, "context_length");
        string? version = pricing.ValueKind == JsonValueKind.Object
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pricing.GetRawText()))) : null;
        var tariff = version is null ? null : CloudTariffEstimator.ReadOpenRouterCatalogTariff(pricing, retrieved, version, context);
        return new(id, name, author, HasModality(item, "input_modalities", "image"), Contains(parameters, "response_format"),
            Contains(parameters, "structured_outputs"), context ?? 0, HasModality(item, "output_modalities", "text"), tariff);
    }

    private static bool HasModality(JsonElement model, string key, string modality) => model.TryGetProperty("architecture", out var architecture) &&
        architecture.ValueKind == JsonValueKind.Object && architecture.TryGetProperty(key, out var modalities) && Contains(modalities, modality);

    private static bool Contains(JsonElement list, string value) => list.ValueKind == JsonValueKind.Array &&
        list.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == value);

    private static string? String(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
}
