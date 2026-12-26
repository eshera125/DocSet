using System.Globalization;
using System.Text.Json;
using DocSet.Application.AI;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

/// <summary>
/// Реализация <see cref="IAiTransportAdapter"/> поверх единого защищённого транспорта <see cref="CloudVisionHttp"/>
/// со стратегией <see cref="CloudAdmissionStrategy.ProviderManaged"/> для всех трёх адаптеров провайдеров
/// (OpenRouter, OpenAiCompatible, Gemini) и любых разделов-потребителей.
/// </summary>
public sealed class CloudAiTransportAdapter : IAiTransportAdapter
{
    private readonly AiProfileStore _store;
    private readonly HttpMessageHandler? _testHandler;
    private readonly bool _capture;
    private readonly TimeSpan? _timeout;

    public CloudAiTransportAdapter(AiProfileStore store, bool capture = false, TimeSpan? timeout = null)
        : this(store, handler: null, capture: capture, timeout: timeout)
    {
    }

    internal CloudAiTransportAdapter(AiProfileStore store, HttpMessageHandler? handler, bool capture = false, TimeSpan? timeout = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _testHandler = handler;
        _capture = capture;
        _timeout = timeout;
    }

    public async Task<AiTransportOutcome> ExecuteAsync(AiTransportInvocation invocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var snapshot = invocation.Snapshot;
        var request = invocation.Request;

        if (!snapshot.Allows(request.Purpose) || snapshot.Route is null || snapshot.ProfileId is not { } profileId)
        {
            return new AiTransportOutcome(
                Succeeded: false,
                Failure: CloudFailure.ConsentRevoked,
                DiagnosticMessage: AiAccessSnapshot.DefaultUnavailableDetail(AiAccessUnavailableReason.PolicyRevoked),
                TransportInvoked: false);
        }

        var route = snapshot.Route;
        var profile = new CloudProfile(
            profileId,
            snapshot.ProfileName ?? "Активный профиль",
            route.Provider,
            route.Endpoint,
            invocation.EffectiveModel,
            route.OutputFormat,
            route.TokenParameter,
            route.MaxPages,
            route.MaxRequestMiB,
            route.MaxOutputTokens,
            Enabled: true,
            EnableThinking: route.EnableThinking);

        var images = request.Images ?? Array.Empty<AiInputImage>();
        if (images.Count > profile.MaxPages)
        {
            return new AiTransportOutcome(
                Succeeded: false,
                Failure: CloudFailure.TooLarge,
                DiagnosticMessage: new CloudRequestException(CloudFailure.TooLarge).Message,
                TransportInvoked: false);
        }

        if (images.Count == 0 && string.IsNullOrWhiteSpace(request.UserContent))
        {
            return new AiTransportOutcome(
                Succeeded: false,
                Failure: CloudFailure.Configuration,
                DiagnosticMessage: new CloudRequestException(CloudFailure.Configuration).Message,
                TransportInvoked: false);
        }

        long base64Total = 0;
        foreach (var image in images)
        {
            if (image.Index < 1 || image.JpegBytes.Length == 0 || image.ExtractedText?.Length > 12_000)
            {
                return new AiTransportOutcome(
                    Succeeded: false,
                    Failure: CloudFailure.Configuration,
                    DiagnosticMessage: new CloudRequestException(CloudFailure.Configuration).Message,
                    TransportInvoked: false);
            }
            base64Total += ((image.JpegBytes.Length + 2L) / 3) * 4;
            if (base64Total >= profile.MaxRequestMiB * 1024L * 1024)
            {
                return new AiTransportOutcome(
                    Succeeded: false,
                    Failure: CloudFailure.TooLarge,
                    DiagnosticMessage: new CloudRequestException(CloudFailure.TooLarge).Message,
                    TransportInvoked: false);
            }
        }

        JsonDocument? schemaDoc = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(request.OutputJsonSchema))
            {
                try { schemaDoc = JsonDocument.Parse(request.OutputJsonSchema, new JsonDocumentOptions { MaxDepth = 16 }); }
                catch (JsonException)
                {
                    return new AiTransportOutcome(
                        Succeeded: false,
                        Failure: CloudFailure.Configuration,
                        DiagnosticMessage: new CloudRequestException(CloudFailure.Configuration).Message,
                        TransportInvoked: false);
                }
            }

            if (route.RouteTag is { Length: > 0 } tag &&
                (profile.Provider != CloudProviderKind.OpenRouter || !CloudEndpoints.IsModelId(tag)))
            {
                return new AiTransportOutcome(
                    Succeeded: false,
                    Failure: CloudFailure.Configuration,
                    DiagnosticMessage: new CloudRequestException(CloudFailure.Configuration).Message,
                    TransportInvoked: false);
            }

            var (httpRoute, payload, parse, gemini) = BuildWireRequest(profile, route, request, images, schemaDoc?.RootElement);
            var outgoingTexts = CollectOutgoingTexts(route, request, images, schemaDoc?.RootElement);

            using var http = _testHandler is null
                ? _store.CreateProviderManagedTransport(snapshot, request.Purpose, _capture, _timeout)
                : _store.CreateProviderManagedTransport(snapshot, request.Purpose, _testHandler, _capture, _timeout, disposeHandler: false);

            var reply = await http.PostStructuredAsync(
                profile,
                httpRoute,
                payload,
                parse,
                gemini,
                cancellationToken,
                invocation.OperationId,
                invocation.AttemptId,
                snapshot.PolicyRevision,
                images.Count,
                (int)Math.Min(int.MaxValue, base64Total),
                outgoingTexts,
                request.RepeatApproval,
                request.ConfirmAdditionalCharge).ConfigureAwait(false);

            return new AiTransportOutcome(
                Succeeded: true,
                RawJson: reply.Json,
                Usage: reply.Usage,
                ResponseMetadata: reply.Response,
                TransportInvoked: true);
        }
        catch (CloudRequestException error)
        {
            bool dispatched = error.Dispatched ?? (error.Response is not null);
            return new AiTransportOutcome(
                Succeeded: false,
                Usage: error.Usage,
                ResponseMetadata: error.Response,
                Failure: error.Failure,
                IsInvalidResponse: error.Failure == CloudFailure.InvalidResponse,
                IsOutcomeUnknown: error.Failure is CloudFailure.Timeout or CloudFailure.Transport,
                DiagnosticMessage: error.Message,
                RepeatApproval: error.RepeatApproval,
                TransportInvoked: dispatched);
        }
        finally
        {
            schemaDoc?.Dispose();
        }
    }

    private static (string Route, object Payload, Func<JsonElement, string, CloudReply> Parse, bool Gemini) BuildWireRequest(
        CloudProfile profile,
        AiRouteDescriptor route,
        AiStructuredRequest request,
        IReadOnlyList<AiInputImage> images,
        JsonElement? parsedSchema)
    {
        if (profile.Provider == CloudProviderKind.Gemini)
        {
            var parts = new List<object>();
            if (!string.IsNullOrWhiteSpace(request.UserContent))
                parts.Add(new { text = request.UserContent });
            foreach (var image in images)
            {
                parts.Add(new { text = ImageLabel(image) });
                parts.Add(new { inlineData = new { mimeType = "image/jpeg", data = Convert.ToBase64String(image.JpegBytes.Span) } });
            }

            var generationConfig = new Dictionary<string, object>
            {
                ["responseMimeType"] = "application/json",
                ["maxOutputTokens"] = profile.MaxOutputTokens
            };
            if (parsedSchema is { } schema)
                generationConfig["responseJsonSchema"] = schema;

            var geminiPayload = new
            {
                systemInstruction = new { parts = new[] { new { text = request.SystemInstruction } } },
                contents = new[] { new { role = "user", parts } },
                generationConfig
            };

            return (
                "models/" + Uri.EscapeDataString(profile.Model) + ":generateContent",
                geminiPayload,
                GeminiVisionProvider.Parse,
                Gemini: true);
        }

        bool openRouter = profile.Provider == CloudProviderKind.OpenRouter;
        var userParts = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.UserContent))
            userParts.Add(new { type = "text", text = request.UserContent });
        foreach (var image in images)
        {
            userParts.Add(new { type = "text", text = ImageLabel(image) });
            userParts.Add(new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(image.JpegBytes.Span) } });
        }

        object format = profile.Output == CloudOutputFormat.JsonSchema && parsedSchema is { } jsonSchema
            ? new
            {
                type = "json_schema",
                json_schema = new
                {
                    name = string.IsNullOrWhiteSpace(request.OutputSchemaName) ? "docset_ai_response" : request.OutputSchemaName.Trim(),
                    strict = true,
                    schema = jsonSchema
                }
            }
            : new { type = "json_object" };

        var tokenParam = openRouter && route.RouteTag is null
            ? CloudTokenParameter.MaxTokens
            : profile.TokenParameter;

        var payload = new Dictionary<string, object>
        {
            ["model"] = profile.Model,
            ["messages"] = new object[]
            {
                new { role = "system", content = request.SystemInstruction },
                new { role = "user", content = userParts }
            },
            ["response_format"] = format,
            [tokenParam == CloudTokenParameter.MaxTokens ? "max_tokens" : "max_completion_tokens"] = profile.MaxOutputTokens,
            ["stream"] = false
        };

        if (openRouter)
        {
            var routing = new Dictionary<string, object>
            {
                ["require_parameters"] = true,
                ["allow_fallbacks"] = false,
                ["data_collection"] = "deny",
                ["zdr"] = true
            };
            if (!string.IsNullOrWhiteSpace(route.RouteTag))
                routing["only"] = new[] { route.RouteTag.Trim() };
            payload["provider"] = routing;
            payload["usage"] = new { include = true };
        }
        else if (profile.EnableThinking is { } thinking)
        {
            payload["enable_thinking"] = thinking;
        }

        return (
            "chat/completions",
            payload,
            (json, model) => OpenAiVisionRequest.Parse(json, model, openRouter),
            Gemini: false);
    }

    private static string ImageLabel(AiInputImage image) =>
        string.Create(CultureInfo.InvariantCulture, $"Изображение {image.Index}.") +
        (image.ExtractedText is { Length: > 0 } text ? "\nЛокальный текст:\n" + text : string.Empty);

    private static IEnumerable<string?> CollectOutgoingTexts(
        AiRouteDescriptor route,
        AiStructuredRequest request,
        IReadOnlyList<AiInputImage> images,
        JsonElement? schema)
    {
        yield return route.RouteTag;
        yield return request.SystemInstruction;
        yield return request.UserContent;
        yield return request.OutputSchemaName;
        yield return request.OutputJsonSchema;
        if (schema is { } root)
            foreach (var text in SchemaTexts(root))
                yield return text;
        foreach (var image in images)
            yield return image.ExtractedText;
    }

    private static IEnumerable<string?> SchemaTexts(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var text in SchemaTexts(property.Value)) yield return text;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    foreach (var text in SchemaTexts(item)) yield return text;
                break;
            case JsonValueKind.String:
                yield return element.GetString();
                break;
        }
    }
}
