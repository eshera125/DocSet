using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocSet.Application.Recognition;

namespace DocSet.Application.AI;

/// <summary>Продуктовый режим общего доступа к ИИ (отдельно от исторического <see cref="CloudProcessingMode"/>).</summary>
public enum AiAccessMode
{
    LocalOnly = 0,
    UseApi = 1
}

/// <summary>Типизированная причина недоступности API-маршрута.</summary>
public enum AiAccessUnavailableReason
{
    None = 0,
    LocalOnlyMode,
    NoActiveProfile,
    ProfileDisabled,
    MissingApiKey,
    InvalidConfiguration,
    MigrationConfirmationRequired,
    PolicyCorrupted,
    UnsupportedPolicyVersion,
    PolicyRevoked,
    PurposeNotAllowed
}

/// <summary>Допустимое назначение запроса ИИ. Исключает отправку на произвольные URL и не зависит от схемы реквизитов.</summary>
public enum AiPurpose
{
    MaterialRecognition = 0,
    DesignDocumentAnalysis = 1,
    AgentTask = 2,
    ProfileVerification = 3,
    ModelComparison = 4
}

/// <summary>Неизменяемые параметры маршрута активного профиля без секретов, DPAPI, HTTP-клиента и денежных лимитов.</summary>
public sealed record AiRouteDescriptor(
    CloudProviderKind Provider,
    string Endpoint,
    string Model,
    CloudOutputFormat OutputFormat = CloudOutputFormat.JsonSchema,
    CloudTokenParameter TokenParameter = CloudTokenParameter.MaxCompletionTokens,
    int MaxPages = 4,
    int MaxRequestMiB = 12,
    int MaxOutputTokens = 2048,
    bool? EnableThinking = null,
    string? RouteTag = null)
{
    public string NormalizedEndpoint =>
        Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/"
            : Endpoint.Trim();

    public static void Validate(AiRouteDescriptor route)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (!Enum.IsDefined(route.Provider) ||
            !Enum.IsDefined(route.OutputFormat) ||
            !Enum.IsDefined(route.TokenParameter))
            throw new ArgumentException("Указаны недопустимые параметры провайдера или формата маршрута.", nameof(route));

        if (string.IsNullOrWhiteSpace(route.Model) ||
            route.Model.Length > 160 ||
            route.Model.Contains("://", StringComparison.Ordinal) ||
            route.Model.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ArgumentException("Указан недопустимый идентификатор модели.", nameof(route));

        if (string.IsNullOrWhiteSpace(route.Endpoint) ||
            route.Endpoint.Length > 512 ||
            route.Endpoint.Contains('\\') ||
            route.Endpoint.Contains('%') ||
            !Uri.TryCreate(route.Endpoint, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            uri.HostNameType != UriHostNameType.Dns ||
            !uri.IsDefaultPort ||
            uri.UserInfo.Length > 0 ||
            uri.Query.Length > 0 ||
            uri.Fragment.Length > 0)
            throw new ArgumentException("Адрес маршрута должен быть безопасным HTTPS-адресом без userinfo, query и fragment.", nameof(route));

        if (route.MaxPages is < 1 or > CloudProfile.PageLimit)
            throw new ArgumentOutOfRangeException(nameof(route), $"Количество листов маршрута должно быть от 1 до {CloudProfile.PageLimit}.");
        if (route.MaxRequestMiB is < 1 or > CloudProfile.RequestLimitMiB)
            throw new ArgumentOutOfRangeException(nameof(route), $"Размер запроса маршрута должен быть от 1 до {CloudProfile.RequestLimitMiB} MiB.");
        if (route.MaxOutputTokens is < 256 or > CloudProfile.OutputTokenLimit)
            throw new ArgumentOutOfRangeException(nameof(route), $"Лимит выходных токенов должен быть от 256 до {CloudProfile.OutputTokenLimit}.");
    }
}

/// <summary>Неизменяемый снимок политики доступа к ИИ, фиксируемый при старте операции.</summary>
public sealed class AiAccessSnapshot
{
    public static readonly IReadOnlyList<AiPurpose> AllPurposes = Array.AsReadOnly(new[]
    {
        AiPurpose.MaterialRecognition,
        AiPurpose.DesignDocumentAnalysis,
        AiPurpose.AgentTask,
        AiPurpose.ProfileVerification,
        AiPurpose.ModelComparison
    });

    private AiAccessSnapshot(
        AiAccessMode mode,
        Guid? profileId,
        string? profileName,
        AiRouteDescriptor? route,
        Guid policyRevision,
        AiAccessUnavailableReason unavailableReason,
        string? unavailableDetail,
        IReadOnlyList<AiPurpose> allowedPurposes)
    {
        Mode = mode;
        ProfileId = profileId;
        ProfileName = profileName;
        Route = route;
        PolicyRevision = policyRevision;
        UnavailableReason = unavailableReason;
        UnavailableDetail = unavailableDetail;
        AllowedPurposes = allowedPurposes;
    }

    public AiAccessMode Mode { get; }
    public Guid? ProfileId { get; }
    public string? ProfileName { get; }
    public AiRouteDescriptor? Route { get; }
    public Guid PolicyRevision { get; }
    public AiAccessUnavailableReason UnavailableReason { get; }
    public string? UnavailableDetail { get; }
    public IReadOnlyList<AiPurpose> AllowedPurposes { get; }

    public bool CanUseApi =>
        Mode == AiAccessMode.UseApi &&
        ProfileId is { } id && id != Guid.Empty &&
        Route is not null &&
        PolicyRevision != Guid.Empty &&
        UnavailableReason == AiAccessUnavailableReason.None;

    public bool Allows(AiPurpose purpose) =>
        CanUseApi && Enum.IsDefined(purpose) && AllowedPurposes.Contains(purpose);

    /// <summary>
    /// Проверяет эквивалентность активной ревизии и маршрута.
    /// Изменение отображаемого имени профиля без смены ревизии и маршрута не инвалидирует снимок.
    /// </summary>
    public bool MatchesRevision(AiAccessSnapshot? other) =>
        other is not null &&
        CanUseApi &&
        other.CanUseApi &&
        PolicyRevision == other.PolicyRevision &&
        ProfileId == other.ProfileId &&
        Equals(Route, other.Route);

    public static AiAccessSnapshot LocalOnly(
        Guid policyRevision = default,
        AiAccessUnavailableReason reason = AiAccessUnavailableReason.LocalOnlyMode,
        string? detail = null,
        Guid? selectedProfileId = null,
        string? selectedProfileName = null)
    {
        if (reason == AiAccessUnavailableReason.None)
            throw new ArgumentException("Для локального снимка требуется типизированная причина недоступности API.", nameof(reason));

        return new(
            AiAccessMode.LocalOnly,
            selectedProfileId is { } id && id != Guid.Empty ? id : null,
            string.IsNullOrWhiteSpace(selectedProfileName) ? null : selectedProfileName.Trim(),
            route: null,
            policyRevision,
            reason,
            string.IsNullOrWhiteSpace(detail) ? DefaultUnavailableDetail(reason) : detail.Trim(),
            Array.Empty<AiPurpose>());
    }

    public static AiAccessSnapshot Unavailable(
        AiAccessUnavailableReason reason,
        string? detail = null,
        Guid policyRevision = default,
        Guid? profileId = null,
        string? profileName = null) =>
        LocalOnly(policyRevision, reason, detail, profileId, profileName);

    public static AiAccessSnapshot ApiEnabled(
        Guid profileId,
        string profileName,
        AiRouteDescriptor route,
        Guid policyRevision,
        IEnumerable<AiPurpose>? allowedPurposes = null)
    {
        if (profileId == Guid.Empty)
            throw new ArgumentException("Идентификатор активного профиля обязателен.", nameof(profileId));
        if (policyRevision == Guid.Empty)
            throw new ArgumentException("Ревизия политики обязательна для активного API.", nameof(policyRevision));
        if (string.IsNullOrWhiteSpace(profileName))
            throw new ArgumentException("Название активного профиля обязательно.", nameof(profileName));

        AiRouteDescriptor.Validate(route);

        var normalizedPurposes = allowedPurposes is null
            ? AllPurposes
            : Array.AsReadOnly(allowedPurposes.Distinct().Select(purpose =>
            {
                if (!Enum.IsDefined(purpose))
                    throw new ArgumentOutOfRangeException(nameof(allowedPurposes), $"Неизвестное назначение ИИ: {purpose}.");
                return purpose;
            }).ToArray());

        return new(
            AiAccessMode.UseApi,
            profileId,
            profileName.Trim(),
            route,
            policyRevision,
            AiAccessUnavailableReason.None,
            unavailableDetail: null,
            normalizedPurposes);
    }

    public static string DefaultUnavailableDetail(AiAccessUnavailableReason reason) => reason switch
    {
        AiAccessUnavailableReason.LocalOnlyMode => "Включён локальный режим. Сетевые запросы ИИ отключены.",
        AiAccessUnavailableReason.NoActiveProfile => "Активный профиль ИИ не выбран.",
        AiAccessUnavailableReason.ProfileDisabled => "Выбранный профиль ИИ отключён.",
        AiAccessUnavailableReason.MissingApiKey => "Для активного профиля не задан API-ключ.",
        AiAccessUnavailableReason.InvalidConfiguration => "Конфигурация активного профиля некорректна.",
        AiAccessUnavailableReason.MigrationConfirmationRequired =>
            "Выберите «Использовать API» и сохраните активный профиль. Лимиты теперь задаются у провайдера.",
        AiAccessUnavailableReason.PolicyCorrupted => "Файл настроек ИИ повреждён. Сетевые отправки заблокированы.",
        AiAccessUnavailableReason.UnsupportedPolicyVersion => "Неподдерживаемая версия настроек ИИ. Выполняется локальный режим.",
        AiAccessUnavailableReason.PolicyRevoked => "Политика доступа к ИИ изменилась или была отозвана.",
        AiAccessUnavailableReason.PurposeNotAllowed => "Данное назначение не разрешено текущим профилем ИИ.",
        _ => string.Empty
    };
}

/// <summary>Единый контракт чтения текущей политики ИИ и проверки актуальности захваченного снимка.</summary>
public interface IAiAccess
{
    AiAccessSnapshot GetSnapshot();

    bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose);
}

/// <summary>Изображение-вложение для типизированной задачи ИИ без привязки к файловым путям или WPF.</summary>
public sealed record AiInputImage(int Index, ReadOnlyMemory<byte> JpegBytes, string? ExtractedText = null);

/// <summary>Типизированный запрос раздела к общему диспетчеру ИИ (без ключей, произвольных URL и денежных параметров).</summary>
public sealed record AiStructuredRequest(
    AiPurpose Purpose,
    string TaskKind,
    string InputFingerprint,
    string PromptVersion,
    string SystemInstruction,
    string? UserContent = null,
    IReadOnlyList<AiInputImage>? Images = null,
    string? OutputSchemaName = null,
    string? OutputJsonSchema = null,
    string? ModelOverride = null,
    Guid? CorrelationId = null,
    bool IsExplicitRetry = false,
    CloudRepeatApproval? RepeatApproval = null,
    Func<CloudRepeatApproval, CancellationToken, Task<bool>>? ConfirmAdditionalCharge = null);

/// <summary>Детерминированный расчёт идентификатора операции ИИ для любого потребителя.</summary>
public static class AiOperationIdentity
{
    public static Guid Create(AiAccessSnapshot snapshot, AiStructuredRequest request, string effectiveModel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        if (snapshot.Route is null || snapshot.ProfileId is null)
            throw new InvalidOperationException("Невозможно вычислить идентификатор операции без активного маршрута.");

        string imageIndices = request.Images is { Count: > 0 }
            ? string.Join(",", request.Images.Select(img => img.Index.ToString(CultureInfo.InvariantCulture)))
            : string.Empty;

        string payload = FormattableString.Invariant(
            $"docset-ai-operation/2|{(int)request.Purpose}|{request.TaskKind.Trim()}|{snapshot.ProfileId:D}|{(int)snapshot.Route.Provider}|{snapshot.Route.NormalizedEndpoint}|{effectiveModel.Trim()}|{request.InputFingerprint.Trim().ToUpperInvariant()}|{request.PromptVersion.Trim()}|{imageIndices}");

        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(payload)).AsSpan(0, 16));
    }
}

/// <summary>Состояние исполнения запроса через <see cref="IAiRequestDispatcher"/>.</summary>
public enum AiDispatchStatus
{
    Succeeded = 0,
    DeniedByPolicy,
    RevokedBeforeSend,
    RevokedDuringSend,
    CancelledBeforeSend,
    CancelledDuringSend,
    ProviderFailure,
    InvalidResponse,
    OutcomeUnknown
}

/// <summary>Структурированный результат диспетчеризации ИИ (отсутствие цены не блокирует успех).</summary>
public sealed record AiDispatchResult(
    AiDispatchStatus Status,
    Guid OperationId,
    Guid AttemptId,
    Guid? ProfileId,
    Guid PolicyRevision,
    string? Model,
    string? RawJson = null,
    CloudUsage? Usage = null,
    CloudResponseMetadata? ResponseMetadata = null,
    AiAccessUnavailableReason UnavailableReason = AiAccessUnavailableReason.None,
    CloudFailure? Failure = null,
    bool TransportInvoked = false,
    string? DiagnosticMessage = null,
    CloudRepeatApproval? RepeatApproval = null)
{
    public bool IsSuccess => Status == AiDispatchStatus.Succeeded;
}

/// <summary>Единый диспетчер типизированных запросов ИИ для всех разделов DocSet.</summary>
public interface IAiRequestDispatcher
{
    Task<AiDispatchResult> DispatchAsync(
        AiAccessSnapshot snapshot,
        AiStructuredRequest request,
        CancellationToken cancellationToken = default);
}
