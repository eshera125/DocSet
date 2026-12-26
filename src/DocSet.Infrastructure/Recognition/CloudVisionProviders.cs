using System.Text.Json;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public sealed class OpenRouterVisionProvider(CloudVisionHttp http) : IAutomaticVisionProvider
{
    public CloudProviderKind Kind => CloudProviderKind.OpenRouter;
    public void ValidateRouteTag(CloudProfile profile, string tag) => http.ValidateRouteTag(profile, tag);

    public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        OpenAiVisionRequest.SendAsync(http, profile, input, Kind, cancellationToken);

    public Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        OpenAiVisionRequest.SendAsync(http, profile, input, Kind, cancellationToken, automatic: true);
}

public sealed class OpenAiCompatibleVisionProvider(CloudVisionHttp http) : IAutomaticVisionProvider
{
    public CloudProviderKind Kind => CloudProviderKind.OpenAiCompatible;
    public void ValidateRouteTag(CloudProfile profile, string tag) => http.ValidateRouteTag(profile, tag);

    public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        OpenAiVisionRequest.SendAsync(http, profile, input, Kind, cancellationToken);

    public Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        OpenAiVisionRequest.SendAsync(http, profile, input, Kind, cancellationToken, automatic: true);
}

internal static class OpenAiVisionRequest
{
    internal static Task<CloudReply> SendAsync(CloudVisionHttp http, CloudProfile profile, CloudRequest input,
        CloudProviderKind kind, CancellationToken cancellationToken, bool automatic = false)
    {
        CloudVisionPayload.Check(profile, input, kind);
        bool openRouter = kind == CloudProviderKind.OpenRouter;
        var schema = automatic ? AutomaticRequisiteSchema.Schema : CloudRequisiteSchema.Schema;
        var format = profile.Output == CloudOutputFormat.JsonSchema
            ? (object)new { type = "json_schema", json_schema = new { name = "docset_requisites", strict = true, schema } }
            : new { type = "json_object" };
        string system = automatic ? AutomaticRequisiteSchema.Prompt(input.KindHint, profile.Output == CloudOutputFormat.JsonObject) :
            CloudRequisiteSchema.SystemPrompt(input.KindHint, input.Testing || profile.Output == CloudOutputFormat.JsonObject);
        var parts = new List<object>();
        foreach (var page in input.Pages)
        {
            parts.Add(new { type = "text", text = CloudVisionPayload.PageLabel(page, input.Mode) });
            parts.Add(new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(page.Jpeg) } });
        }
        var payload = new Dictionary<string, object>
        {
            ["model"] = profile.Model,
            ["messages"] = new object[] { new { role = "system", content = system }, new { role = "user", content = parts } },
            ["response_format"] = format,
            [(input.Route?.TokenParameter ?? (openRouter ? CloudTokenParameter.MaxTokens : profile.TokenParameter)) ==
                CloudTokenParameter.MaxTokens ? "max_tokens" : "max_completion_tokens"] = profile.MaxOutputTokens,
            ["stream"] = false
        };
        if (openRouter)
        {
            var routing = new Dictionary<string, object>
            {
                ["require_parameters"] = true, ["allow_fallbacks"] = false, ["data_collection"] = "deny", ["zdr"] = true
            };
            if (input.Route is { } route) routing["only"] = new[] { route.Tag };
            payload["provider"] = routing;
            payload["usage"] = new { include = true };
        }
        else if (profile.EnableThinking is { } thinking) payload["enable_thinking"] = thinking;
        return http.PostAsync(profile, "chat/completions", payload, (json, model) => Parse(json, model, openRouter),
            gemini: false, cancellationToken, input, automatic);
    }

    internal static CloudReply Parse(JsonElement root, string model, bool openRouter)
    {
        var consumed = Usage(root, openRouter);
        var choice = Choice(root);
        if (choice.ValueKind != JsonValueKind.Object)
            throw Reject(CloudFailure.InvalidResponse, CloudResponseIssue.InvalidEnvelope, "$.choices[0]");
        var message = CloudVisionPayload.Property(choice, "message");
        var finish = CloudVisionPayload.Property(choice, "finish_reason");
        if (finish.ValueKind != JsonValueKind.String)
            throw Reject(CloudFailure.InvalidResponse, CloudResponseIssue.InvalidEnvelope, "$.choices[0].finish_reason");
        if (finish.GetString() == "length")
            throw Reject(CloudFailure.Refused, CloudResponseIssue.Incomplete, "$.choices[0].finish_reason");
        if (finish.GetString() == "error")
            throw Reject(CloudFailure.Rejected, CloudResponseIssue.ProviderError, "$.choices[0].finish_reason");
        if (finish.GetString() != "stop")
            throw Reject(CloudFailure.Refused, CloudResponseIssue.Refusal, "$.choices[0].finish_reason");
        if (message.ValueKind != JsonValueKind.Object)
            throw Reject(CloudFailure.InvalidResponse, CloudResponseIssue.InvalidEnvelope, "$.choices[0].message");
        if (CloudVisionPayload.Property(message, "refusal").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw Reject(CloudFailure.Refused, CloudResponseIssue.Refusal, "$.choices[0].message.refusal");
        var content = CloudVisionPayload.Property(message, "content");
        if (content.ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))
            throw Reject(CloudFailure.InvalidResponse, CloudResponseIssue.WrongType, "$.choices[0].message.content");
        if (content.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString()))
            throw Reject(CloudFailure.InvalidResponse, CloudResponseIssue.MissingContent, "$.choices[0].message.content");
        string json = content.GetString()!;
        return new(json, CloudVisionPayload.Model(root, "model", model), consumed);

        CloudRequestException Reject(CloudFailure failure, CloudResponseIssue issue, string path) =>
            new(failure, consumed, issue, new(CloudResponseStage.Envelope, issue, path));
    }

    internal static JsonElement Choice(JsonElement root)
    {
        var choices = CloudVisionPayload.Property(root, "choices");
        return choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 ? choices[0] : default;
    }

    internal static CloudUsage Usage(JsonElement root, bool openRouter)
    {
        var usage = CloudVisionPayload.Property(root, "usage");
        var cost = CloudVisionPayload.Property(usage, "cost");
        return new(CloudVisionPayload.Tokens(usage, "prompt_tokens"), CloudVisionPayload.Tokens(usage, "completion_tokens"),
            openRouter && cost.ValueKind == JsonValueKind.Number && cost.TryGetDecimal(out decimal usd) && usd >= 0 ? usd : null,
            TotalTokens: CloudVisionPayload.Tokens(usage, "total_tokens"),
            ReasoningTokens: CloudVisionPayload.Tokens(CloudVisionPayload.Property(usage, "completion_tokens_details"), "reasoning_tokens"));
    }
}

public sealed class GeminiVisionProvider(CloudVisionHttp http) : IAutomaticVisionProvider
{
    public CloudProviderKind Kind => CloudProviderKind.Gemini;
    public void ValidateRouteTag(CloudProfile profile, string tag) => http.ValidateRouteTag(profile, tag);

    public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        SendAsync(profile, input, cancellationToken, automatic: false);

    public Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
        SendAsync(profile, input, cancellationToken, automatic: true);

    private Task<CloudReply> SendAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken, bool automatic)
    {
        CloudVisionPayload.Check(profile, input, Kind);
        var parts = new List<object>();
        foreach (var page in input.Pages)
        {
            parts.Add(new { text = CloudVisionPayload.PageLabel(page, input.Mode) });
            parts.Add(new { inlineData = new { mimeType = "image/jpeg", data = Convert.ToBase64String(page.Jpeg) } });
        }
        var payload = new
        {
            systemInstruction = new { parts = new[] { new { text = automatic ? AutomaticRequisiteSchema.Prompt(input.KindHint, false) :
                CloudRequisiteSchema.SystemPrompt(input.KindHint, input.Testing) } } },
            contents = new[] { new { role = "user", parts } },
            generationConfig = new
            {
                responseMimeType = "application/json", responseJsonSchema = automatic ? AutomaticRequisiteSchema.Schema : CloudRequisiteSchema.Schema,
                maxOutputTokens = profile.MaxOutputTokens
            }
        };
        return http.PostAsync(profile, "models/" + Uri.EscapeDataString(profile.Model) + ":generateContent", payload,
            Parse, gemini: true, cancellationToken, input, automatic);
    }

    internal static CloudReply Parse(JsonElement root, string model)
    {
        root.TryGetProperty("usageMetadata", out var usage);
        int? candidates = CloudVisionPayload.Tokens(usage, "candidatesTokenCount");
        int? thoughts = CloudVisionPayload.Tokens(usage, "thoughtsTokenCount");
        long combined = (long)candidates.GetValueOrDefault() + thoughts.GetValueOrDefault();
        int? output = (candidates.HasValue || thoughts.HasValue) && combined <= int.MaxValue ? (int)combined : null;
        var consumed = new CloudUsage(CloudVisionPayload.Tokens(usage, "promptTokenCount"), output,
            TotalTokens: CloudVisionPayload.Tokens(usage, "totalTokenCount"), ReasoningTokens: thoughts,
            VisibleOutputTokens: candidates);
        if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _))
            throw new CloudRequestException(CloudFailure.Refused, consumed);
        var candidate = root.GetProperty("candidates")[0];
        if (candidate.GetProperty("finishReason").GetString() != "STOP")
            throw new CloudRequestException(CloudFailure.Refused, consumed);
        string json = string.Concat(candidate.GetProperty("content").GetProperty("parts").EnumerateArray()
            .Where(part => !part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True)
            .Select(part => part.GetProperty("text").GetString()));
        return new(json, CloudVisionPayload.Model(root, "modelVersion", model), consumed);
    }
}

internal static class CloudVisionPayload
{
    internal static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    internal static void Check(CloudProfile profile, CloudRequest input, CloudProviderKind kind)
    {
        _ = CloudEndpoints.Validate(profile);
        if (profile.Provider != kind || !profile.Enabled || input.Pages.Count < 1 || input.Pages.Count > profile.MaxPages ||
            input.Route is { } route && (kind != CloudProviderKind.OpenRouter || !CloudEndpoints.IsModelId(route.Tag) ||
                !Enum.IsDefined(route.TokenParameter)) ||
            input.Pages.Any(page => page.Number < 1 || page.Jpeg.Length == 0 || page.Text?.Length > 12_000))
            throw new CloudRequestException(CloudFailure.Configuration);
        if (input.Pages.Sum(page => ((page.Jpeg.Length + 2L) / 3) * 4) >= profile.MaxRequestMiB * 1024L * 1024)
            throw new CloudRequestException(CloudFailure.TooLarge);
    }

    internal static string PageLabel(CloudPage page, CloudRecognitionMode mode) =>
        $"Страница оригинала {page.Number}." + (mode == CloudRecognitionMode.TextAndVision && page.Text is { Length: > 0 }
            ? "\nЛокальный текст страницы, возможны ошибки OCR:\n" + page.Text : "");

    internal static int? Tokens(JsonElement usage, string key) =>
        usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(key, out var item) &&
        item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int tokens) && tokens >= 0 ? tokens : null;

    internal static string Model(JsonElement response, string property, string requested)
    {
        if (response.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String &&
            item.GetString() is { Length: <= 160 } model && model.StartsWith(requested + "-", StringComparison.Ordinal) &&
            model[requested.Length..].All(c => char.IsAsciiDigit(c) || c is '-' or '.'))
            return model;
        return requested;
    }
}
