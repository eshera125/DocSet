using System.Reflection;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Tests;

public sealed class AiAccessTests
{
    private static AiRouteDescriptor CreateRoute(
        CloudProviderKind provider = CloudProviderKind.OpenRouter,
        string endpoint = "https://openrouter.ai/api/v1",
        string model = "google/gemini-2.5-flash",
        int maxPages = 4) =>
        new(provider, endpoint, model, CloudOutputFormat.JsonSchema, CloudTokenParameter.MaxCompletionTokens, maxPages, 12, 2048);

    private static AiStructuredRequest CreateRequest(
        AiPurpose purpose = AiPurpose.MaterialRecognition,
        string taskKind = "material-requisites/v1",
        string inputFingerprint = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        string promptVersion = "v1",
        IReadOnlyList<AiInputImage>? images = null,
        string? modelOverride = null,
        Guid? correlationId = null) =>
        new(purpose, taskKind, inputFingerprint, promptVersion, "Извлеки структурированные реквизиты.",
            UserContent: "Синтетический текст документа", Images: images, OutputSchemaName: "synthetic_schema",
            OutputJsonSchema: "{\"type\":\"object\"}", ModelOverride: modelOverride, CorrelationId: correlationId);

    [Fact]
    public async Task LocalOnly_snapshot_denies_dispatch_with_zero_transport_calls()
    {
        var access = new MutableAiAccess(AiAccessSnapshot.LocalOnly());
        var transport = new RecordingTransport();
        var dispatcher = new AiRequestDispatcher(access, transport);

        var snapshot = access.GetSnapshot();
        var result = await dispatcher.DispatchAsync(snapshot, CreateRequest());

        Assert.Equal(AiAccessMode.LocalOnly, snapshot.Mode);
        Assert.False(snapshot.CanUseApi);
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, result.Status);
        Assert.Equal(AiAccessUnavailableReason.LocalOnlyMode, result.UnavailableReason);
        Assert.False(result.TransportInvoked);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task UseApi_snapshot_dispatches_without_price_or_monetary_limits()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "Основной API", CreateRoute(), revision));
        var transport = new RecordingTransport(_ => new AiTransportOutcome(
            Succeeded: true,
            RawJson: "{\"number\":\"П-42\"}",
            Usage: new CloudUsage(InputTokens: 120, OutputTokens: 35, ActualUsd: null),
            ResponseMetadata: new CloudResponseMetadata(200, "RESP_SHA")));
        var dispatcher = new AiRequestDispatcher(access, transport);

        var snapshot = access.GetSnapshot();
        var result = await dispatcher.DispatchAsync(snapshot, CreateRequest());

        Assert.True(result.IsSuccess);
        Assert.Equal(AiDispatchStatus.Succeeded, result.Status);
        Assert.True(result.TransportInvoked);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(profileId, result.ProfileId);
        Assert.Equal(revision, result.PolicyRevision);
        Assert.Null(result.Usage?.ActualUsd);
        Assert.NotEqual(Guid.Empty, result.OperationId);
        Assert.NotEqual(Guid.Empty, result.AttemptId);
    }

    [Fact]
    public async Task Changing_policy_revision_invalidates_old_snapshot_and_allows_fresh_snapshot()
    {
        var profileId = Guid.NewGuid();
        var rev1 = Guid.NewGuid();
        var rev2 = Guid.NewGuid();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "Профиль A", CreateRoute(), rev1));
        var transport = new RecordingTransport();
        var dispatcher = new AiRequestDispatcher(access, transport);

        var oldSnapshot = access.GetSnapshot();

        // Смена ключа / маршрута / выключение и повторное включение выдают новую PolicyRevision.
        access.Set(AiAccessSnapshot.ApiEnabled(profileId, "Профиль A", CreateRoute(model: "openai/gpt-4.1-mini"), rev2));

        var rejected = await dispatcher.DispatchAsync(oldSnapshot, CreateRequest());
        Assert.Equal(AiDispatchStatus.RevokedBeforeSend, rejected.Status);
        Assert.Equal(AiAccessUnavailableReason.PolicyRevoked, rejected.UnavailableReason);
        Assert.Equal(CloudFailure.ConsentRevoked, rejected.Failure);
        Assert.False(rejected.TransportInvoked);
        Assert.Equal(0, transport.Calls);

        var freshSnapshot = access.GetSnapshot();
        var accepted = await dispatcher.DispatchAsync(freshSnapshot, CreateRequest());
        Assert.True(accepted.IsSuccess);
        Assert.Equal(rev2, accepted.PolicyRevision);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task Renaming_active_profile_without_changing_revision_or_route_keeps_snapshot_valid()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var route = CreateRoute();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "Старое имя", route, revision));
        var transport = new RecordingTransport();
        var dispatcher = new AiRequestDispatcher(access, transport);

        var captured = access.GetSnapshot();
        access.Set(AiAccessSnapshot.ApiEnabled(profileId, "Новое имя после проверки", route, revision));

        Assert.True(captured.MatchesRevision(access.GetSnapshot()));
        var result = await dispatcher.DispatchAsync(captured, CreateRequest());
        Assert.True(result.IsSuccess);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task Revoking_policy_during_inflight_send_cancels_linked_token_and_blocks_auto_apply()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "Активный", CreateRoute(), revision));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new RecordingTransport(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new AiTransportOutcome(Succeeded: true, RawJson: "{\"late\":true}");
        });
        var dispatcher = new AiRequestDispatcher(access, transport, revocationPollInterval: TimeSpan.FromMilliseconds(15));

        var snapshot = access.GetSnapshot();
        var dispatchTask = dispatcher.DispatchAsync(snapshot, CreateRequest());
        await started.Task;

        access.Set(AiAccessSnapshot.LocalOnly(Guid.NewGuid(), AiAccessUnavailableReason.PolicyRevoked));

        var result = await dispatchTask;
        Assert.False(result.IsSuccess);
        Assert.Equal(AiDispatchStatus.RevokedDuringSend, result.Status);
        Assert.Equal(CloudFailure.ConsentRevoked, result.Failure);
        Assert.True(result.TransportInvoked);
        Assert.Null(result.RawJson);
    }

    [Fact]
    public async Task Second_synthetic_consumer_reuses_IAiAccess_and_dispatcher_without_material_types()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(
            profileId,
            "Общий профиль",
            CreateRoute(CloudProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash"),
            revision,
            allowedPurposes: new[] { AiPurpose.DesignDocumentAnalysis, AiPurpose.MaterialRecognition }));

        var transport = new RecordingTransport(invocation => new AiTransportOutcome(
            Succeeded: true,
            RawJson: $"{{\"task\":\"{invocation.Request.TaskKind}\",\"stamp\":\"КЖ-01\"}}"));
        var dispatcher = new AiRequestDispatcher(access, transport);

        var snapshot = access.GetSnapshot();
        var rdRequestA = CreateRequest(
            purpose: AiPurpose.DesignDocumentAnalysis,
            taskKind: "rd-title-block/v1",
            inputFingerprint: "1111111111111111111111111111111111111111111111111111111111111111",
            correlationId: Guid.NewGuid());
        var rdRequestB = rdRequestA with { CorrelationId = Guid.NewGuid() };

        var first = await dispatcher.DispatchAsync(snapshot, rdRequestA);
        var second = await dispatcher.DispatchAsync(snapshot, rdRequestB);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.OperationId, second.OperationId);
        Assert.NotEqual(first.AttemptId, second.AttemptId);

        // Назначение AgentTask не разрешено этим профилем -> отказ до транспорта.
        var deniedAgent = await dispatcher.DispatchAsync(snapshot, CreateRequest(
            purpose: AiPurpose.AgentTask,
            taskKind: "agent-check/v1",
            inputFingerprint: "2222222222222222222222222222222222222222222222222222222222222222"));
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, deniedAgent.Status);
        Assert.Equal(AiAccessUnavailableReason.PurposeNotAllowed, deniedAgent.UnavailableReason);
        Assert.False(deniedAgent.TransportInvoked);
        Assert.Equal(2, transport.Calls);
    }

    [Fact]
    public async Task Dispatcher_rejects_model_override_outside_model_comparison_and_unsafe_routes()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => AiAccessSnapshot.ApiEnabled(
            profileId, "Небезопасный", CreateRoute(endpoint: "http://example.com/v1"), revision));
        Assert.Throws<ArgumentException>(() => AiAccessSnapshot.ApiEnabled(
            profileId, "С query", CreateRoute(endpoint: "https://api.openai.com/v1?key=secret"), revision));
        Assert.Throws<ArgumentException>(() => AiAccessSnapshot.ApiEnabled(
            profileId, "С userinfo", CreateRoute(endpoint: "https://user:pass@api.openai.com/v1"), revision));

        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "API", CreateRoute(), revision));
        var transport = new RecordingTransport();
        var dispatcher = new AiRequestDispatcher(access, transport);
        var snapshot = access.GetSnapshot();

        await Assert.ThrowsAsync<ArgumentException>(() => dispatcher.DispatchAsync(
            snapshot,
            CreateRequest(purpose: AiPurpose.MaterialRecognition, modelOverride: "openai/gpt-4.1")));

        // В режиме ModelComparison переопределение модели допустимо в рамках того же активного endpoint.
        var comparison = await dispatcher.DispatchAsync(
            snapshot,
            CreateRequest(purpose: AiPurpose.ModelComparison, taskKind: "model-benchmark/v1", modelOverride: "openai/gpt-4.1"));
        Assert.True(comparison.IsSuccess);
        Assert.Equal("openai/gpt-4.1", comparison.Model);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task Dispatcher_blocks_image_count_above_route_page_limit_without_transport()
    {
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(
            Guid.NewGuid(), "API", CreateRoute(maxPages: 4), Guid.NewGuid()));
        var transport = new RecordingTransport();
        var dispatcher = new AiRequestDispatcher(access, transport);

        var images = Enumerable.Range(1, 5)
            .Select(index => new AiInputImage(index, new byte[] { 1, 2, 3 }))
            .ToArray();
        var result = await dispatcher.DispatchAsync(access.GetSnapshot(), CreateRequest(images: images));

        Assert.Equal(AiDispatchStatus.ProviderFailure, result.Status);
        Assert.Equal(CloudFailure.TooLarge, result.Failure);
        Assert.False(result.TransportInvoked);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public void Operation_identity_is_deterministic_across_images_model_and_purpose()
    {
        var profileId = Guid.Parse("60000000-0000-0000-0000-000000000006");
        var revision = Guid.Parse("70000000-0000-0000-0000-000000000007");
        var snapshot = AiAccessSnapshot.ApiEnabled(profileId, "Профиль", CreateRoute(), revision);
        var images = new[] { new AiInputImage(1, new byte[] { 1, 2 }), new AiInputImage(3, new byte[] { 3, 4 }) };

        var req1 = CreateRequest(images: images);
        var req2 = CreateRequest(images: images, correlationId: Guid.NewGuid());
        var reqDifferentModel = CreateRequest(images: images);
        var reqDifferentPurpose = CreateRequest(purpose: AiPurpose.DesignDocumentAnalysis, images: images);

        var id1 = AiOperationIdentity.Create(snapshot, req1, "google/gemini-2.5-flash");
        var id2 = AiOperationIdentity.Create(snapshot, req2, "google/gemini-2.5-flash");
        var idOtherModel = AiOperationIdentity.Create(snapshot, reqDifferentModel, "openai/gpt-4.1-mini");
        var idOtherPurpose = AiOperationIdentity.Create(snapshot, reqDifferentPurpose, "google/gemini-2.5-flash");

        Assert.NotEqual(Guid.Empty, id1);
        Assert.Equal(id1, id2);
        Assert.NotEqual(id1, idOtherModel);
        Assert.NotEqual(id1, idOtherPurpose);
    }

    [Fact]
    public void Ai_contracts_have_no_secrets_material_document_wpf_sqlite_or_http_dependencies()
    {
        var aiTypes = typeof(IAiAccess).Assembly
            .GetTypes()
            .Where(t => t.Namespace == "DocSet.Application.AI")
            .ToArray();

        Assert.NotEmpty(aiTypes);

        string[] forbiddenMemberFragments = ["ApiKey", "Secret", "Password", "Dpapi", "HttpClient", "FinancialApproval", "BudgetLimit"];
        foreach (var type in aiTypes)
        {
            if (!type.IsEnum)
            {
                foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                {
                    Assert.DoesNotContain(forbiddenMemberFragments,
                        fragment => member.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase));
                }
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.NotEqual(typeof(MaterialDocument), property.PropertyType);
                Assert.NotEqual(typeof(Requisite), property.PropertyType);
            }
        }

        var referenced = typeof(IAiAccess).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.DoesNotContain("PresentationCore", referenced);
        Assert.DoesNotContain("PresentationFramework", referenced);
        Assert.DoesNotContain("WindowsBase", referenced);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", referenced);
        Assert.DoesNotContain("DocumentFormat.OpenXml", referenced);
        Assert.DoesNotContain("System.Net.Http", referenced);
    }

    [Fact]
    public async Task Dispatcher_distinguishes_pre_send_revocation_and_propagates_repeat_approval()
    {
        var profileId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var access = new MutableAiAccess(AiAccessSnapshot.ApiEnabled(profileId, "API", CreateRoute(), revision));
        var snapshot = access.GetSnapshot();

        var revokedBeforeSendTransport = new RecordingTransport(_ => new AiTransportOutcome(
            Succeeded: false,
            Failure: CloudFailure.ConsentRevoked,
            DiagnosticMessage: "Отозвано под блокировкой до POST.",
            TransportInvoked: false));
        var dispatcher = new AiRequestDispatcher(access, revokedBeforeSendTransport);
        var revoked = await dispatcher.DispatchAsync(snapshot, CreateRequest());
        Assert.Equal(AiDispatchStatus.RevokedBeforeSend, revoked.Status);
        Assert.Equal(CloudFailure.ConsentRevoked, revoked.Failure);
        Assert.False(revoked.TransportInvoked);

        var repeat = new CloudRepeatApproval(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "provider-managed/v1",
            Maximum: null, DateTimeOffset.UtcNow.AddMinutes(5), profileId, "USD",
            PreviousFailure: CloudFailure.Timeout, PreviousCostKnown: false, Available: null,
            RequestFingerprint: new string('A', 64), PolicyRevision: revision);
        var repeatTransport = new RecordingTransport(_ => new AiTransportOutcome(
            Succeeded: false,
            Failure: CloudFailure.AutomaticAttemptExists,
            RepeatApproval: repeat,
            TransportInvoked: false));
        var repeatDispatcher = new AiRequestDispatcher(access, repeatTransport);
        var blocked = await repeatDispatcher.DispatchAsync(snapshot, CreateRequest());
        Assert.Equal(AiDispatchStatus.ProviderFailure, blocked.Status);
        Assert.Equal(CloudFailure.AutomaticAttemptExists, blocked.Failure);
        Assert.False(blocked.TransportInvoked);
        Assert.Equal(repeat, blocked.RepeatApproval);

        Guid? forwardedAttemptId = null;
        var approvedRepeatTransport = new RecordingTransport(invocation =>
        {
            forwardedAttemptId = invocation.AttemptId;
            return new AiTransportOutcome(Succeeded: true, RawJson: "{\"ok\":true}", TransportInvoked: true);
        });
        var approvedDispatcher = new AiRequestDispatcher(access, approvedRepeatTransport);
        var repeated = await approvedDispatcher.DispatchAsync(snapshot, CreateRequest() with { RepeatApproval = repeat });
        Assert.True(repeated.IsSuccess);
        Assert.Equal(repeat.AttemptId, forwardedAttemptId);
        Assert.Equal(repeat.AttemptId, repeated.AttemptId);
    }

    private sealed class MutableAiAccess(AiAccessSnapshot initial) : IAiAccess
    {
        private AiAccessSnapshot _current = initial;

        public void Set(AiAccessSnapshot next) => Volatile.Write(ref _current, next);

        public AiAccessSnapshot GetSnapshot() => Volatile.Read(ref _current);

        public bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose)
        {
            var current = GetSnapshot();
            return current.Allows(purpose) && current.MatchesRevision(snapshot);
        }
    }

    private sealed class RecordingTransport : IAiTransportAdapter
    {
        private readonly Func<AiTransportInvocation, CancellationToken, Task<AiTransportOutcome>> _handler;
        private int _calls;

        public RecordingTransport(Func<AiTransportInvocation, AiTransportOutcome>? syncHandler = null)
        {
            _handler = (inv, _) => Task.FromResult(syncHandler?.Invoke(inv)
                ?? new AiTransportOutcome(Succeeded: true, RawJson: "{}"));
        }

        public RecordingTransport(Func<AiTransportInvocation, CancellationToken, Task<AiTransportOutcome>> asyncHandler)
        {
            _handler = asyncHandler;
        }

        public int Calls => Volatile.Read(ref _calls);

        public Task<AiTransportOutcome> ExecuteAsync(AiTransportInvocation invocation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return _handler(invocation, cancellationToken);
        }
    }
}
