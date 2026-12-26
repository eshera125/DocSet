using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

/// <summary>
/// Интеграционные тесты A01–A05 общей политики доступа к ИИ, миграции, стратегии ProviderManaged,
/// всех трёх адаптеров провайдеров, второго потребителя, отзывов, отказов и однократных повторов
/// с подменой только <see cref="HttpMessageHandler"/> (без реальных сетевых запросов).
/// </summary>
public sealed class AiAccessIntegrationTests : IDisposable
{
    private const string PrimarySecret = "synthetic-unified-ai-key-9042";
    private const string SecondarySecret = "synthetic-secondary-key-7711";
    private const string ValidAutomaticReply = """
        {"type":"passport","type_source":{"page":1,"quote":"Паспорт изделия"},
         "number":{"page":1,"quote":"Паспорт № П-42","value":"П-42","meaning":"document"},
         "date":{"page":1,"quote":"Дата оформления: март 2026","value":"2026-03","meaning":"preparation"},
         "valid_from":null,"expiration":null,"ambiguous":false}
        """;
    private const string ValidManualReply = """
        {"type":"passport","type_source":{"page":1,"quote":"Паспорт изделия"},
         "number":{"page":1,"quote":"Паспорт № П-42","value":"П-42"},
         "issued":{"page":1,"quote":"Дата выдачи 01.05.2026","value":"01.05.2026"},
         "expires":null,"manufacturer":{"page":1,"quote":"Изготовитель Завод","value":"Завод"},
         "product":null,"models":null}
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-ai-access-" + Guid.NewGuid().ToString("N"));
    private readonly FixedClock _clock = new(new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly AesGcmTestProtector _protector = new();

    private string AiDir => Path.Combine(_root, "ai");

    private AiProfileStore CreateStore(CloudBudgetLedger? ledger = null) =>
        new(AiDir, ledger ?? new CloudBudgetLedger(AiDir, _clock), _protector, _clock);

    private static CloudProfile MakeProfile(
        CloudProviderKind kind = CloudProviderKind.OpenRouter,
        Guid? id = null,
        string? model = null,
        string? endpoint = null,
        CloudOutputFormat output = CloudOutputFormat.JsonSchema,
        string name = "Активный профиль") =>
        new(
            id ?? Guid.NewGuid(),
            name,
            kind,
            endpoint ?? kind switch
            {
                CloudProviderKind.OpenRouter => CloudEndpoints.OpenRouter,
                CloudProviderKind.Gemini => CloudEndpoints.Gemini,
                _ => CloudEndpoints.OpenAi
            },
            model ?? kind switch
            {
                CloudProviderKind.OpenRouter => "google/gemini-2.5-flash",
                CloudProviderKind.Gemini => "gemini-2.5-flash",
                _ => "gpt-4.1-mini"
            },
            output,
            CloudTokenParameter.MaxCompletionTokens,
            MaxPages: 4,
            MaxRequestMiB: 12,
            MaxOutputTokens: 2048,
            Enabled: true);

    // -------------------------------------------------------------------------
    // A01: чистый профиль, LocalOnly, активация, перезапуск, миграция, бэкап, откат
    // -------------------------------------------------------------------------

    [Fact]
    public async Task A01_Fresh_store_is_LocalOnly_with_zero_posts_then_activates_and_persists_across_restart()
    {
        var store = CreateStore();
        var initial = store.GetSnapshot();
        Assert.Equal(AiAccessMode.LocalOnly, initial.Mode);
        Assert.Equal(AiAccessUnavailableReason.LocalOnlyMode, initial.UnavailableReason);
        Assert.False(initial.CanUseApi);

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var denied = await dispatcher.DispatchAsync(initial, SyntheticConsumerRequest());
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, denied.Status);
        Assert.False(denied.TransportInvoked);
        Assert.Equal(0, handler.Posts);

        // Одношаговая активация профиля и ключа
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var active = store.ActivateProfile(profile, PrimarySecret);
        Assert.True(active.CanUseApi);
        Assert.Equal(AiAccessMode.UseApi, active.Mode);
        Assert.Equal(profile.Id, active.ProfileId);
        Assert.NotEqual(Guid.Empty, active.PolicyRevision);
        Assert.DoesNotContain(PrimarySecret, File.ReadAllText(store.ProfilesPath));

        // Перезапуск (новый экземпляр AiProfileStore на том же каталоге) и второй объект
        var reopened = CreateStore();
        var reopenedSnapshot = reopened.GetSnapshot();
        Assert.True(reopenedSnapshot.CanUseApi);
        Assert.Equal(active.PolicyRevision, reopenedSnapshot.PolicyRevision);

        var reopenedDispatcher = new AiRequestDispatcher(reopened, reopened.CreateDispatcherTransport(handler));
        var ok = await reopenedDispatcher.DispatchAsync(reopenedSnapshot, SyntheticConsumerRequest());
        Assert.True(ok.IsSuccess);
        Assert.Equal(1, handler.Posts);
        Assert.Null(ok.Usage?.ActualUsd);
    }

    [Fact]
    public async Task A01_Legacy_Controlled_without_limits_auto_migrates_with_backup_new_revision_notice_and_safe_rollback()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var legacyRevision = Guid.NewGuid();
        WriteLegacyProfilesFile(
            new CloudSettings(UseOwnApi: true, Primary: profile.Id, Profiles: [profile]),
            new Dictionary<Guid, string> { [profile.Id] = PrimarySecret },
            automaticProfile: profile.Id,
            automaticTerms: "foundation-f3-profile-text-and-images-v1",
            mode: CloudProcessingMode.Controlled,
            policyRevision: legacyRevision);

        var store = CreateStore();
        var state = store.ReadState();
        Assert.True(state.Snapshot.CanUseApi);
        Assert.Equal(AiAccessMode.UseApi, state.Snapshot.Mode);
        Assert.Equal(profile.Id, state.Snapshot.ProfileId);
        Assert.NotEqual(legacyRevision, state.Snapshot.PolicyRevision);
        Assert.False(state.MigrationConfirmationRequired);
        Assert.False(string.IsNullOrWhiteSpace(state.MigrationNotice));
        Assert.True(state.HasLegacyBackup);
        Assert.True(File.Exists(store.LegacyBackupPath));
        Assert.DoesNotContain(PrimarySecret, File.ReadAllText(store.LegacyBackupPath));

        // Повторное чтение идемпотентно и сохраняет ту же ревизию
        var secondRead = CreateStore().ReadState();
        Assert.Equal(state.Snapshot.PolicyRevision, secondRead.Snapshot.PolicyRevision);
        Assert.True(secondRead.Snapshot.CanUseApi);

        // Выполняем одну проводку, затем откатываем миграцию — журнал расходов не откатывается, сеть отключена с новой ревизией
        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"stamp":"КЖ-1"}""", cost: 0.02m)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var dispatched = await dispatcher.DispatchAsync(state.Snapshot, SyntheticConsumerRequest());
        Assert.True(dispatched.IsSuccess);
        Assert.Single(store.Budget.Read().Charges);

        store.RollbackLegacyMigration();
        var afterRollback = CreateStore().GetSnapshot();
        Assert.Equal(AiAccessMode.LocalOnly, afterRollback.Mode);
        Assert.False(afterRollback.CanUseApi);
        Assert.NotEqual(legacyRevision, afterRollback.PolicyRevision);
        Assert.NotEqual(state.Snapshot.PolicyRevision, afterRollback.PolicyRevision);
        Assert.Single(store.Budget.Read().Charges);
    }

    [Theory]
    [InlineData("strict")]
    [InlineData("zero-user-limit")]
    [InlineData("zero-profile-limit")]
    [InlineData("zero-operation-limit")]
    [InlineData("zero-batch-limit")]
    [InlineData("nonzero-limit")]
    [InlineData("conflicting-ids")]
    [InlineData("manual-only")]
    [InlineData("corrupt-budget")]
    public async Task A01_Legacy_restricted_or_conflicting_policy_requires_confirmation_with_zero_posts_then_activates_without_reentering_key(string scenario)
    {
        var primary = MakeProfile(CloudProviderKind.OpenRouter, name: "Основной");
        var secondary = MakeProfile(CloudProviderKind.OpenAiCompatible, name: "Второй");
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        var ceiling = new CloudRequestCeiling(primary.Id, primary.Model, CloudEndpoints.Validate(primary).AbsoluteUri, "USD", 0m, null, null);

        switch (scenario)
        {
            case "zero-user-limit":
                ledger.SetOptionalLimits(ceiling, userMonthly: 0m);
                break;
            case "zero-profile-limit":
                ledger.SetOptionalLimits(ceiling with { Monthly = 0m }, userMonthly: null);
                break;
            case "zero-operation-limit":
                ledger.SetOptionalLimits(ceiling with { PerOperation = 0m }, userMonthly: null);
                break;
            case "zero-batch-limit":
                ledger.SetOptionalLimits(ceiling with { PerBatch = 0m }, userMonthly: null);
                break;
            case "nonzero-limit":
                ledger.SetOptionalLimits(ceiling with { Monthly = 10m }, userMonthly: 20m);
                break;
            case "corrupt-budget":
                Directory.CreateDirectory(AiDir);
                File.WriteAllText(Path.Combine(AiDir, "budget.json"), "{not-valid-json");
                break;
        }

        WriteLegacyProfilesFile(
            new CloudSettings(UseOwnApi: true, Primary: primary.Id, Profiles: [primary, secondary]),
            new Dictionary<Guid, string> { [primary.Id] = PrimarySecret, [secondary.Id] = SecondarySecret },
            automaticProfile: scenario == "manual-only" ? null : scenario == "conflicting-ids" ? secondary.Id : primary.Id,
            automaticTerms: scenario == "manual-only" ? null : "foundation-f3-profile-text-and-images-v1",
            mode: scenario == "strict" ? CloudProcessingMode.Strict : CloudProcessingMode.Controlled,
            policyRevision: Guid.NewGuid());

        var store = CreateStore(ledger);
        var state = store.ReadState();
        Assert.False(state.Snapshot.CanUseApi);
        Assert.Equal(AiAccessMode.LocalOnly, state.Snapshot.Mode);
        Assert.Equal(AiAccessUnavailableReason.MigrationConfirmationRequired, state.Snapshot.UnavailableReason);
        Assert.True(state.MigrationConfirmationRequired);
        Assert.Equal(primary.Id, state.ActiveProfileId);
        Assert.True(store.HasKey(primary.Id));
        Assert.True(state.HasLegacyBackup);

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var blocked = await dispatcher.DispatchAsync(state.Snapshot, SyntheticConsumerRequest());
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, blocked.Status);
        Assert.Equal(AiAccessUnavailableReason.MigrationConfirmationRequired, blocked.UnavailableReason);
        Assert.False(blocked.TransportInvoked);
        Assert.Equal(0, handler.Posts);

        // Однократная активация без повторного ввода ключа
        var activated = store.SavePolicy(
            AiAccessMode.UseApi,
            primary.Id,
            state.Settings,
            keyChanges: null,
            expectedPolicyRevision: state.Snapshot.PolicyRevision);
        Assert.True(activated.CanUseApi);
        Assert.False(store.ReadState().MigrationConfirmationRequired);

        var afterActivation = await dispatcher.DispatchAsync(activated, SyntheticConsumerRequest());
        if (scenario == "corrupt-budget")
        {
            // При битом budget.json даже после активации должно быть 0 POST и BudgetUnavailable!
            Assert.False(afterActivation.IsSuccess);
            Assert.Equal(CloudFailure.BudgetUnavailable, afterActivation.Failure);
            Assert.False(afterActivation.TransportInvoked);
            Assert.Equal(0, handler.Posts);
        }
        else
        {
            // Старые 0-лимиты и тарифы не мешают даже первой отправке
            Assert.True(afterActivation.IsSuccess);
            Assert.True(afterActivation.TransportInvoked);
            Assert.Equal(1, handler.Posts);
        }
    }

    [Theory]
    [InlineData("corrupt-json", AiAccessUnavailableReason.PolicyCorrupted)]
    [InlineData("unsupported-version", AiAccessUnavailableReason.UnsupportedPolicyVersion)]
    public async Task A01_Corrupt_or_unsupported_policy_stays_local_with_zero_posts_and_preserves_original_bytes(
        string variant, AiAccessUnavailableReason expectedReason)
    {
        Directory.CreateDirectory(AiDir);
        string path = Path.Combine(AiDir, "profiles.json");
        byte[] raw = variant == "corrupt-json"
            ? Encoding.UTF8.GetBytes("{corrupt-policy")
            : Encoding.UTF8.GetBytes("""{"PolicyVersion":99,"Settings":{"UseOwnApi":true},"Keys":{}}""");
        File.WriteAllBytes(path, raw);

        var store = CreateStore();
        var snapshot = store.GetSnapshot();
        Assert.False(snapshot.CanUseApi);
        Assert.Equal(expectedReason, snapshot.UnavailableReason);
        Assert.Equal(raw, File.ReadAllBytes(path));
        Assert.False(File.Exists(store.LegacyBackupPath));

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var denied = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest());
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, denied.Status);
        Assert.Equal(expectedReason, denied.UnavailableReason);
        Assert.Equal(0, handler.Posts);
    }

    [Fact]
    public void A01_Key_deletion_scrubs_backup_destination_change_drops_key_and_stale_form_is_rejected()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter, name: "Профиль 1");
        WriteLegacyProfilesFile(
            new CloudSettings(UseOwnApi: true, Primary: profile.Id, Profiles: [profile]),
            new Dictionary<Guid, string> { [profile.Id] = PrimarySecret },
            automaticProfile: profile.Id,
            automaticTerms: "foundation-f3-profile-text-and-images-v1",
            mode: CloudProcessingMode.Controlled,
            policyRevision: Guid.NewGuid());

        var store = CreateStore();
        var snap1 = store.GetSnapshot();
        Assert.True(snap1.CanUseApi);
        Assert.True(File.Exists(store.LegacyBackupPath));

        // Переименование и обновление статуса проверки не меняют PolicyRevision
        var renamed = store.SavePolicy(
            AiAccessMode.UseApi,
            profile.Id,
            store.ReadState().Settings with { Profiles = [profile with { Name = "Новое имя", CheckStatus = "OK", CheckedAt = _clock.Now }] },
            expectedPolicyRevision: snap1.PolicyRevision);
        Assert.Equal(snap1.PolicyRevision, renamed.PolicyRevision);

        // Устаревшая форма с чужой ревизией отклоняется без записи
        Assert.Throws<InvalidOperationException>(() =>
            store.SavePolicy(AiAccessMode.LocalOnly, profile.Id, store.ReadState().Settings, expectedPolicyRevision: Guid.NewGuid()));

        // Смена назначения (endpoint/provider) не переносит старый ключ
        var switchedDestination = profile with { Provider = CloudProviderKind.OpenAiCompatible, Endpoint = CloudEndpoints.OpenAi, Model = "gpt-4.1-mini" };
        Assert.Throws<CloudRequestException>(() =>
            store.SavePolicy(AiAccessMode.UseApi, profile.Id, new CloudSettings(true, profile.Id, Profiles: [switchedDestination]),
                keyChanges: null, expectedPolicyRevision: snap1.PolicyRevision));
        Assert.Equal(snap1.PolicyRevision, store.GetSnapshot().PolicyRevision);

        // Переключение в LocalOnly сохраняет зашифрованный ключ и меняет ревизию
        var local = store.SetLocalOnly(expectedPolicyRevision: snap1.PolicyRevision);
        Assert.Equal(AiAccessMode.LocalOnly, local.Mode);
        Assert.NotEqual(snap1.PolicyRevision, local.PolicyRevision);
        Assert.True(store.HasKey(profile.Id));

        // Удаление ключа очищает его и из profiles.json, и из резервной копии legacy
        store.DeleteKey(profile.Id, expectedPolicyRevision: local.PolicyRevision);
        Assert.False(store.HasKey(profile.Id));
        var backupNode = JsonNode.Parse(File.ReadAllText(store.LegacyBackupPath))!.AsObject();
        Assert.Empty(backupNode["Keys"]!.AsObject());
    }

    [Fact]
    public void A01_Key_deletion_fails_without_committing_when_legacy_backup_scrub_fails_and_scrubbed_key_stays_absent_after_rollback()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter, name: "Профиль с бэкапом");
        WriteLegacyProfilesFile(
            new CloudSettings(UseOwnApi: true, Primary: profile.Id, Profiles: [profile]),
            new Dictionary<Guid, string> { [profile.Id] = PrimarySecret },
            automaticProfile: profile.Id,
            automaticTerms: "foundation-f3-profile-text-and-images-v1",
            mode: CloudProcessingMode.Controlled,
            policyRevision: Guid.NewGuid());

        var store = CreateStore();
        var snap = store.GetSnapshot();
        Assert.True(snap.CanUseApi);
        Assert.True(store.HasKey(profile.Id));
        Assert.True(File.Exists(store.LegacyBackupPath));

        // 1. Отказ записи в резервную копию (ReadOnly) не подавляется и не фиксирует удаление ключа в profiles.json
        File.SetAttributes(store.LegacyBackupPath, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                store.DeleteKey(profile.Id, expectedPolicyRevision: snap.PolicyRevision));
            Assert.True(store.HasKey(profile.Id));
            Assert.Equal(PrimarySecret, store.Read(profile));
            Assert.Equal(snap.PolicyRevision, store.GetSnapshot().PolicyRevision);
            Assert.Equal(AiAccessMode.UseApi, store.GetSnapshot().Mode);
        }
        finally
        {
            File.SetAttributes(store.LegacyBackupPath, FileAttributes.Normal);
        }

        // 2. Повреждённая резервная копия также блокирует удаление ключа без молчаливого подавления
        byte[] validBackup = File.ReadAllBytes(store.LegacyBackupPath);
        try
        {
            File.WriteAllText(store.LegacyBackupPath, "{corrupt-legacy-backup");
            Assert.Throws<InvalidDataException>(() =>
                store.DeleteKey(profile.Id, expectedPolicyRevision: snap.PolicyRevision));
            Assert.True(store.HasKey(profile.Id));
            Assert.Equal(snap.PolicyRevision, store.GetSnapshot().PolicyRevision);
        }
        finally
        {
            File.WriteAllBytes(store.LegacyBackupPath, validBackup);
        }

        // 3. После восстановления записи удаление очищает и резервную копию, и profiles.json; rollback не восстанавливает удалённый ключ
        store.DeleteKey(profile.Id, expectedPolicyRevision: snap.PolicyRevision);
        Assert.False(store.HasKey(profile.Id));
        Assert.Null(store.Read(profile));
        var backupNode = JsonNode.Parse(File.ReadAllText(store.LegacyBackupPath))!.AsObject();
        Assert.Empty(backupNode["Keys"]!.AsObject());

        store.RollbackLegacyMigration();
        var afterRollback = CreateStore();
        Assert.Equal(AiAccessMode.LocalOnly, afterRollback.GetSnapshot().Mode);
        Assert.False(afterRollback.HasKey(profile.Id));
        Assert.Null(afterRollback.Read(profile));
    }

    [Fact]
    public async Task A01_Deleting_inactive_profile_key_preserves_active_profile_allowed_purposes()
    {
        var active = MakeProfile(CloudProviderKind.OpenRouter, name: "Активный");
        var inactive = MakeProfile(CloudProviderKind.OpenAiCompatible, name: "Запасной");
        var store = CreateStore();
        var initial = store.SavePolicy(
            AiAccessMode.UseApi,
            active.Id,
            new CloudSettings(UseOwnApi: true, Primary: active.Id, Profiles: [active, inactive]),
            new Dictionary<Guid, string?> { [active.Id] = PrimarySecret, [inactive.Id] = SecondarySecret },
            allowedPurposes: [AiPurpose.MaterialRecognition, AiPurpose.DesignDocumentAnalysis]);

        Assert.True(initial.Allows(AiPurpose.DesignDocumentAnalysis));
        Assert.False(initial.Allows(AiPurpose.AgentTask));
        Assert.True(store.HasKey(inactive.Id));

        store.DeleteKey(inactive.Id, expectedPolicyRevision: initial.PolicyRevision);

        Assert.False(store.HasKey(inactive.Id));
        Assert.True(store.HasKey(active.Id));
        var afterDelete = store.GetSnapshot();
        Assert.True(afterDelete.CanUseApi);
        Assert.Equal(initial.PolicyRevision, afterDelete.PolicyRevision);
        Assert.True(afterDelete.Allows(AiPurpose.MaterialRecognition));
        Assert.True(afterDelete.Allows(AiPurpose.DesignDocumentAnalysis));
        Assert.False(afterDelete.Allows(AiPurpose.AgentTask));

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"stamp":"КЖ-01"}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var denied = await dispatcher.DispatchAsync(afterDelete, SyntheticConsumerRequest(AiPurpose.AgentTask));
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, denied.Status);
        Assert.Equal(AiAccessUnavailableReason.PurposeNotAllowed, denied.UnavailableReason);
        Assert.False(denied.TransportInvoked);
        Assert.Equal(0, handler.Posts);

        var allowed = await dispatcher.DispatchAsync(afterDelete, SyntheticConsumerRequest(AiPurpose.DesignDocumentAnalysis));
        Assert.True(allowed.IsSuccess);
        Assert.Equal(1, handler.Posts);
    }

    // -------------------------------------------------------------------------
    // A01 + A02: все 3 адаптера (manual / automatic / batch) и 2-й потребитель без цены и с 0-лимитами
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    [InlineData(CloudProviderKind.Gemini)]
    public async Task A01_ProviderManaged_runs_manual_automatic_and_batch_for_all_three_adapters_without_price_and_with_zero_limits(
        CloudProviderKind kind)
    {
        var profile = MakeProfile(kind);
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        var ceiling = new CloudRequestCeiling(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri,
            "USD", 0m, Monthly: 0m, PerOperation: 0m, PerBatch: 0m);
        ledger.SetOptionalLimits(ceiling, userMonthly: 0m);
        var quote = ledger.Quote(profile, admission: CloudAdmissionStrategy.ProviderManaged);
        Assert.NotNull(quote);
        Assert.True(quote.CanDispatch);
        Assert.Null(quote.Approval);
        Assert.Null(quote.Cost.LocalReserve);

        var store = CreateStore(ledger);
        var snapshot = store.ActivateProfile(profile, PrimarySecret);

        using var manualSource = new TempSourceFile("manual-doc.pdf", "manual-pdf-bytes");
        using var autoSource = new TempSourceFile("auto-doc.pdf", "auto-pdf-bytes");
        using var batchSource = new TempSourceFile("batch-doc.pdf", "batch-pdf-bytes");
        string attemptsDir = Path.Combine(_root, "attempts-" + kind);

        int callIndex = 0;
        using var handler = new MockHandler((req, _) =>
        {
            VerifyAuthHeader(req, kind, PrimarySecret);
            int idx = Interlocked.Increment(ref callIndex);
            string body = idx == 1 ? ValidManualReply : ValidAutomaticReply;
            return Task.FromResult(ProviderReply(kind, body, cost: null));
        });

        using var http = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler, disposeHandler: false);
        var providers = new ICloudVisionProvider[]
        {
            new OpenRouterVisionProvider(http),
            new OpenAiCompatibleVisionProvider(http),
            new GeminiVisionProvider(http)
        };
        var fixture = new FixturePages();
        var cloud = new CloudRecognition(fixture, fixture, fixture, providers);
        var automatic = new AutomaticMaterialRecognition(new DocumentPageSelector(fixture, fixture, fixture), cloud);

        // 1. Ручной вход
        var manualPlan = await cloud.PrepareAsync(manualSource.Path, CloudRecognitionMode.DirectVision, default);
        var manualResult = await cloud.ReadAsync(manualPlan.Approve(snapshot, RecognizedKind.Passport, [1], store), default);
        Assert.Equal("П-42", manualResult.Fields.Single(f => f.Field == Requisite.Number).Value);

        // 2. Автоматический одиночный вход
        var autoPlan = await automatic.PrepareAsync(autoSource.Path, default);
        var autoTarget = CreateAttachment(autoPlan);
        var autoEntry = await automatic.ReadPreparedAsync(autoTarget, autoPlan, snapshot, store, default, null,
            new JsonRecognitionStore(attemptsDir), retry: false, record: _ => { });
        Assert.Equal(AutomaticRecognitionStatus.Recognized, autoEntry.Status);
        Assert.Equal("П-42", autoEntry.Fields.Single(f => f.Field == Requisite.Number).Value);

        // 3. Пакетный вход (с BudgetGroupId, при нулевом PerBatch в старом budget.json)
        var batchPlan = await automatic.PrepareAsync(batchSource.Path, default);
        var batchTarget = CreateAttachment(batchPlan);
        var batchEntry = await automatic.ReadPreparedAsync(batchTarget, batchPlan, snapshot, store, default, null,
            new JsonRecognitionStore(attemptsDir), retry: false, record: _ => { }, budgetGroupId: Guid.NewGuid());
        Assert.Equal(AutomaticRecognitionStatus.Recognized, batchEntry.Status);

        Assert.Equal(3, handler.Posts);
        var charges = ledger.Read().Charges;
        Assert.Equal(3, charges.Count);
        Assert.All(charges, charge =>
        {
            Assert.Equal(0m, charge.Reserved);
            Assert.False(charge.HasMonetaryReserve);
            Assert.False(charge.HasMonetaryLimit);
            Assert.Null(charge.Actual);
            Assert.Equal(CloudAdmissionStrategy.ProviderManaged, charge.AdmissionStrategy);
            Assert.Null(charge.ProcessingMode);
            Assert.Equal(CloudChargeState.Unknown, charge.State);
            Assert.True(charge.InferenceSucceeded);
            Assert.True(charge.InputTokens > 0);
            Assert.True(charge.OutputTokens > 0);
        });
    }

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    [InlineData(CloudProviderKind.Gemini)]
    public async Task A01_Second_synthetic_consumer_works_across_all_three_adapters_with_zero_limits_and_blocks_disallowed_purpose(
        CloudProviderKind kind)
    {
        var profile = MakeProfile(kind);
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        ledger.SetOptionalLimits(
            new CloudRequestCeiling(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 0m, 0m, 0m, PerBatch: 0m),
            userMonthly: 0m);

        var store = CreateStore(ledger);
        var snapshot = store.ActivateProfile(profile, PrimarySecret,
            allowedPurposes: [AiPurpose.DesignDocumentAnalysis, AiPurpose.MaterialRecognition]);

        using var handler = new MockHandler(async (req, ct) =>
        {
            VerifyAuthHeader(req, kind, PrimarySecret);
            string bodyText = await req.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain(PrimarySecret, bodyText);
            if (kind == CloudProviderKind.OpenRouter)
            {
                using var doc = JsonDocument.Parse(bodyText);
                var routing = doc.RootElement.GetProperty("provider");
                Assert.True(routing.GetProperty("zdr").GetBoolean());
                Assert.False(routing.GetProperty("allow_fallbacks").GetBoolean());
                Assert.Equal("deny", routing.GetProperty("data_collection").GetString());
            }
            return ProviderReply(kind, """{"sheet":"КЖ-01","revision":"2"}""", cost: null);
        });

        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var rdResult = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(AiPurpose.DesignDocumentAnalysis));
        Assert.True(rdResult.IsSuccess);
        Assert.True(rdResult.TransportInvoked);
        Assert.Contains("КЖ-01", rdResult.RawJson);
        Assert.Null(rdResult.Usage?.ActualUsd);
        Assert.Equal(1, handler.Posts);

        var deniedAgent = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(AiPurpose.AgentTask));
        Assert.Equal(AiDispatchStatus.DeniedByPolicy, deniedAgent.Status);
        Assert.Equal(AiAccessUnavailableReason.PurposeNotAllowed, deniedAgent.UnavailableReason);
        Assert.False(deniedAgent.TransportInvoked);
        Assert.Equal(1, handler.Posts);
    }

    // -------------------------------------------------------------------------
    // A02: AiTestRunner с IAiAccess без ConfirmTransfer и с тестовой вариацией модели
    // -------------------------------------------------------------------------

    [Fact]
    public async Task A02_AiTestRunner_runs_model_override_on_active_profile_without_confirm_callback_and_stops_on_revocation()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter, model: "google/gemini-2.5-flash");
        var store = CreateStore();
        var snapshot = store.ActivateProfile(profile, PrimarySecret);
        using var source = new TempSourceFile("ai-test.pdf", "ai-test-bytes");

        var sentModels = new List<string>();
        using var handler = new MockHandler(async (req, ct) =>
        {
            VerifyAuthHeader(req, CloudProviderKind.OpenRouter, PrimarySecret);
            using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            sentModels.Add(doc.RootElement.GetProperty("model").GetString()!);
            return ProviderReply(CloudProviderKind.OpenRouter, ValidManualReply, cost: null);
        });

        using var http = store.CreateProviderManagedTransport(snapshot, AiPurpose.ModelComparison, handler, disposeHandler: false);
        var fixture = new FixturePages();
        var cloud = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http)]);
        var runner = new AiTestRunner(cloud, new AiTestingStore(store.TestingHistoryDirectory));
        var plan = await cloud.PrepareAsync(source.Path, CloudRecognitionMode.DirectVision, default);
        var testCase = AiTestCase.Create(plan, [1]);
        var route = new OpenRouterRoute("zdr/route", CloudTokenParameter.MaxTokens);

        var run = await runner.RunAsync(testCase, plan, snapshot, store, default, modelOverride: "openai/gpt-4.1-mini", route: route);
        Assert.Equal(AiTestStatus.Succeeded, run.Status);
        Assert.Equal("openai/gpt-4.1-mini", Assert.Single(sentModels));
        Assert.Equal(1, handler.Posts);

        // После отзыва политики повторный запуск даёт ConsentRevoked и 0 POST
        store.SetLocalOnly(expectedPolicyRevision: snapshot.PolicyRevision);
        var revoked = await Assert.ThrowsAsync<CloudRequestException>(() =>
            runner.RunAsync(testCase, plan, snapshot, store, default, modelOverride: "openai/gpt-4.1-mini", route: route));
        Assert.Equal(CloudFailure.ConsentRevoked, revoked.Failure);
        Assert.Equal(1, handler.Posts);
    }

    // -------------------------------------------------------------------------
    // A03: отзыв до POST, отзыв во время POST (250 мс), JsonRecognitionStore.Reserve safeRetry
    // -------------------------------------------------------------------------

    [Fact]
    public async Task A03_Revocation_before_post_allows_safe_retry_while_revocation_during_post_cancels_and_blocks_auto_retry()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var store = CreateStore();
        var snapshot = store.ActivateProfile(profile, PrimarySecret);
        string attemptsDir = Path.Combine(_root, "attempts-revoke");
        var attemptStore = new JsonRecognitionStore(attemptsDir);
        using var sourceBefore = new TempSourceFile("before-post.pdf", "before-post-bytes");
        using var sourceDuring = new TempSourceFile("during-post.pdf", "during-post-bytes");
        var fixture = new FixturePages();

        // Часть 1: отзыв ДО POST (через другой экземпляр хранилища) -> Dispatched=false, NotSent, 0 POST, safeRetry разрешён после повторной активации
        using var unusedHandler = new MockHandler((_, _) => throw new InvalidOperationException("POST must not happen before send revocation"));
        using (var httpBefore = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, unusedHandler, disposeHandler: false))
        {
            var cloudBefore = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(httpBefore)]);
            var planBefore = await new DocumentPageSelector(fixture, fixture, fixture).PrepareAsync(sourceBefore.Path, default);
            int checks = 0;
            var revokedBefore = await Assert.ThrowsAsync<CloudRequestException>(() =>
                cloudBefore.ReadAutomaticAsync(planBefore, profile, () =>
                {
                    if (++checks == 2) CreateStore().SetLocalOnly(snapshot.PolicyRevision);
                    return true;
                }, default, attempts: attemptStore, policyRevision: snapshot.PolicyRevision));
            Assert.Equal(CloudFailure.ConsentRevoked, revokedBefore.Failure);
            Assert.Equal(false, revokedBefore.Dispatched);
            Assert.Equal(0, unusedHandler.Posts);
        }

        // Повторно активируем политику -> для отменённого ДО POST ключа автоматический повтор разрешён (safeRetry == true)
        var reactivated = CreateStore().ActivateProfile(profile, PrimarySecret);
        using var okHandler = new MockHandler((_, _) => Task.FromResult(ProviderReply(CloudProviderKind.OpenRouter, ValidAutomaticReply, cost: null)));
        using (var httpRetry = store.CreateProviderManagedTransport(reactivated, AiPurpose.MaterialRecognition, okHandler, disposeHandler: false))
        {
            var cloudRetry = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(httpRetry)]);
            var planBefore = await new DocumentPageSelector(fixture, fixture, fixture).PrepareAsync(sourceBefore.Path, default);
            var retried = await cloudRetry.ReadAutomaticAsync(planBefore, reactivated, store, default, attempts: attemptStore);
            Assert.Equal("П-42", retried.Fields.Single(f => f.Field == Requisite.Number).Value);
            Assert.Equal(1, okHandler.Posts);
        }

        // Часть 2: отзыв ВО ВРЕМЯ POST из второго экземпляра -> 250 мс наблюдатель отменяет HTTP, ledger=Unknown, safeRetry ЗАБЛОКИРОВАН
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slowHandler = new MockHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
            return ProviderReply(CloudProviderKind.OpenRouter, ValidAutomaticReply, cost: null);
        });

        AutomaticCloudAttempt? observed = null;
        using (var httpDuring = store.CreateProviderManagedTransport(reactivated, AiPurpose.MaterialRecognition, slowHandler, disposeHandler: false))
        {
            var cloudDuring = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(httpDuring)]);
            var planDuring = await new DocumentPageSelector(fixture, fixture, fixture).PrepareAsync(sourceDuring.Path, default);
            var task = cloudDuring.ReadAutomaticAsync(planDuring, reactivated, store, default, attempts: attemptStore, observe: a => observed = a);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            CreateStore().SetLocalOnly(reactivated.PolicyRevision);

            var revokedDuring = await Assert.ThrowsAsync<CloudRequestException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(CloudFailure.ConsentRevoked, revokedDuring.Failure);
            Assert.Equal(true, revokedDuring.Dispatched);
            Assert.Equal(1, slowHandler.Posts);
        }

        Assert.NotNull(observed);
        Assert.Equal(AutomaticCloudState.Uncertain, observed!.State);
        Assert.Equal(true, observed.Operation.Dispatched);

        // Повторно включаем API и пробуем без retry=true -> JsonRecognitionStore.Reserve обязан заблокировать (0 POST)!
        var reenabled = CreateStore().ActivateProfile(profile, PrimarySecret);
        using var guardHandler = new MockHandler((_, _) => Task.FromResult(ProviderReply(CloudProviderKind.OpenRouter, ValidAutomaticReply, cost: null)));
        using (var httpAfter = store.CreateProviderManagedTransport(reenabled, AiPurpose.MaterialRecognition, guardHandler, disposeHandler: false))
        {
            var cloudAfter = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(httpAfter)]);
            var planDuring = await new DocumentPageSelector(fixture, fixture, fixture).PrepareAsync(sourceDuring.Path, default);
            var blocked = await Assert.ThrowsAsync<CloudRequestException>(() =>
                cloudAfter.ReadAutomaticAsync(planDuring, reenabled, store, default, attempts: attemptStore));
            Assert.Equal(CloudFailure.AutomaticAttemptExists, blocked.Failure);
            Assert.Equal(0, guardHandler.Posts);
        }
    }

    [Fact]
    public async Task A03_Stale_manual_approval_without_access_is_rejected_by_reactivated_transport_with_zero_posts()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var store = CreateStore();
        var snapshot1 = store.ActivateProfile(profile, PrimarySecret);
        using var source = new TempSourceFile("stale-manual.pdf", "stale-manual-bytes");
        var fixture = new FixturePages();

        // Формируем ручное задание по старому снимку без передачи access (hasConsent == null)
        CloudPagePlan plan;
        using (var unusedHandler = new MockHandler((_, _) => throw new InvalidOperationException("Must not POST")))
        using (var http1 = store.CreateProviderManagedTransport(snapshot1, AiPurpose.MaterialRecognition, unusedHandler, disposeHandler: false))
        {
            var cloud1 = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http1)]);
            plan = await cloud1.PrepareAsync(source.Path, CloudRecognitionMode.DirectVision, default);
        }
        var staleApproval = plan.Approve(snapshot1, RecognizedKind.Passport, [1]);

        // Отключаем и повторно активируем тот же профиль -> новая PolicyRevision
        var local = store.SetLocalOnly(expectedPolicyRevision: snapshot1.PolicyRevision);
        var snapshot2 = store.ActivateProfile(profile, PrimarySecret, expectedPolicyRevision: local.PolicyRevision);
        Assert.NotEqual(snapshot1.PolicyRevision, snapshot2.PolicyRevision);

        using var handler = new MockHandler((_, _) => Task.FromResult(ProviderReply(CloudProviderKind.OpenRouter, ValidManualReply, cost: null)));
        using var http2 = store.CreateProviderManagedTransport(snapshot2, AiPurpose.MaterialRecognition, handler, disposeHandler: false);
        var cloud2 = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http2)]);

        var error = await Assert.ThrowsAsync<CloudRequestException>(() => cloud2.ReadAsync(staleApproval, default));
        Assert.Equal(CloudFailure.ConsentRevoked, error.Failure);
        Assert.Equal(false, error.Dispatched);
        Assert.Equal(0, handler.Posts);
        Assert.Empty(store.Budget.Read().Charges);
    }

    // -------------------------------------------------------------------------
    // A04: 401–5xx, таймаут, невалидный JSON, эхо секрета, утечка ключа в тексте, битый журнал, лимит 2 живых попыток
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(401, CloudFailure.Unauthorized)]
    [InlineData(402, CloudFailure.Billing)]
    [InlineData(403, CloudFailure.Unauthorized)]
    [InlineData(429, CloudFailure.RateLimit)]
    [InlineData(500, CloudFailure.Transport)]
    [InlineData(503, CloudFailure.Transport)]
    public async Task A04_Http_errors_never_auto_retry_or_leak_secret_and_record_unknown_outcome(int statusCode, CloudFailure expectedFailure)
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var store = CreateStore();
        var snapshot = store.ActivateProfile(profile, PrimarySecret);

        using var handler = new MockHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent("server error containing " + PrimarySecret)
        }));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var result = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(expectedFailure, result.Failure);
        Assert.True(result.TransportInvoked);
        Assert.Equal(1, handler.Posts);
        Assert.DoesNotContain(PrimarySecret, result.DiagnosticMessage ?? "");
        Assert.DoesNotContain(PrimarySecret, File.ReadAllText(Path.Combine(AiDir, "budget.json")));

        var charge = Assert.Single(store.Budget.Read().Charges);
        Assert.Equal(CloudChargeState.Unknown, charge.State);
        Assert.Equal(statusCode, charge.HttpStatus);
        Assert.Equal(expectedFailure, charge.Failure);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A04_Rejects_escaped_secrets_in_nested_schema_before_post(bool propertyName, bool escapedBackslash)
    {
        var store = CreateStore();
        var snapshot = store.ActivateProfile(MakeProfile(CloudProviderKind.OpenRouter), PrimarySecret);
        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        string encoded = PrimarySecret.Replace("-", escapedBackslash ? @"\\u002d" : @"\u002d", StringComparison.Ordinal);
        string schema = propertyName
            ? """{"anyOf":[{"properties":{"KEY":{"type":"string"}}}]}"""
            : """{"anyOf":[{"enum":["KEY"]}]}""";

        var result = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest() with
        {
            OutputJsonSchema = schema.Replace("KEY", encoded, StringComparison.Ordinal)
        });

        Assert.Equal(CloudFailure.Configuration, result.Failure);
        Assert.False(result.TransportInvoked);
        Assert.Equal(0, handler.Posts);
        Assert.Empty(store.Budget.Read().Charges);
    }

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    [InlineData(CloudProviderKind.Gemini)]
    public async Task A04_RouteTag_with_secret_is_rejected_before_reserve_history_and_post_for_all_providers(CloudProviderKind kind)
    {
        var store = CreateStore();
        var snapshot = store.ActivateProfile(MakeProfile(kind), PrimarySecret);
        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        using var http = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler, disposeHandler: false);
        ICloudVisionProvider provider = kind switch
        {
            CloudProviderKind.OpenRouter => new OpenRouterVisionProvider(http),
            CloudProviderKind.Gemini => new GeminiVisionProvider(http),
            _ => new OpenAiCompatibleVisionProvider(http)
        };
        string historyDir = Directory.CreateDirectory(Path.Combine(_root, "route-history-" + kind)).FullName;
        var fixture = new FixturePages();
        var cloud = new CloudRecognition(fixture, fixture, fixture, [provider], new JsonRecognitionStore(historyDir));
        using var source = new TempSourceFile("route-secret-" + kind + ".pdf", "route-secret-bytes");
        var plan = await cloud.PrepareAsync(source.Path, CloudRecognitionMode.DirectVision, default);

        var error = await Assert.ThrowsAsync<CloudRequestException>(() => cloud.ReadAsync(
            plan.Approve(snapshot, RecognizedKind.Passport, [1], store,
                route: new OpenRouterRoute(PrimarySecret, CloudTokenParameter.MaxTokens)), default));

        Assert.Equal(CloudFailure.Configuration, error.Failure);
        Assert.Equal(false, error.Dispatched);
        Assert.Equal(0, handler.Posts);
        Assert.Empty(Directory.EnumerateFiles(historyDir, "*.json", SearchOption.AllDirectories));
        Assert.Empty(store.Budget.Read().Charges);
    }

    [Fact]
    public async Task A04_Timeout_invalid_json_echoed_secret_outgoing_secret_and_two_live_limit_behave_safely()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var store = CreateStore();
        var snapshot = store.ActivateProfile(profile, PrimarySecret);

        // 1. Исходящий текст содержит секрет -> 0 POST
        using var secretCheckHandler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(secretCheckHandler));
        var leakedOutgoing = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest() with { UserContent = "OCR text " + PrimarySecret });
        Assert.False(leakedOutgoing.IsSuccess);
        Assert.Equal(CloudFailure.Configuration, leakedOutgoing.Failure);
        Assert.False(leakedOutgoing.TransportInvoked);
        Assert.Equal(0, secretCheckHandler.Posts);

        // 1b. OutputSchemaName содержит секрет -> 0 POST
        var leakedSchemaName = await dispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest() with { OutputSchemaName = "schema_" + PrimarySecret });
        Assert.False(leakedSchemaName.IsSuccess);
        Assert.Equal(CloudFailure.Configuration, leakedSchemaName.Failure);
        Assert.False(leakedSchemaName.TransportInvoked);
        Assert.Equal(0, secretCheckHandler.Posts);

        // 1c. Обычный OpenRouterVisionProvider с секретом в input.Route.Tag -> 0 POST
        using var routeSource = new TempSourceFile("route-secret.pdf", "route-secret-bytes");
        var routeFixture = new FixturePages();
        using (var routeHttp = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, secretCheckHandler, disposeHandler: false))
        {
            string historyDir = Directory.CreateDirectory(Path.Combine(_root, "route-history")).FullName;
            var routeCloud = new CloudRecognition(routeFixture, routeFixture, routeFixture,
                [new OpenRouterVisionProvider(routeHttp)], new JsonRecognitionStore(historyDir));
            var routePlan = await routeCloud.PrepareAsync(routeSource.Path, CloudRecognitionMode.DirectVision, default);

            var leakedKeyRoute = await Assert.ThrowsAsync<CloudRequestException>(() => routeCloud.ReadAsync(
                routePlan.Approve(snapshot, RecognizedKind.Passport, [1], store,
                    route: new OpenRouterRoute(PrimarySecret, CloudTokenParameter.MaxTokens)), default));
            Assert.Equal(CloudFailure.Configuration, leakedKeyRoute.Failure);
            Assert.Equal(false, leakedKeyRoute.Dispatched);

            var leakedTokenRoute = await Assert.ThrowsAsync<CloudRequestException>(() => routeCloud.ReadAsync(
                routePlan.Approve(snapshot, RecognizedKind.Passport, [1], store,
                    route: new OpenRouterRoute("sk-or-v1-synthetictag999", CloudTokenParameter.MaxTokens)), default));
            Assert.Equal(CloudFailure.Configuration, leakedTokenRoute.Failure);
            Assert.Equal(false, leakedTokenRoute.Dispatched);

            var escapedRoute = await Assert.ThrowsAsync<CloudRequestException>(() => routeCloud.ReadAsync(
                routePlan.Approve(snapshot, RecognizedKind.Passport, [1], store,
                    route: new OpenRouterRoute(@"\u0073" + PrimarySecret[1..], CloudTokenParameter.MaxTokens)), default));
            Assert.Equal(CloudFailure.Configuration, escapedRoute.Failure);
            Assert.Equal(false, escapedRoute.Dispatched);
            Assert.Empty(Directory.EnumerateFiles(historyDir, "*.json", SearchOption.AllDirectories));
        }
        Assert.Equal(0, secretCheckHandler.Posts);
        Assert.Empty(store.Budget.Read().Charges);

        // 2. Эхо секрета в ответе -> InvalidResponse, 0 автоповторов, 0 секретов в журнале
        using var echoHandler = new MockHandler((_, _) => Task.FromResult(OpenAiReply($$"""{"echo":"{{PrimarySecret}}"}""", cost: null)));
        var echoDispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(echoHandler));
        var echoResult = await echoDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('1', 64)));
        Assert.Equal(AiDispatchStatus.InvalidResponse, echoResult.Status);
        Assert.Equal(CloudFailure.InvalidResponse, echoResult.Failure);
        Assert.Null(echoResult.RawJson);
        Assert.Equal(1, echoHandler.Posts);
        Assert.DoesNotContain(PrimarySecret, File.ReadAllText(Path.Combine(AiDir, "budget.json")));

        // 2b. Невалидный JSON модели -> InvalidResponse, 1 POST, 0 автоповторов
        using var invalidJsonHandler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("not-a-json-payload", cost: null)));
        var invalidJsonDispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(invalidJsonHandler));
        var invalidJsonResult = await invalidJsonDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('6', 64)));
        Assert.Equal(AiDispatchStatus.InvalidResponse, invalidJsonResult.Status);
        Assert.Equal(CloudFailure.InvalidResponse, invalidJsonResult.Failure);
        Assert.Null(invalidJsonResult.RawJson);
        Assert.Equal(1, invalidJsonHandler.Posts);

        // 3. Таймаут -> OutcomeUnknown, 1 POST, 0 автоповторов
        using var timeoutHandler = new MockHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return OpenAiReply("""{"ok":true}""", cost: null);
        });
        var timeoutDispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(timeoutHandler, timeout: TimeSpan.FromMilliseconds(100)));
        var timedOut = await timeoutDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('2', 64)));
        Assert.Equal(AiDispatchStatus.OutcomeUnknown, timedOut.Status);
        Assert.Equal(CloudFailure.Timeout, timedOut.Failure);
        Assert.Equal(1, timeoutHandler.Posts);

        // 4. Не более 2 одновременно живых попыток (3-я получает CloudBusy и 0 POST)
        var entered = new CountdownEvent(2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var concurrentHandler = new MockHandler(async (_, ct) =>
        {
            entered.Signal();
            await release.Task.WaitAsync(ct);
            return OpenAiReply("""{"ok":true}""", cost: null);
        });
        var concDispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(concurrentHandler));
        var first = concDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('3', 64)));
        var second = concDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('4', 64)));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        var third = await concDispatcher.DispatchAsync(snapshot, SyntheticConsumerRequest(fingerprint: new string('5', 64)));
        Assert.Equal(AiDispatchStatus.ProviderFailure, third.Status);
        Assert.Equal(CloudFailure.CloudBusy, third.Failure);
        Assert.False(third.TransportInvoked);
        Assert.Equal(2, concurrentHandler.Posts);

        release.TrySetResult();
        var results = await Task.WhenAll(first, second);
        Assert.All(results, r => Assert.True(r.IsSuccess));
    }

    // -------------------------------------------------------------------------
    // A05: Повтор после Unknown и Confirmed — однократный CloudRepeatApproval (<=5 мин, отпечаток, ревизия, сверка, без цены)
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(false)] // Unknown (price=null)
    [InlineData(true)]  // Confirmed (cost reported)
    public async Task A05_ProviderManaged_repeat_requires_single_use_approval_bound_to_fingerprint_revision_expiry_and_reconciliation(
        bool confirmedFirst)
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        ledger.SetOptionalLimits(
            new CloudRequestCeiling(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 0m, 0m, 0m, PerBatch: 0m),
            userMonthly: 0m);
        var store = CreateStore(ledger);
        var snapshot = store.ActivateProfile(profile, PrimarySecret);

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"stamp":"АР-01"}""", cost: confirmedFirst ? 0.015m : null)));
        var dispatcher = new AiRequestDispatcher(store, store.CreateDispatcherTransport(handler));
        var request = SyntheticConsumerRequest(fingerprint: new string('9', 64));

        // 1-й запрос -> 1 POST
        var first = await dispatcher.DispatchAsync(snapshot, request);
        Assert.True(first.IsSuccess);
        Assert.Equal(1, handler.Posts);
        var firstCharge = Assert.Single(ledger.Read().Charges);
        Assert.Equal(confirmedFirst ? CloudChargeState.Confirmed : CloudChargeState.Unknown, firstCharge.State);

        // Смена локального идентификатора при том же теле POST не разрешает повторное списание.
        var alias = await dispatcher.DispatchAsync(snapshot, request with { InputFingerprint = new string('8', 64) });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, alias.Failure);
        Assert.False(alias.TransportInvoked);
        Assert.Equal(1, handler.Posts);

        // Повтор без CloudRepeatApproval -> 0 POST и выдаётся валидный CloudRepeatApproval без цены
        var blocked = await dispatcher.DispatchAsync(snapshot, request);
        Assert.Equal(AiDispatchStatus.ProviderFailure, blocked.Status);
        Assert.Equal(CloudFailure.AutomaticAttemptExists, blocked.Failure);
        Assert.False(blocked.TransportInvoked);
        Assert.Equal(1, handler.Posts);

        var repeat = Assert.IsType<CloudRepeatApproval>(blocked.RepeatApproval);
        Assert.Null(repeat.Maximum);
        Assert.Null(repeat.Available);
        Assert.Equal(snapshot.PolicyRevision, repeat.PolicyRevision);
        Assert.Equal(firstCharge.Id, repeat.PreviousReservationId);
        Assert.Equal(confirmedFirst, repeat.PreviousCostKnown);
        Assert.NotNull(repeat.RequestFingerprint);
        Assert.InRange(repeat.ExpiresAt, _clock.Now, _clock.Now.AddMinutes(5));

        // Смена payload с тем же approval -> 0 POST
        var changedPayload = await dispatcher.DispatchAsync(snapshot,
            request with { UserContent = "Изменённый текст", RepeatApproval = repeat });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, changedPayload.Failure);
        Assert.Equal(1, handler.Posts);

        // Чужая PolicyRevision в approval -> 0 POST
        var wrongRevision = await dispatcher.DispatchAsync(snapshot,
            request with { RepeatApproval = repeat with { PolicyRevision = Guid.NewGuid() } });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, wrongRevision.Failure);
        Assert.Equal(1, handler.Posts);

        // Истечение срока (>5 мин) -> 0 POST и новый свежий CloudRepeatApproval
        _clock.Now = _clock.Now.AddMinutes(6);
        var expired = await dispatcher.DispatchAsync(snapshot, request with { RepeatApproval = repeat });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, expired.Failure);
        Assert.Equal(1, handler.Posts);

        // Валидное прямое подтверждение через RepeatApproval (без callback, без цены, при старых 0-лимитах!) -> ровно 1 дополнительный POST
        var directRepeat = Assert.IsType<CloudRepeatApproval>(expired.RepeatApproval);
        Assert.Null(directRepeat.Maximum);
        Assert.Equal(snapshot.PolicyRevision, directRepeat.PolicyRevision);
        Assert.Equal(firstCharge.Id, directRepeat.PreviousReservationId);

        var approvedDirect = await dispatcher.DispatchAsync(snapshot, request with { RepeatApproval = directRepeat });
        Assert.True(approvedDirect.IsSuccess);
        Assert.Equal(directRepeat.AttemptId, approvedDirect.AttemptId);
        Assert.Equal(2, handler.Posts);

        // Повторное использование того же (не истёкшего!) прямого approval -> 0 POST
        var replayedDirect = await dispatcher.DispatchAsync(snapshot, request with { RepeatApproval = directRepeat });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, replayedDirect.Failure);
        Assert.False(replayedDirect.TransportInvoked);
        Assert.Equal(2, handler.Posts);

        // Валидное однократное подтверждение через callback (без цены, при старых 0-лимитах!) -> ровно 1 дополнительный POST
        var secondCharge = ledger.Read().Charges.Last();
        CloudRepeatApproval? usedApproval = null;
        var approvedRepeat = await dispatcher.DispatchAsync(snapshot, request with
        {
            ConfirmAdditionalCharge = (approval, _) =>
            {
                usedApproval = approval;
                return Task.FromResult(
                    approval.Maximum is null &&
                    approval.PolicyRevision == snapshot.PolicyRevision &&
                    approval.PreviousReservationId == secondCharge.Id);
            }
        });
        Assert.True(approvedRepeat.IsSuccess);
        Assert.NotNull(usedApproval);
        Assert.Equal(3, handler.Posts);

        // Повторное использование того же (не истёкшего!) approval -> 0 POST
        var replayed = await dispatcher.DispatchAsync(snapshot, request with { RepeatApproval = usedApproval });
        Assert.Equal(CloudFailure.AutomaticAttemptExists, replayed.Failure);
        Assert.False(replayed.TransportInvoked);
        Assert.Equal(3, handler.Posts);
    }

    [Fact]
    public async Task A05_CloudRecognition_accepts_direct_repeat_approval_without_callback_and_blocks_replay()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        var store = CreateStore(ledger);
        var snapshot = store.ActivateProfile(profile, PrimarySecret);
        using var source = new TempSourceFile("repeat-manual.pdf", "repeat-manual-bytes");
        string historyDir = Path.Combine(_root, "history-repeat");
        var history = new JsonRecognitionStore(historyDir);

        using var handler = new MockHandler((_, _) => Task.FromResult(ProviderReply(CloudProviderKind.OpenRouter, ValidManualReply, cost: null)));
        using var http = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler, disposeHandler: false);
        var fixture = new FixturePages();
        var cloud = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http)], history);
        var plan = await cloud.PrepareAsync(source.Path, CloudRecognitionMode.DirectVision, default);

        var first = await cloud.ReadAsync(plan.Approve(snapshot, RecognizedKind.Passport, [1], store), default);
        Assert.Equal("П-42", first.Fields.Single(f => f.Field == Requisite.Number).Value);
        Assert.Equal(1, handler.Posts);

        var blocked = await Assert.ThrowsAsync<CloudRequestException>(() =>
            cloud.ReadAsync(plan.Approve(snapshot, RecognizedKind.Passport, [1], store), default));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, blocked.Failure);
        Assert.Equal(false, blocked.Dispatched);
        var repeat = Assert.IsType<CloudRepeatApproval>(blocked.RepeatApproval);
        Assert.Null(repeat.Maximum);
        Assert.Equal(snapshot.PolicyRevision, repeat.PolicyRevision);
        Assert.Equal(1, handler.Posts);

        var repeated = await cloud.ReadAsync(
            plan.Approve(snapshot, RecognizedKind.Passport, [1], store, repeatApproval: repeat), default);
        Assert.Equal(repeat.AttemptId, repeated.Cloud!.Id);
        Assert.Equal("П-42", repeated.Fields.Single(f => f.Field == Requisite.Number).Value);
        Assert.Equal(2, handler.Posts);

        string repeatHistoryPath = Path.Combine(historyDir, $"cloud-{repeat.AttemptId:N}.json");
        string rawBeforeReplay = File.ReadAllText(repeatHistoryPath);
        var savedBeforeReplay = JsonSerializer.Deserialize<CloudOperation>(rawBeforeReplay)!;
        Assert.Equal(repeat.AttemptId, savedBeforeReplay.Id);
        Assert.False(savedBeforeReplay.Pending);
        Assert.Null(savedBeforeReplay.Failure);
        Assert.Equal(true, savedBeforeReplay.Dispatched);
        Assert.Equal(true, savedBeforeReplay.ModelJsonParsed);
        Assert.Equal(200, savedBeforeReplay.Response?.HttpStatus);

        var replayed = await Assert.ThrowsAsync<CloudRequestException>(() =>
            cloud.ReadAsync(plan.Approve(snapshot, RecognizedKind.Passport, [1], store, repeatApproval: repeat), default));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, replayed.Failure);
        Assert.Equal(false, replayed.Dispatched);
        Assert.Equal(2, handler.Posts);

        // Повтор использованного допуска не перезаписывает успешную запись в JsonRecognitionStore
        Assert.Equal(rawBeforeReplay, File.ReadAllText(repeatHistoryPath));
        Assert.False(history.TryRecordPending(savedBeforeReplay with { Pending = true }, allowReuseBlocked: true));
        Assert.Equal(rawBeforeReplay, File.ReadAllText(repeatHistoryPath));
        var savedAfterReplay = JsonSerializer.Deserialize<CloudOperation>(File.ReadAllText(repeatHistoryPath))!;
        Assert.False(savedAfterReplay.Pending);
        Assert.Null(savedAfterReplay.Failure);
        Assert.Equal(true, savedAfterReplay.Dispatched);
        Assert.Equal(200, savedAfterReplay.Response?.HttpStatus);
        Assert.All(Directory.GetFiles(historyDir), path => Assert.StartsWith("cloud-", Path.GetFileName(path)));
    }

    [Fact]
    public async Task A05_Reconciliation_between_reserve_and_send_invalidates_provider_managed_repeat_approval()
    {
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var ledger = new CloudBudgetLedger(AiDir, _clock);
        var store = CreateStore(ledger);
        var snapshot = store.ActivateProfile(profile, PrimarySecret);

        using var handler = new MockHandler((_, _) => Task.FromResult(OpenAiReply("""{"ok":true}""", cost: null)));
        using var http = store.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler, disposeHandler: false);
        var provider = new OpenRouterVisionProvider(http);

        var req = new CloudRequest(CloudRecognitionMode.DirectVision, RecognizedKind.Passport,
            [new(1, [0xff, 0xd8, 0xff], null)], StillApproved: () => true, PolicyRevision: snapshot.PolicyRevision);
        await provider.ExtractAsync(profile, req, default);
        var previous = Assert.Single(ledger.Read().Charges);
        Assert.Equal(CloudChargeState.Unknown, previous.State);

        int checks = 0;
        var repeatReq = req with
        {
            AttemptId = Guid.NewGuid(),
            StillApproved = () =>
            {
                if (++checks == 2) ledger.Reconcile(previous.Id, 0.42m);
                return true;
            },
            ConfirmAdditionalCharge = (approval, _) => Task.FromResult(approval.Maximum is null && !approval.PreviousCostKnown)
        };

        var error = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(profile, repeatReq, default));
        Assert.Equal(CloudFailure.PriceChanged, error.Failure);
        Assert.Equal(false, error.Dispatched);
        Assert.Equal(1, handler.Posts);
        var charges = ledger.Read().Charges;
        Assert.Equal(CloudChargeState.Confirmed, charges[0].State);
        Assert.Equal(0.42m, charges[0].Actual);
        Assert.Equal(CloudChargeState.NotSent, charges[1].State);
    }

    [Fact]
    public void A01_Windows_Dpapi_protector_roundtrips_and_binds_entropy()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new AiProfileStore(AiDir, new CloudBudgetLedger(AiDir, _clock), _clock);
        var profile = MakeProfile(CloudProviderKind.OpenRouter);
        var snapshot = store.ActivateProfile(profile, PrimarySecret);
        Assert.True(snapshot.CanUseApi);
        Assert.Equal(PrimarySecret, store.Read(profile));
        Assert.DoesNotContain(PrimarySecret, File.ReadAllText(store.ProfilesPath));
    }

    private static AiStructuredRequest SyntheticConsumerRequest(
        AiPurpose purpose = AiPurpose.DesignDocumentAnalysis,
        string? fingerprint = null) =>
        new(
            purpose,
            TaskKind: "rd-title-block/v1",
            InputFingerprint: fingerprint ?? new string('A', 64),
            PromptVersion: "v1",
            SystemInstruction: "Верни JSON со штампом чертежа.",
            UserContent: $"Синтетический фрагмент штампа КЖ-01. Образец {fingerprint ?? "A"}.",
            OutputSchemaName: "rd_stamp",
            OutputJsonSchema: """{"type":"object","properties":{"stamp":{"type":"string"}}}""");

    private void WriteLegacyProfilesFile(
        CloudSettings settings,
        IReadOnlyDictionary<Guid, string> rawKeys,
        Guid? automaticProfile,
        string? automaticTerms,
        CloudProcessingMode mode,
        Guid policyRevision)
    {
        Directory.CreateDirectory(AiDir);
        var encryptedKeys = new Dictionary<Guid, byte[]>();
        foreach (var profile in settings.Profiles ?? [])
        {
            if (rawKeys.TryGetValue(profile.Id, out var raw))
            {
                byte[] entropy = SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"DocSet AI\n{profile.Id:N}\n{profile.Provider}\n{CloudEndpoints.Validate(profile)}"));
                encryptedKeys[profile.Id] = _protector.Protect(Encoding.UTF8.GetBytes(raw), entropy);
            }
        }
        var legacyPayload = new
        {
            Settings = settings,
            Keys = encryptedKeys,
            AutomaticProfile = automaticProfile,
            AutomaticTerms = automaticTerms,
            CaptureNextResponse = false,
            Mode = mode,
            PolicyRevision = policyRevision
        };
        File.WriteAllText(Path.Combine(AiDir, "profiles.json"), JsonSerializer.Serialize(legacyPayload));
    }

    private static void VerifyAuthHeader(HttpRequestMessage request, CloudProviderKind kind, string secret)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("", request.RequestUri!.Query);
        if (kind == CloudProviderKind.Gemini)
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal(secret, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
        }
        else
        {
            Assert.Equal(secret, request.Headers.Authorization?.Parameter);
            Assert.False(request.Headers.Contains("x-goog-api-key"));
        }
    }

    private static HttpResponseMessage ProviderReply(CloudProviderKind kind, string jsonContent, decimal? cost) =>
        kind == CloudProviderKind.Gemini ? GeminiReply(jsonContent) : OpenAiReply(jsonContent, cost);

    private static HttpResponseMessage OpenAiReply(string jsonContent, decimal? cost)
    {
        object usage = cost is { } usd
            ? new { prompt_tokens = 120, completion_tokens = 45, total_tokens = 165, cost = usd }
            : new { prompt_tokens = 120, completion_tokens = 45, total_tokens = 165 };
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                id = "gen-synthetic-01",
                provider = "Google",
                choices = new[] { new { finish_reason = "stop", message = new { content = jsonContent } } },
                usage
            })
        };
    }

    private static HttpResponseMessage GeminiReply(string jsonContent) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new
        {
            candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = jsonContent } } } } },
            usageMetadata = new { promptTokenCount = 120, candidatesTokenCount = 40, thoughtsTokenCount = 5, totalTokenCount = 165 }
        })
    };

    private static AttachedMaterialDocument CreateAttachment(DocumentPageSelection plan)
    {
        var doc = new MaterialDocument { Id = Guid.NewGuid(), FileHash = plan.Source.Sha256 };
        return new(doc, doc.Snapshot(), Guid.NewGuid(), Path.GetTempPath(), plan.Source.Path, Guid.NewGuid(), false, Guid.NewGuid());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class MockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        private int _posts;
        public int Posts => Volatile.Read(ref _posts);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post) Interlocked.Increment(ref _posts);
            return handler(request, cancellationToken);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AesGcmTestProtector : ISecretProtector
    {
        private readonly byte[] _key = SHA256.HashData(Encoding.UTF8.GetBytes("DocSet-Test-Key-Material"));

        public byte[] Protect(byte[] plaintext, byte[] entropy)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];
            using var aes = new AesGcm(_key, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, entropy);
            byte[] result = new byte[12 + 16 + ciphertext.Length];
            Buffer.BlockCopy(nonce, 0, result, 0, 12);
            Buffer.BlockCopy(tag, 0, result, 12, 16);
            Buffer.BlockCopy(ciphertext, 0, result, 28, ciphertext.Length);
            return result;
        }

        public byte[] Unprotect(byte[] ciphertext, byte[] entropy)
        {
            if (ciphertext.Length < 28) throw new CryptographicException("Invalid ciphertext.");
            byte[] plaintext = new byte[ciphertext.Length - 28];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(ciphertext.AsSpan(0, 12), ciphertext.AsSpan(28), ciphertext.AsSpan(12, 16), plaintext, entropy);
            return plaintext;
        }
    }

    private sealed class TempSourceFile : IDisposable
    {
        public string Path { get; }

        public TempSourceFile(string name, string content)
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "docset-ai-src-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Path = System.IO.Path.Combine(dir, name);
            File.WriteAllText(Path, content);
        }

        public void Dispose()
        {
            string? dir = System.IO.Path.GetDirectoryName(Path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class FixturePages : IPdfTextExtractor, IImageOcr, IPageImages
    {
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken)
        {
            if (pdf.CanSeek) pdf.Position = 0;
            byte[] hash = SHA256.HashData(pdf);
            if (pdf.CanSeek) pdf.Position = 0;
            return
            [
                new(1, RecognitionProvider.LocalPdfText,
                [
                    new("Паспорт изделия"),
                    new("Паспорт № П-42"),
                    new("Дата оформления: март 2026"),
                    new("Примечание " + HashLetters(hash))
                ])
            ];
        }

        public async Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken)
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return new FixturePageDocument(SHA256.HashData(bytes));
        }

        public ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new RecognizedPage(page, RecognitionProvider.LocalOcr, [], Unreadable: true));

        private static string HashLetters(byte[] hash)
        {
            char[] chars = new char[16];
            for (int i = 0; i < 8; i++)
            {
                chars[i * 2] = (char)('a' + (hash[i] >> 4));
                chars[i * 2 + 1] = (char)('a' + (hash[i] & 0x0f));
            }
            return new string(chars);
        }

        private sealed class FixturePageDocument(byte[] fileHash) : IPageImageDocument
        {
            public int Count => 1;

            public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) =>
                Task.FromResult(new PageImage([0xff, 0xd8, 0xff, (byte)page, .. fileHash], 70, 70));

            public void Dispose() { }
        }
    }
}
