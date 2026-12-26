using DocSet.Application.Recognition;

namespace DocSet.Application.AI;

/// <summary>Входной контекст для узкого транспортного адаптера (реализуется в Infrastructure).</summary>
public sealed record AiTransportInvocation(
    Guid OperationId,
    Guid AttemptId,
    AiAccessSnapshot Snapshot,
    AiStructuredRequest Request,
    string EffectiveModel);

/// <summary>Результат защищённого транспортного вызова без раскрытия секретов или HTTP-деталей.</summary>
public sealed record AiTransportOutcome(
    bool Succeeded,
    string? RawJson = null,
    CloudUsage? Usage = null,
    CloudResponseMetadata? ResponseMetadata = null,
    CloudFailure? Failure = null,
    bool IsInvalidResponse = false,
    bool IsOutcomeUnknown = false,
    string? DiagnosticMessage = null,
    CloudRepeatApproval? RepeatApproval = null,
    bool? TransportInvoked = null);

/// <summary>Узкий порт защищённого транспорта ИИ, отделяющий Application от ключей, DPAPI и HTTP.</summary>
public interface IAiTransportAdapter
{
    Task<AiTransportOutcome> ExecuteAsync(AiTransportInvocation invocation, CancellationToken cancellationToken);
}

/// <summary>
/// Базовый диспетчер ИИ в слое Application: проверяет снимок политики, назначение и ревизию до и во время отправки,
/// формирует детерминированный <c>OperationId</c> и независимый <c>AttemptId</c>, связывает отмену при отзыве политики.
/// </summary>
public sealed class AiRequestDispatcher(
    IAiAccess access,
    IAiTransportAdapter transport,
    TimeSpan? revocationPollInterval = null) : IAiRequestDispatcher
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);

    private readonly IAiAccess _access = access ?? throw new ArgumentNullException(nameof(access));
    private readonly IAiTransportAdapter _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    private readonly TimeSpan _pollInterval = ValidatePollInterval(revocationPollInterval ?? DefaultPollInterval);

    public async Task<AiDispatchResult> DispatchAsync(
        AiAccessSnapshot snapshot,
        AiStructuredRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var attemptId = request.RepeatApproval is { AttemptId: var approvedAttemptId } && approvedAttemptId != Guid.Empty
            ? approvedAttemptId
            : Guid.NewGuid();

        if (!snapshot.CanUseApi)
        {
            var reason = snapshot.UnavailableReason == AiAccessUnavailableReason.None
                ? AiAccessUnavailableReason.LocalOnlyMode
                : snapshot.UnavailableReason;
            return new AiDispatchResult(
                AiDispatchStatus.DeniedByPolicy,
                Guid.Empty,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                Model: null,
                UnavailableReason: reason,
                TransportInvoked: false,
                DiagnosticMessage: snapshot.UnavailableDetail ?? AiAccessSnapshot.DefaultUnavailableDetail(reason));
        }

        if (!snapshot.Allows(request.Purpose))
        {
            return new AiDispatchResult(
                AiDispatchStatus.DeniedByPolicy,
                Guid.Empty,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                snapshot.Route!.Model,
                UnavailableReason: AiAccessUnavailableReason.PurposeNotAllowed,
                TransportInvoked: false,
                DiagnosticMessage: AiAccessSnapshot.DefaultUnavailableDetail(AiAccessUnavailableReason.PurposeNotAllowed));
        }

        var route = snapshot.Route!;
        string effectiveModel = ResolveEffectiveModel(route, request);

        if (request.Images is { Count: > 0 } images && images.Count > route.MaxPages)
        {
            return new AiDispatchResult(
                AiDispatchStatus.ProviderFailure,
                Guid.Empty,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                Failure: CloudFailure.TooLarge,
                TransportInvoked: false,
                DiagnosticMessage: $"Количество изображений ({images.Count}) превышает лимит профиля ({route.MaxPages}).");
        }

        var operationId = AiOperationIdentity.Create(snapshot, request, effectiveModel);

        if (!_access.IsCurrent(snapshot, request.Purpose))
        {
            return new AiDispatchResult(
                AiDispatchStatus.RevokedBeforeSend,
                operationId,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                UnavailableReason: AiAccessUnavailableReason.PolicyRevoked,
                Failure: CloudFailure.ConsentRevoked,
                TransportInvoked: false,
                DiagnosticMessage: AiAccessSnapshot.DefaultUnavailableDetail(AiAccessUnavailableReason.PolicyRevoked));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new AiDispatchResult(
                AiDispatchStatus.CancelledBeforeSend,
                operationId,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                Failure: CloudFailure.Cancelled,
                TransportInvoked: false,
                DiagnosticMessage: "Запрос ИИ отменён до отправки.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watcherCts = new CancellationTokenSource();
        int revokedFlag = 0;

        Task watcherTask = WatchRevocationAsync(snapshot, request.Purpose, linkedCts, watcherCts.Token, () =>
        {
            Interlocked.Exchange(ref revokedFlag, 1);
        });

        try
        {
            var invocation = new AiTransportInvocation(operationId, attemptId, snapshot, request, effectiveModel);
            var outcome = await _transport.ExecuteAsync(invocation, linkedCts.Token).ConfigureAwait(false);
            bool transportInvoked = outcome.TransportInvoked ?? true;

            bool revoked = outcome.Failure == CloudFailure.ConsentRevoked ||
                Volatile.Read(ref revokedFlag) != 0 ||
                !_access.IsCurrent(snapshot, request.Purpose);
            if (revoked)
            {
                return new AiDispatchResult(
                    transportInvoked ? AiDispatchStatus.RevokedDuringSend : AiDispatchStatus.RevokedBeforeSend,
                    operationId,
                    attemptId,
                    snapshot.ProfileId,
                    snapshot.PolicyRevision,
                    effectiveModel,
                    RawJson: null,
                    Usage: outcome.Usage,
                    ResponseMetadata: outcome.ResponseMetadata,
                    UnavailableReason: AiAccessUnavailableReason.PolicyRevoked,
                    Failure: CloudFailure.ConsentRevoked,
                    TransportInvoked: transportInvoked,
                    DiagnosticMessage: transportInvoked
                        ? "Политика ИИ изменилась во время выполнения запроса. Автоматическое применение заблокировано."
                        : AiAccessSnapshot.DefaultUnavailableDetail(AiAccessUnavailableReason.PolicyRevoked));
            }

            if (outcome.Succeeded)
            {
                return new AiDispatchResult(
                    AiDispatchStatus.Succeeded,
                    operationId,
                    attemptId,
                    snapshot.ProfileId,
                    snapshot.PolicyRevision,
                    effectiveModel,
                    RawJson: outcome.RawJson,
                    Usage: outcome.Usage,
                    ResponseMetadata: outcome.ResponseMetadata,
                    TransportInvoked: transportInvoked,
                    DiagnosticMessage: outcome.DiagnosticMessage);
            }

            var status = outcome.IsOutcomeUnknown
                ? AiDispatchStatus.OutcomeUnknown
                : outcome.IsInvalidResponse || outcome.Failure == CloudFailure.InvalidResponse
                    ? AiDispatchStatus.InvalidResponse
                    : AiDispatchStatus.ProviderFailure;

            return new AiDispatchResult(
                status,
                operationId,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                Usage: outcome.Usage,
                ResponseMetadata: outcome.ResponseMetadata,
                Failure: outcome.Failure,
                TransportInvoked: transportInvoked,
                DiagnosticMessage: outcome.DiagnosticMessage,
                RepeatApproval: outcome.RepeatApproval);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref revokedFlag) != 0 || !_access.IsCurrent(snapshot, request.Purpose))
        {
            return new AiDispatchResult(
                AiDispatchStatus.RevokedDuringSend,
                operationId,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                UnavailableReason: AiAccessUnavailableReason.PolicyRevoked,
                Failure: CloudFailure.ConsentRevoked,
                TransportInvoked: true,
                DiagnosticMessage: "Запрос прерван из-за изменения или отзыва политики ИИ.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AiDispatchResult(
                AiDispatchStatus.CancelledDuringSend,
                operationId,
                attemptId,
                snapshot.ProfileId,
                snapshot.PolicyRevision,
                effectiveModel,
                Failure: CloudFailure.Cancelled,
                TransportInvoked: true,
                DiagnosticMessage: "Запрос ИИ отменён после начала отправки. Исход на стороне провайдера неизвестен.");
        }
        finally
        {
            await watcherCts.CancelAsync().ConfigureAwait(false);
            try { await watcherTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private async Task WatchRevocationAsync(
        AiAccessSnapshot snapshot,
        AiPurpose purpose,
        CancellationTokenSource linkedCts,
        CancellationToken watcherToken,
        Action onRevoked)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(watcherToken).ConfigureAwait(false))
            {
                if (!_access.IsCurrent(snapshot, purpose))
                {
                    onRevoked();
                    await linkedCts.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (watcherToken.IsCancellationRequested)
        {
        }
    }

    private static void ValidateRequest(AiStructuredRequest request)
    {
        if (!Enum.IsDefined(request.Purpose))
            throw new ArgumentOutOfRangeException(nameof(request), "Неизвестное назначение запроса ИИ.");
        if (string.IsNullOrWhiteSpace(request.TaskKind) ||
            request.TaskKind.Length > 128 ||
            request.TaskKind.Contains("://", StringComparison.Ordinal) ||
            request.TaskKind.Any(char.IsControl))
            throw new ArgumentException("Указан недопустимый тип задачи ИИ.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.InputFingerprint))
            throw new ArgumentException("Отпечаток входных данных обязателен.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.PromptVersion))
            throw new ArgumentException("Версия шаблона инструкции обязательна.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.SystemInstruction))
            throw new ArgumentException("Системная инструкция обязательна.", nameof(request));

        if (request.ModelOverride is not null)
        {
            if (request.Purpose != AiPurpose.ModelComparison)
                throw new ArgumentException("Переопределение модели допустимо только для сравнения моделей в рамках активного профиля.", nameof(request));
            if (string.IsNullOrWhiteSpace(request.ModelOverride) ||
                request.ModelOverride.Length > 160 ||
                request.ModelOverride.Contains("://", StringComparison.Ordinal) ||
                request.ModelOverride.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
                throw new ArgumentException("Указана недопустимая тестовая модель.", nameof(request));
        }
    }

    private static string ResolveEffectiveModel(AiRouteDescriptor route, AiStructuredRequest request) =>
        request.Purpose == AiPurpose.ModelComparison && !string.IsNullOrWhiteSpace(request.ModelOverride)
            ? request.ModelOverride.Trim()
            : route.Model;

    private static TimeSpan ValidatePollInterval(TimeSpan interval) =>
        interval > TimeSpan.Zero ? interval : throw new ArgumentOutOfRangeException(nameof(interval));
}
