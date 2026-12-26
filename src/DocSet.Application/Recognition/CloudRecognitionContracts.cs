using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DocSet.Application.Recognition;

public enum CloudProcessingMode { LocalOnly, Controlled, Strict }

/// <summary>Стратегия допуска в журнале попыток ИИ. <see cref="ProviderManaged"/> не использует местные лимиты и сметы.</summary>
public enum CloudAdmissionStrategy
{
    BudgetManaged = 0,
    ProviderManaged = 1
}

public enum CloudProviderKind { OpenRouter, OpenAiCompatible, Gemini }
public enum CloudOutputFormat { JsonSchema, JsonObject }
public enum CloudTokenParameter { MaxTokens, MaxCompletionTokens }
public enum CloudRecognitionMode { DirectVision, TextAndVision }
public enum CloudFailure
{
    Configuration, MissingKey, Unavailable, Unauthorized, Billing, RateLimit, TooLarge,
    ModelUnavailable, Rejected, Redirect, Timeout, Transport, Refused, InvalidResponse, Cancelled, AutomaticAttemptExists,
    UnknownPrice, BudgetExceeded, CloudBusy, ConsentRevoked, PriceChanged, BudgetUnavailable
}

public enum CloudResponseIssue
{
    InvalidEnvelope, InvalidJson, InvalidRequisites, SecretInResponse,
    MissingContent, MissingKey, WrongType, UnknownEnum, InvalidPage, InvalidFieldFormat,
    EvidenceMismatch, ResponseLimit, DuplicateKey, Incomplete, Refusal, HttpStatus, ProviderError
}

public enum CloudResponseStage { Transport, Envelope, Json, Structure, Evidence, Safety }

public sealed record CloudResponseProblem(CloudResponseStage Stage, CloudResponseIssue Code, string Path);
public sealed record CloudParserReplay(RecognizedKind? Kind, IReadOnlyList<RecognizedField> Fields,
    IReadOnlyList<CloudResponseProblem> Problems, bool? Ambiguous);
public sealed record CloudResponseMetadata(int HttpStatus, string? ResponseSha256 = null, string? ResponseId = null,
    string? FinishReason = null, string? Provider = null, string? NativeFinishReason = null,
    bool? DiagnosticSaved = null);

public sealed record CloudProfile(Guid Id, string Name, CloudProviderKind Provider, string Endpoint, string Model,
    CloudOutputFormat Output = CloudOutputFormat.JsonSchema, CloudTokenParameter TokenParameter = CloudTokenParameter.MaxCompletionTokens,
    int MaxPages = 4, int MaxRequestMiB = 12, int MaxOutputTokens = 2048, bool Enabled = true,
    bool? EnableThinking = null, DateTimeOffset? CheckedAt = null, string? CheckStatus = null)
{
    public const int PageLimit = 8;
    public const int RequestLimitMiB = 16;
    public const int OutputTokenLimit = 8192;
}

public sealed record CloudSettings(bool UseOwnApi = false, Guid? Primary = null, Guid? Reserve = null,
    IReadOnlyList<CloudProfile>? Profiles = null);

public sealed record CloudPage(int Number, byte[] Jpeg, string? Text);
public sealed record OpenRouterRoute(string Tag, CloudTokenParameter TokenParameter);
public sealed record CloudRequest(CloudRecognitionMode Mode, RecognizedKind KindHint, IReadOnlyList<CloudPage> Pages,
    OpenRouterRoute? Route = null, bool Testing = false, Guid? AttemptId = null,
    Func<bool>? StillApproved = null, Guid? BudgetGroupId = null, Guid? OperationId = null,
    CloudFinancialApproval? FinancialApproval = null, CloudRepeatApproval? RepeatApproval = null,
    Func<CloudRepeatApproval, CancellationToken, Task<bool>>? ConfirmAdditionalCharge = null, decimal? AuthorizedBatchMaximum = null,
    bool ExplicitOriginalConsent = false, Guid? PolicyRevision = null);
public sealed record CloudFinancialApproval(string Terms, string Currency, decimal Maximum);
public sealed record CloudRepeatApproval(Guid OperationId, Guid AttemptId, Guid PreviousReservationId, string Terms,
    decimal? Maximum, DateTimeOffset ExpiresAt, Guid ProfileId, string Currency, CloudFailure? PreviousFailure,
    bool PreviousCostKnown, decimal? Available, bool LegacyUnmapped = false, string? RequestFingerprint = null,
    decimal? PreviousHeld = null, string? PreviousCurrency = null, Guid? PolicyRevision = null);

public static class CloudOperationIdentity
{
    // Keep this domain stable across prompt, serialization, image encoding and transport changes.
    public static Guid Create(CloudProfile profile, string normalizedEndpoint, string sourceSha256,
        CloudRecognitionMode mode, RecognizedKind kind, IEnumerable<int> pages, bool automatic, bool testing)
    {
        normalizedEndpoint = new Uri(normalizedEndpoint, UriKind.Absolute).AbsoluteUri.TrimEnd('/') + "/";
        string selected = string.Join(",", pages.Select(page => page.ToString(CultureInfo.InvariantCulture)));
        string input = FormattableString.Invariant(
            $"docset-recognition-operation/1|{(int)profile.Provider}|{normalizedEndpoint}|{profile.Model}|{sourceSha256}|{(int)mode}|{(int)kind}|{selected}|{automatic}|{testing}");
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(input)).AsSpan(0, 16));
    }
}
// OutputTokens is the provider's inclusive completion meter. ReasoningTokens is its breakdown.
// TotalTokens is reported by the provider. VisibleOutputTokens is populated only when reported separately.
public sealed record CloudUsage(int? InputTokens = null, int? OutputTokens = null, decimal? ActualUsd = null,
    decimal? EstimatedUsd = null, int? TotalTokens = null, int? ReasoningTokens = null, int? VisibleOutputTokens = null);
public sealed record CloudReply(string Json, string Model, CloudUsage Usage, CloudResponseMetadata? Response = null);
public sealed record CloudOperation(Guid Id, DateTimeOffset At, CloudProviderKind? Provider, string Model,
    CloudRecognitionMode Mode, string PromptVersion, int PageCount, CloudUsage? Usage, CloudFailure? Failure,
    bool Pending = false, CloudResponseIssue? ResponseIssue = null, string? Route = null,
    CloudOutputFormat? Output = null, int? MaxOutputTokens = null, CloudResponseMetadata? Response = null,
    IReadOnlyList<CloudResponseProblem>? Problems = null, bool? ModelJsonParsed = null,
    Guid? OperationId = null, Guid? ProfileId = null, IReadOnlyList<int>? SelectedPages = null,
    RecognizedKind? KindHint = null, string? RequestedModel = null, bool? Dispatched = null);

public sealed class CloudRequestException(CloudFailure failure, CloudUsage? usage = null,
    CloudResponseIssue? responseIssue = null, CloudResponseProblem? problem = null,
    CloudResponseMetadata? response = null, CloudRepeatApproval? repeatApproval = null,
    bool? dispatched = null) : Exception(failure switch
{
    CloudFailure.Configuration => "Проверьте адрес API, модель и ограничения профиля.",
    CloudFailure.MissingKey => "Добавьте API-ключ в настройках профиля.",
    CloudFailure.Unavailable => "Встроенный сервис DocSet пока недоступен. Выберите локальный OCR или настройте собственный API.",
    CloudFailure.Unauthorized => "API отклонил ключ или доступ.",
    CloudFailure.Billing => "API отклонил запрос из-за состояния оплаты или квоты.",
    CloudFailure.RateLimit => "API ограничил частоту запросов.",
    CloudFailure.TooLarge => "Выбранные страницы превышают лимит запроса. Уменьшите их количество.",
    CloudFailure.ModelUnavailable => "Модель или точка доступа API недоступна.",
    CloudFailure.Rejected => "Проверьте поддержку изображений, формата JSON и параметров выбранной моделью.",
    CloudFailure.Redirect => "API попытался перенаправить запрос. Проверьте точный адрес профиля.",
    CloudFailure.Timeout => "API не ответил вовремя. Проверьте историю использования перед повторной отправкой.",
    CloudFailure.Transport => "Связь с API прервалась. Проверьте историю использования перед повторной отправкой.",
    CloudFailure.Refused => "Модель отклонила запрос или вернула незавершённый ответ.",
    CloudFailure.AutomaticAttemptExists => "Предыдущая попытка уже отправлена или её исход неизвестен.",
    CloudFailure.UnknownPrice => "Для установленного лимита нужен пригодный расчёт. В контролируемом режиме укажите локальный резерв или снимите соответствующий лимит. Строгий режим требует подтверждённой верхней границы.",
    CloudFailure.BudgetExceeded => "Недостаточно бюджета AI с учётом резервов и неизвестных списаний.",
    CloudFailure.BudgetUnavailable => "Финансовый журнал недоступен или повреждён. Платная отправка заблокирована.",
    CloudFailure.PriceChanged => "Условия оценки стоимости изменились. Проверьте сумму и заново подтвердите отправку.",
    CloudFailure.CloudBusy => "Выполняются два облачных запроса. Повторите после их завершения.",
    CloudFailure.ConsentRevoked => "Настройки или согласие на облачную отправку изменились.",
    CloudFailure.InvalidResponse when responseIssue == CloudResponseIssue.InvalidEnvelope => "Ответ API не содержит ожидаемого результата модели.",
    CloudFailure.InvalidResponse when responseIssue == CloudResponseIssue.InvalidJson => "Модель вернула некорректный JSON.",
    CloudFailure.InvalidResponse when responseIssue == CloudResponseIssue.SecretInResponse => "Ответ модели отклонён, поскольку он содержит API-ключ.",
    CloudFailure.InvalidResponse when responseIssue == CloudResponseIssue.MissingContent => "Модель не вернула текст ответа.",
    CloudFailure.InvalidResponse when responseIssue == CloudResponseIssue.ResponseLimit => "Ответ модели превышает ограничения обработки.",
    _ => "API вернул ответ, который не соответствует формату реквизитов."
})
{
    public CloudFailure Failure { get; } = failure;
    public CloudUsage? Usage { get; } = usage;
    public CloudResponseIssue? ResponseIssue { get; } = responseIssue;
    public CloudResponseProblem? Problem { get; } = problem;
    public CloudResponseMetadata? Response { get; } = response;
    public CloudRepeatApproval? RepeatApproval { get; } = repeatApproval;
    public bool? Dispatched { get; } = dispatched;
}

public interface ICloudVisionProvider
{
    CloudProviderKind Kind { get; }
    void ValidateRouteTag(CloudProfile profile, string tag) { }
    Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken);
}

/// <summary>Будущий клиент аутентифицированного сервиса DocSet. Профили и ключи провайдеров принадлежат сервису.</summary>
public interface IDocSetAiGateway
{
    bool IsAvailable { get; }
    Task<CloudReply> ExtractAsync(CloudRequest input, CancellationToken cancellationToken);
}

public interface ICloudOperationLog
{
    void Record(CloudOperation operation);
    bool TryRecordPending(CloudOperation operation, bool allowReuseBlocked = false)
    {
        Record(operation);
        return true;
    }
}
