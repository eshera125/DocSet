using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public interface ICloudKeys
{
    string? Read(CloudProfile profile);
    IReadOnlyList<string> ReadKnownSecrets() => [];
}

public interface IAutomaticResponseCapture
{
    bool SaveIfEnabled(Guid attemptId, string content);
}

public static partial class CloudEndpoints
{
    public const string OpenRouter = "https://openrouter.ai/api/v1";
    public const string Gemini = "https://generativelanguage.googleapis.com/v1beta";
    public const string OpenAi = "https://api.openai.com/v1";

    public static Uri Validate(CloudProfile profile)
    {
        if (profile.Id == Guid.Empty || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 100 ||
            profile.Name.Any(char.IsControl) || profile.Endpoint is not { Length: > 0 and <= 512 } ||
            !IsModelId(profile.Model) ||
            !Enum.IsDefined(profile.Provider) || !Enum.IsDefined(profile.Output) || !Enum.IsDefined(profile.TokenParameter) ||
            profile.MaxPages is < 1 or > CloudProfile.PageLimit || profile.MaxRequestMiB is < 1 or > CloudProfile.RequestLimitMiB ||
            profile.MaxOutputTokens is < 256 or > CloudProfile.OutputTokenLimit ||
            !Uri.TryCreate(profile.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IsDefaultPort || !uri.IdnHost.TrimEnd('.').Contains('.') ||
            uri.IdnHost.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 || uri.Query.Length > 0 ||
            !PathPattern().IsMatch(uri.AbsolutePath) || profile.Endpoint.Contains('\\') || profile.Endpoint.Contains('%'))
            throw new CloudRequestException(CloudFailure.Configuration);

        string address = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (profile.Provider == CloudProviderKind.OpenRouter && address != OpenRouter ||
            profile.Provider == CloudProviderKind.Gemini && (address != Gemini || profile.Output != CloudOutputFormat.JsonSchema ||
                profile.Model.Contains('/')))
            throw new CloudRequestException(CloudFailure.Configuration);
        return new(address + "/");
    }

    internal static bool IsModelId(string? value) => value is { Length: > 0 and <= 160 } && ModelPattern().IsMatch(value);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_.:@-]*(?:/[A-Za-z0-9][A-Za-z0-9_.:@-]*){0,3}\z",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex ModelPattern();

    [GeneratedRegex(@"\A/[A-Za-z0-9_/.-]*\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex PathPattern();
}

public sealed class CloudVisionHttp : IDisposable
{
    private readonly HttpClient _http;
    private readonly ICloudKeys _keys;
    private readonly TimeSpan _timeout;
    private readonly bool _validateCustomHosts;
    private readonly bool _requireFinancialApproval;
    private readonly IAutomaticResponseCapture? _capture;
    private readonly CloudBudgetLedger? _budget;
    private readonly CloudProcessingMode? _mode;
    private readonly CloudAdmissionStrategy _admission;
    private readonly Guid? _policyRevision;
    private readonly Func<CloudProfile, bool, bool>? _consentIsCurrent;
    private readonly Func<CloudProfile, bool, IDisposable?>? _authorizeDispatch;
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    private const int MaxResponseBytes = 512 * 1024;

    public CloudVisionHttp(ICloudKeys keys, CloudBudgetLedger budget, Func<CloudProfile, bool, IDisposable?> authorizeDispatch,
        TimeSpan? timeout = null, IAutomaticResponseCapture? capture = null,
        CloudProcessingMode mode = CloudProcessingMode.LocalOnly, Func<CloudProfile, bool, bool>? consentIsCurrent = null)
        : this(keys, CreateHandler(), timeout, capture, budget, true, mode, authorizeDispatch, consentIsCurrent,
            CloudAdmissionStrategy.BudgetManaged, null, validateCustomHosts: true)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(authorizeDispatch);
    }

    public static CloudVisionHttp CreateProviderManaged(
        ICloudKeys keys,
        CloudBudgetLedger budget,
        Func<CloudProfile, bool, IDisposable?> authorizeDispatch,
        Func<CloudProfile, bool, bool> consentIsCurrent,
        Guid? policyRevision = null,
        TimeSpan? timeout = null,
        IAutomaticResponseCapture? capture = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(authorizeDispatch);
        ArgumentNullException.ThrowIfNull(consentIsCurrent);
        return new CloudVisionHttp(keys, CreateHandler(), timeout, capture, budget,
            requireFinancialApproval: false, mode: null, authorizeDispatch: authorizeDispatch,
            consentIsCurrent: consentIsCurrent, admission: CloudAdmissionStrategy.ProviderManaged,
            policyRevision: policyRevision, validateCustomHosts: true);
    }

    internal static CloudVisionHttp CreateProviderManagedForTest(
        ICloudKeys keys,
        HttpMessageHandler handler,
        CloudBudgetLedger budget,
        Func<CloudProfile, bool, IDisposable?>? authorizeDispatch = null,
        Func<CloudProfile, bool, bool>? consentIsCurrent = null,
        Guid? policyRevision = null,
        TimeSpan? timeout = null,
        IAutomaticResponseCapture? capture = null,
        bool disposeHandler = true)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(budget);
        return new CloudVisionHttp(keys, handler, timeout, capture, budget,
            requireFinancialApproval: false, mode: null, authorizeDispatch: authorizeDispatch,
            consentIsCurrent: consentIsCurrent, admission: CloudAdmissionStrategy.ProviderManaged,
            policyRevision: policyRevision, validateCustomHosts: false, disposeHandler: disposeHandler);
    }

    // Offline contract tests control the transport and do not depend on DNS.
    internal CloudVisionHttp(ICloudKeys keys, HttpMessageHandler handler, TimeSpan? timeout = null,
        IAutomaticResponseCapture? capture = null, CloudBudgetLedger? budget = null, bool requireFinancialApproval = false,
        CloudProcessingMode? mode = null, Func<CloudProfile, bool, IDisposable?>? authorizeDispatch = null,
        Func<CloudProfile, bool, bool>? consentIsCurrent = null,
        CloudAdmissionStrategy admission = CloudAdmissionStrategy.BudgetManaged,
        Guid? policyRevision = null, bool validateCustomHosts = false, bool disposeHandler = true)
    {
        _keys = keys;
        _http = new(handler, disposeHandler) { Timeout = Timeout.InfiniteTimeSpan };
        _timeout = timeout ?? TimeSpan.FromSeconds(90);
        _capture = capture;
        _budget = budget;
        _mode = mode;
        _admission = admission;
        _policyRevision = policyRevision;
        _validateCustomHosts = validateCustomHosts;
        _authorizeDispatch = authorizeDispatch;
        _consentIsCurrent = consentIsCurrent;
        _requireFinancialApproval = requireFinancialApproval;
    }

    internal Task<CloudReply> PostAsync(CloudProfile profile, string route, object payload,
        Func<JsonElement, string, CloudReply> parse, bool gemini, CancellationToken cancellationToken,
        CloudRequest input, bool automatic = false)
    {
        int base64Bytes = input.Pages.Sum(page => (page.Jpeg.Length + 2) / 3 * 4);
        return PostCoreAsync(
            profile,
            route,
            payload,
            parse,
            gemini,
            cancellationToken,
            automatic,
            explicitOriginalConsent: input.ExplicitOriginalConsent,
            stillApproved: input.StillApproved,
            resolveOperationId: endpoint => input.OperationId ?? CloudOperationIdentity.Create(profile, endpoint.AbsoluteUri,
                ImageSourceKey(input.Pages), input.Mode, input.KindHint, input.Pages.Select(page => page.Number),
                automatic, input.Testing),
            attemptId: input.AttemptId,
            buildBillable: bodyLength => new CloudBillableRequest(input.Pages.Count, input.Pages.Count, bodyLength,
                Math.Max(0, bodyLength - base64Bytes), profile.MaxOutputTokens),
            budgetGroupId: input.BudgetGroupId,
            financialApproval: input.FinancialApproval,
            repeatApproval: input.RepeatApproval,
            confirmAdditionalCharge: input.ConfirmAdditionalCharge,
            authorizedBatchMaximum: input.AuthorizedBatchMaximum,
            policyRevision: input.PolicyRevision,
            outgoingTexts: input.Pages.Select(page => page.Text).Append(input.Route?.Tag));
    }

    internal Task<CloudReply> PostStructuredAsync(
        CloudProfile profile,
        string route,
        object payload,
        Func<JsonElement, string, CloudReply> parse,
        bool gemini,
        CancellationToken cancellationToken,
        Guid operationId,
        Guid attemptId,
        Guid policyRevision,
        int imageCount,
        int base64Bytes,
        IEnumerable<string?> outgoingTexts,
        CloudRepeatApproval? repeatApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        bool automatic = false)
    {
        return PostCoreAsync(
            profile,
            route,
            payload,
            parse,
            gemini,
            cancellationToken,
            automatic,
            explicitOriginalConsent: false,
            stillApproved: () => !cancellationToken.IsCancellationRequested,
            resolveOperationId: _ => operationId,
            attemptId: attemptId,
            buildBillable: bodyLength => new CloudBillableRequest(imageCount, imageCount, bodyLength,
                Math.Max(0, bodyLength - base64Bytes), profile.MaxOutputTokens),
            budgetGroupId: null,
            financialApproval: null,
            repeatApproval: repeatApproval,
            confirmAdditionalCharge: confirmAdditionalCharge,
            authorizedBatchMaximum: null,
            policyRevision: policyRevision,
            outgoingTexts: outgoingTexts);
    }

    private async Task<CloudReply> PostCoreAsync(
        CloudProfile profile,
        string route,
        object payload,
        Func<JsonElement, string, CloudReply> parse,
        bool gemini,
        CancellationToken cancellationToken,
        bool automatic,
        bool explicitOriginalConsent,
        Func<bool>? stillApproved,
        Func<Uri, Guid> resolveOperationId,
        Guid? attemptId,
        Func<int, CloudBillableRequest> buildBillable,
        Guid? budgetGroupId,
        CloudFinancialApproval? financialApproval,
        CloudRepeatApproval? repeatApproval,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge,
        decimal? authorizedBatchMaximum,
        Guid? policyRevision,
        IEnumerable<string?> outgoingTexts)
    {
        if (_admission != CloudAdmissionStrategy.ProviderManaged && _mode == CloudProcessingMode.LocalOnly)
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        if (_policyRevision == Guid.Empty || policyRevision == Guid.Empty ||
            _policyRevision is { } transportRevision && policyRevision is { } requestRevision && requestRevision != transportRevision)
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        Guid? effectivePolicyRevision = policyRevision ?? _policyRevision;
        var endpoint = CloudEndpoints.Validate(profile);
        string key = ReadKey(profile);
        var knownSecrets = KnownSecrets(key);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (body.Length > profile.MaxRequestMiB * 1024 * 1024)
            throw new CloudRequestException(CloudFailure.TooLarge, dispatched: false);
        if (knownSecrets.Any(secret => HasSecretText(profile.Model, secret) ||
                endpoint.AbsoluteUri.Contains(secret, StringComparison.Ordinal)) ||
            outgoingTexts.Any(text => ContainsOutgoingSecret(text, knownSecrets)))
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, route))
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Accept.Add(new("application/json"));
        if (gemini) request.Headers.Add("x-goog-api-key", key);
        else request.Headers.Authorization = new("Bearer", key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        using var watchStop = new CancellationTokenSource();
        Task? watch = null;
        bool profileConsentRequired = automatic && !explicitOriginalConsent;
        bool IsApproved() => _consentIsCurrent?.Invoke(profile, profileConsentRequired) != false;
        CloudResponseMetadata? metadata = null;
        CloudUsage? usage = null;
        CloudFailure? failure = null;
        CloudBudgetLedger.Reservation? reservation = null;
        bool sentToNetwork = false;
        try
        {
            if (_validateCustomHosts && profile.Provider == CloudProviderKind.OpenAiCompatible &&
                endpoint.IdnHost is not ("api.openai.com" or "dashscope-intl.aliyuncs.com" or "dashscope.aliyuncs.com"))
                await ValidatePublicHostAsync(endpoint.IdnHost, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            Task<HttpResponseMessage> sending;
            if (_budget is not null)
            {
                if (stillApproved?.Invoke() != true || !IsApproved())
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                string bodyHash = Convert.ToHexString(SHA256.HashData(body));
                byte[] requestHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + route + "\n" + bodyHash));
                string fingerprint = Convert.ToHexString(requestHash);
                var legacyId = new Guid(requestHash.AsSpan(0, 16));
                Guid operationId = resolveOperationId(endpoint);
                Guid resolvedAttemptId = attemptId ?? Guid.NewGuid();
                var billable = buildBillable(body.Length);
                bool requiresVerifiedPrice = automatic || budgetGroupId is not null;
                try { reservation = Reserve(repeatApproval); }
                catch (CloudRequestException error) when (error.RepeatApproval is not null && confirmAdditionalCharge is not null)
                {
                    if (!await confirmAdditionalCharge(error.RepeatApproval!, timeout.Token).ConfigureAwait(false)) throw;
                    timeout.Token.ThrowIfCancellationRequested();
                    reservation = Reserve(error.RepeatApproval);
                }

                CloudBudgetLedger.Reservation Reserve(CloudRepeatApproval? repeat) =>
                    _budget.Reserve(profile, operationId, resolvedAttemptId, billable, requiresVerifiedPrice, budgetGroupId,
                        fingerprint, legacyId, financialApproval, repeat,
                        requireApproval: _requireFinancialApproval, authorizedBatchMaximum: authorizedBatchMaximum,
                        mode: _mode, admission: _admission, policyRevision: effectivePolicyRevision);
                timeout.Token.ThrowIfCancellationRequested();
                if (stillApproved?.Invoke() != true || !IsApproved())
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                using var approval = _authorizeDispatch?.Invoke(profile, profileConsentRequired);
                if (_authorizeDispatch is not null && approval is null)
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                timeout.Token.ThrowIfCancellationRequested();
                reservation.MarkSending();
                sentToNetwork = true;
                sending = _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (_consentIsCurrent is not null) watch = WatchConsentAsync();
            }
            else
            {
                if (!IsApproved())
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                sentToNetwork = true;
                sending = _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (_consentIsCurrent is not null) watch = WatchConsentAsync();
            }
            using var response = await sending.ConfigureAwait(false);
            int status = (int)response.StatusCode;
            metadata = new(status);
            if (!response.IsSuccessStatusCode && profile.Provider != CloudProviderKind.OpenRouter)
                throw Reject(MapStatus(status), CloudResponseStage.Transport, CloudResponseIssue.HttpStatus, "$");
            try { await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false); }
            catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded ||
                response.Content.Headers.ContentLength > MaxResponseBytes)
            { throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Safety, CloudResponseIssue.ResponseLimit, "$"); }
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (bytes.Length > MaxResponseBytes)
                throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Safety, CloudResponseIssue.ResponseLimit, "$");
            metadata = metadata with { ResponseSha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
            using var json = ReadEnvelope(bytes, response.IsSuccessStatusCode ? null : MapStatus(status));
            var root = json.RootElement;
            string? captured = null;
            bool modelJsonValid = false;
            var choice = OpenAiVisionRequest.Choice(root);
            if (profile.Provider == CloudProviderKind.OpenRouter)
            {
                usage = OpenAiVisionRequest.Usage(root, openRouter: true);
                metadata = OpenRouterMetadata(metadata, root, choice, knownSecrets);
            }
            if (!IsApproved()) throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: sentToNetwork);
            if (knownSecrets.Any(secret => ContainsSecret(root, secret)))
                throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Safety, CloudResponseIssue.SecretInResponse, "$");
            if (profile.Provider == CloudProviderKind.OpenRouter)
            {
                if (automatic && response.IsSuccessStatusCode)
                {
                    var message = CloudVisionPayload.Property(choice, "message");
                    var content = CloudVisionPayload.Property(message, "content");
                    var refusal = CloudVisionPayload.Property(message, "refusal");
                    string? raw = content.ValueKind switch
                    {
                        JsonValueKind.String => content.GetString(),
                        JsonValueKind.Array or JsonValueKind.Object => content.GetRawText(),
                        _ => refusal.ValueKind == JsonValueKind.String ? refusal.GetString() : null
                    };
                    if (raw is not null)
                    {
                        captured = CloudRequisiteResponse.Normalize(raw);
                        modelJsonValid = CheckModelJson(captured, checkRaw: true);
                        if (attemptId is { } id && _capture is not null)
                            metadata = SaveDiagnostic(metadata, id, raw);
                    }
                }
            }
            if (!response.IsSuccessStatusCode)
                throw Reject(MapStatus(status), CloudResponseStage.Transport, CloudResponseIssue.HttpStatus, "$");
            var providerError = CloudVisionPayload.Property(root, "error");
            if (providerError.ValueKind != JsonValueKind.Undefined)
            {
                var code = CloudVisionPayload.Property(providerError, "code");
                throw Reject(code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int errorStatus)
                    ? MapStatus(errorStatus) : CloudFailure.Rejected, CloudResponseStage.Envelope, CloudResponseIssue.ProviderError, "$.error");
            }
            var result = parse(root, profile.Model);
            usage = result.Usage;
            if (!(captured is null ? CheckModelJson(CloudRequisiteResponse.Normalize(result.Json), checkRaw: false) : modelJsonValid))
                throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Json, CloudResponseIssue.InvalidJson, "$");
            if (!IsApproved()) throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: sentToNetwork);
            return result with { Response = metadata };
        }
        catch (CloudRequestException error)
        {
            failure = error.Failure;
            usage ??= error.Usage;
            bool dispatched = error.Dispatched ?? sentToNetwork;
            if (error.Response is null && metadata is not null || error.Dispatched is null)
                throw new CloudRequestException(error.Failure, usage, error.ResponseIssue, error.Problem,
                    error.Response ?? metadata, error.RepeatApproval, dispatched);
            throw;
        }
        catch (OperationCanceledException) when (!IsApproved())
        {
            failure = CloudFailure.ConsentRevoked;
            throw new CloudRequestException(failure.Value, usage, response: metadata, dispatched: sentToNetwork);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failure = CloudFailure.Timeout;
            throw new CloudRequestException(failure.Value, usage, response: metadata, dispatched: sentToNetwork);
        }
        catch (OperationCanceledException)
        {
            failure = CloudFailure.Cancelled;
            throw;
        }
        catch (InvalidDataException) when (_budget is not null && metadata is null)
        {
            failure = CloudFailure.BudgetUnavailable;
            throw new CloudRequestException(failure.Value, dispatched: sentToNetwork);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException or NotSupportedException)
        {
            failure = CloudFailure.Transport;
            throw new CloudRequestException(failure.Value, usage, response: metadata, dispatched: sentToNetwork);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            failure = CloudFailure.InvalidResponse;
            throw Reject(failure.Value, CloudResponseStage.Envelope, CloudResponseIssue.InvalidEnvelope, "$");
        }
        finally
        {
            await watchStop.CancelAsync().ConfigureAwait(false);
            if (watch is not null) await watch.ConfigureAwait(false);
            if (reservation is not null)
            {
                using (reservation) reservation.Complete(usage, metadata, failure);
            }
        }

        async Task WatchConsentAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            try
            {
                while (await timer.WaitForNextTickAsync(watchStop.Token).ConfigureAwait(false))
                {
                    if (IsApproved()) continue;
                    await timeout.CancelAsync().ConfigureAwait(false);
                    break;
                }
            }
            catch (OperationCanceledException) when (watchStop.IsCancellationRequested) { }
        }

        CloudRequestException Reject(CloudFailure failure, CloudResponseStage stage, CloudResponseIssue code, string path) =>
            new(failure, usage, code, new(stage, code, path), metadata, dispatched: sentToNetwork);

        JsonDocument ReadEnvelope(byte[] bytes, CloudFailure? failure)
        {
            try { return JsonDocument.Parse(bytes, new() { MaxDepth = 32 }); }
            catch (JsonException)
            {
                throw failure is { } httpFailure
                    ? Reject(httpFailure, CloudResponseStage.Transport, CloudResponseIssue.HttpStatus, "$")
                    : Reject(CloudFailure.InvalidResponse, CloudResponseStage.Envelope, CloudResponseIssue.InvalidEnvelope, "$");
            }
        }

        bool CheckModelJson(string content, bool checkRaw)
        {
            if (checkRaw && knownSecrets.Any(secret => HasSecretText(content, secret)))
                throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Safety, CloudResponseIssue.SecretInResponse, "$");
            try
            {
                using var structured = JsonDocument.Parse(content, new() { MaxDepth = 12 });
                if (knownSecrets.Any(secret => ContainsSecret(structured.RootElement, secret)))
                    throw Reject(CloudFailure.InvalidResponse, CloudResponseStage.Safety, CloudResponseIssue.SecretInResponse, "$");
                return true;
            }
            catch (JsonException) { return false; }
        }

        CloudResponseMetadata SaveDiagnostic(CloudResponseMetadata response, Guid id, string content)
        {
            try { return _capture!.SaveIfEnabled(id, content) ? response with { DiagnosticSaved = true } : response; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            { return response with { DiagnosticSaved = false }; }
        }
    }

    private static string ImageSourceKey(IReadOnlyList<CloudPage> pages)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var page in pages) hash.AppendData(SHA256.HashData(page.Jpeg));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static CloudResponseMetadata OpenRouterMetadata(CloudResponseMetadata response, JsonElement root,
        JsonElement choice, IReadOnlyList<string> knownSecrets)
    {
        string? id = String(root, "id");
        string? finish = String(choice, "finish_reason");
        string? native = String(choice, "native_finish_reason");
        string? provider = String(root, "provider");
        return response with
        {
            ResponseId = id is { Length: >= 5 and <= 128 } && id.StartsWith("gen-", StringComparison.Ordinal) &&
                id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') ? id : null,
            FinishReason = finish is null or "stop" or "length" or "content_filter" or "tool_calls" or "error" or "function_call"
                ? finish : "unknown",
            NativeFinishReason = native is "STOP" or "MAX_TOKENS" or "SAFETY" or "RECITATION" or "OTHER" ? native : null,
            Provider = provider is "Google" or "Google Vertex" or "Google AI Studio" ? provider : null
        };

        string? String(JsonElement item, string name) =>
            CloudVisionPayload.Property(item, name) is { ValueKind: JsonValueKind.String } value &&
            value.GetString() is { } text && !knownSecrets.Any(secret => HasSecretText(text, secret)) ? text : null;
    }

    private string[] KnownSecrets(string key) => _keys.ReadKnownSecrets().Append(key).Distinct().ToArray();

    internal void ValidateRouteTag(CloudProfile profile, string tag)
    {
        if (ContainsOutgoingSecret(tag, KnownSecrets(ReadKey(profile))))
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
    }

    private static string DecodeUnicode(string text) =>
        Regex.Replace(text, @"\\u([0-9a-fA-F]{4})",
            match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    private static bool HasSecretText(string text, string key)
    {
        string decoded = DecodeUnicode(text);
        return decoded.Contains(key, StringComparison.Ordinal) ||
            Regex.IsMatch(decoded, @"(?i)(?:\b(?:authorization|x-goog-api-key|x-api-key)\b[""']?\s*:|\bbearer\s+\S+|\bsk-or-v1-[a-z0-9]+)");
    }

    private static bool ContainsOutgoingSecret(string? text, IReadOnlyList<string> knownSecrets)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return Matches(text) || text.Contains(@"\u", StringComparison.Ordinal) && Matches(DecodeUnicode(text));

        bool Matches(string value) => value.Contains("sk-or-v1-", StringComparison.OrdinalIgnoreCase) ||
            knownSecrets.Any(secret => secret.Length > 0 && value.Contains(secret, StringComparison.Ordinal));
    }

    public async Task<string> CheckOpenRouterConnectionAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OpenRouterMetadataUri("models"));
        request.Headers.Accept.Add(new("application/json"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MetadataTimeout);
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var elapsed = Stopwatch.GetElapsedTime(started);
            var status = (int)response.StatusCode;
            return status switch
            {
                >= 200 and <= 299 => $"OpenRouter доступен (HTTP {status}, {elapsed.TotalSeconds:0.0} с).",
                >= 300 and <= 399 => $"OpenRouter вернул перенаправление (HTTP {status}). Переход заблокирован.",
                _ => $"Получен ответ на запрос к OpenRouter (HTTP {status})."
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return "Истекло время ожидания соединения или ответа OpenRouter."; }
        catch (HttpRequestException error)
        {
            return error.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Не удалось разрешить сетевое имя для соединения с OpenRouter.",
                HttpRequestError.SecureConnectionError => "Не удалось установить защищённое соединение TLS с OpenRouter.",
                HttpRequestError.ProxyTunnelError when error.StatusCode is { } status =>
                    $"Прокси отклонил соединение с OpenRouter (HTTP {(int)status}).",
                HttpRequestError.ProxyTunnelError => "Не удалось открыть туннель прокси для OpenRouter.",
                _ => "Не удалось соединиться с OpenRouter. Проверьте сетевое подключение Windows."
            };
        }
        catch (IOException)
        { return "Соединение с OpenRouter прервалось."; }
        catch (NotSupportedException)
        { return "Не удалось использовать текущую сетевую конфигурацию для обращения к OpenRouter."; }
    }

    internal async Task<JsonDocument> GetOpenRouterMetadataAsync(string route, CloudProfile? profile,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OpenRouterMetadataUri(route));
        string? key = null;
        if (profile is not null)
        {
            if (profile.Provider != CloudProviderKind.OpenRouter) throw new CloudRequestException(CloudFailure.Configuration);
            _ = CloudEndpoints.Validate(profile);
            request.Headers.Authorization = new("Bearer", key = ReadKey(profile));
        }
        request.Headers.Accept.Add(new("application/json"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MetadataTimeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new CloudRequestException(MapStatus((int)response.StatusCode));
            await response.Content.LoadIntoBufferAsync(32 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var document = await JsonDocument.ParseAsync(stream, new() { MaxDepth = 32 }, timeout.Token).ConfigureAwait(false);
            var knownSecrets = key is null ? _keys.ReadKnownSecrets() : [.. _keys.ReadKnownSecrets(), key];
            if (knownSecrets.Any(secret => ContainsSecret(document.RootElement, secret)))
            {
                document.Dispose();
                throw new CloudRequestException(CloudFailure.InvalidResponse);
            }
            return document;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new CloudRequestException(CloudFailure.Timeout); }
        catch (Exception error) when (error is HttpRequestException or IOException or NotSupportedException)
        { throw new CloudRequestException(CloudFailure.Transport); }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        { throw new CloudRequestException(CloudFailure.InvalidResponse); }
    }

    private static Uri OpenRouterMetadataUri(string route)
    {
        var parts = route.Split('/');
        if (route is not ("models" or "endpoints/zdr") &&
            !(parts.Length == 4 && parts[0] == "models" && parts[3] == "endpoints" &&
              CloudEndpoints.IsModelId(parts[1] + "/" + parts[2])))
            throw new CloudRequestException(CloudFailure.Configuration);
        return new(CloudEndpoints.OpenRouter + "/" + route);
    }

    private string ReadKey(CloudProfile profile)
    {
        string key = _keys.Read(profile) ?? throw new CloudRequestException(CloudFailure.MissingKey, dispatched: false);
        if (key.Length is < 1 or > 2048 || key.Any(c => c <= ' ' || c >= 127))
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        return key;
    }

    public void Dispose() => _http.Dispose();

    private static bool ContainsSecret(JsonElement element, string key) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(item => HasSecretText(item.Name + ":", key) || ContainsSecret(item.Value, key)),
        JsonValueKind.Array => element.EnumerateArray().Any(item => ContainsSecret(item, key)),
        JsonValueKind.String => element.GetString()!.Contains(key, StringComparison.Ordinal),
        _ => false
    };

    private static CloudFailure MapStatus(int status) => status switch
    {
        >= 300 and <= 399 => CloudFailure.Redirect,
        401 or 403 => CloudFailure.Unauthorized,
        402 => CloudFailure.Billing,
        404 => CloudFailure.ModelUnavailable,
        408 or 504 => CloudFailure.Timeout,
        413 => CloudFailure.TooLarge,
        429 => CloudFailure.RateLimit,
        >= 500 => CloudFailure.Transport,
        _ => CloudFailure.Rejected
    };

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(12),
        // Cloud requests are user-driven. A fresh connection uses the current OS route.
        PooledConnectionLifetime = TimeSpan.Zero
    };

    // Only user-supplied API hosts get a DNS preflight. The transport (or proxy) still resolves
    // the connection itself, so this is a private-address check and does not pin an IP.
    private static async Task ValidatePublicHostAsync(string host, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
            throw new HttpRequestException("Недопустимый адрес API.");
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        if (bytes.Length == 16)
            return (bytes[0] & 0xe0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
                !(bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] < 2 || bytes[2] == 0x0d && bytes[3] == 0xb8));
        return bytes[0] is not (0 or 10 or 127) and < 224 &&
            !(bytes[0] == 100 && (bytes[1] & 0xc0) == 64) &&
            !(bytes[0] == 169 && bytes[1] == 254) && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
            !(bytes[0] == 192 && bytes[1] is 0 or 168) && !(bytes[0] == 192 && bytes[1] == 88 && bytes[2] == 99) &&
            !(bytes[0] == 198 && bytes[1] is 18 or 19 || bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) &&
            !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
    }
}
