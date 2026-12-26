using System.IO;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.Recognition;

/// <summary>
/// Совместимый фасад Desktop над единым <see cref="AiProfileStore"/>.
/// Общая политика, активный профиль, ключи DPAPI и история. Строгий транспорт выделен для CLI.
/// </summary>
internal sealed class CloudProfileStore : ICloudKeys, IAutomaticResponseCapture
{
    private readonly AiProfileStore _ai;
    private IAiRequestDispatcher? _dispatcher;
    private readonly CloudBudgetLedger? _budget;

    public CloudProfileStore(string? directory = null, CloudBudgetLedger? budget = null, AiProfileStore? store = null,
        IAiRequestDispatcher? dispatcher = null)
    {
        if (store is not null)
        {
            _ai = store;
        }
        else if (directory is null && budget is null &&
                 System.Windows.Application.Current is App { AiStore: { } shared })
        {
            _ai = shared;
        }
        else
        {
            _ai = new AiProfileStore(directory, budget);
        }
        _budget = budget;
        _dispatcher = dispatcher;
    }

    public AiProfileStore Ai => _ai;
    public IAiAccess Access => _ai;
    public AiAccessSnapshot Snapshot => _ai.GetSnapshot();
    public AiPolicyState ReadState() => _ai.ReadState();

    public IAiRequestDispatcher Dispatcher
    {
        get
        {
            if (_dispatcher is not null) return _dispatcher;
            if (System.Windows.Application.Current is App app && ReferenceEquals(app.AiStore, _ai))
                return _dispatcher = app.AiDispatcher;
            return _dispatcher = new AiRequestDispatcher(_ai, _ai.CreateDispatcherTransport());
        }
    }

    public string TestingDirectory => _ai.TestingDirectory;
    public string TestingHistoryDirectory => _ai.TestingHistoryDirectory;
    public CloudBudgetLedger Budget => _budget ?? _ai.Budget;
    public bool CaptureNextResponse => ReadState().CaptureNextResponse;

    public CloudSettings ReadSettings() => ReadState().Settings;

    public CloudProcessingMode ProcessingMode =>
        Snapshot.Allows(AiPurpose.MaterialRecognition) ? CloudProcessingMode.Controlled : CloudProcessingMode.LocalOnly;

    public Guid? AutomaticConsentId
    {
        get
        {
            var snapshot = Snapshot;
            return snapshot.Allows(AiPurpose.MaterialRecognition) ? snapshot.PolicyRevision : null;
        }
    }

    public void SetProcessingMode(CloudProcessingMode mode) => ConfigureProcessing(mode, null, false);

    public void ConfigureProcessing(CloudProcessingMode mode, CloudProfile? automaticProfile, bool captureNextResponse)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode is CloudProcessingMode.LocalOnly or CloudProcessingMode.Strict)
        {
            _ai.SetLocalOnly();
            return;
        }
        var state = _ai.ReadState();
        Guid? id = automaticProfile?.Id ?? state.ActiveProfileId;
        var profile = state.Settings.Profiles?.SingleOrDefault(item => item.Id == id && item.Enabled);
        if (profile is null || !_ai.HasKey(profile.Id) ||
            automaticProfile is not null && !RepresentationMatches(profile, automaticProfile))
            throw new CloudRequestException(CloudFailure.ConsentRevoked);
        _ai.ActivateProfile(profile, expectedPolicyRevision: state.Snapshot.PolicyRevision);
        if (captureNextResponse) _ai.SetCaptureNextResponse(true);
    }

    public AiAccessSnapshot Activate(CloudProfile profile, string? apiKey = null, Guid? expectedPolicyRevision = null) =>
        _ai.ActivateProfile(profile, apiKey, expectedPolicyRevision);

    public AiAccessSnapshot Activate(Guid profileId, Guid? expectedPolicyRevision = null)
    {
        var state = _ai.ReadState();
        var profile = state.Settings.Profiles?.SingleOrDefault(item => item.Id == profileId)
            ?? throw new CloudRequestException(CloudFailure.Configuration);
        return _ai.ActivateProfile(profile, expectedPolicyRevision: expectedPolicyRevision ?? state.Snapshot.PolicyRevision);
    }

    public AiAccessSnapshot SetLocalOnly(Guid? expectedPolicyRevision = null) =>
        _ai.SetLocalOnly(expectedPolicyRevision);

    public void DeleteKey(Guid profileId, Guid? expectedPolicyRevision = null) =>
        _ai.DeleteKey(profileId, expectedPolicyRevision);

    public CloudVisionHttp CreateTransport(bool capture = false) =>
        CreateTransport(_ai.GetSnapshot(), AiPurpose.MaterialRecognition, capture);

    public CloudVisionHttp CreateTransport(AiAccessSnapshot snapshot, AiPurpose purpose, bool capture = false)
    {
        if (System.Windows.Application.Current is App { RecognitionTransportFactory: { } factory })
            return factory(this, capture);
        return _ai.CreateProviderManagedTransport(snapshot, purpose, capture);
    }

    public CloudVisionHttp CreateTransport(AiAccessSnapshot snapshot, bool capture = false) =>
        CreateTransport(snapshot, AiPurpose.MaterialRecognition, capture);

    public CloudVisionHttp CreateStrictTransport(bool capture = false) =>
        CreateStrictTransport(_ai.GetSnapshot(), capture);

    public CloudVisionHttp CreateStrictTransport(AiAccessSnapshot snapshot, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new CloudVisionHttp(
            this,
            Budget,
            (profile, _) => AuthorizeDispatch(snapshot, profile),
            capture: capture ? this : null,
            mode: CloudProcessingMode.Strict,
            consentIsCurrent: (profile, _) => IsCurrentProfile(snapshot, profile));
    }

    private IDisposable? AuthorizeDispatch(AiAccessSnapshot snapshot, CloudProfile profile)
    {
        FileStream gate;
        try { gate = RecognitionStorageLock.Acquire(_ai.ProfilesPath + ".lock"); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { return null; }
        try
        {
            if (IsCurrentProfile(snapshot, profile)) return gate;
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { }
        gate.Dispose();
        return null;
    }

    internal (CloudProcessingMode Mode, Func<CloudProfile, bool, IDisposable?> Authorize,
        Func<CloudProfile, bool, bool> IsCurrent) DispatchPolicy()
    {
        var expected = _ai.GetSnapshot();
        return (expected.Allows(AiPurpose.MaterialRecognition) ? CloudProcessingMode.Controlled : CloudProcessingMode.LocalOnly,
            (profile, _) => AuthorizeDispatch(expected, profile),
            (profile, _) => IsCurrentProfile(expected, profile));
    }

    public Func<bool> TrackConsent(CloudProfile profile, bool automatic)
    {
        var expected = _ai.GetSnapshot();
        return () => IsCurrentProfile(expected, profile);
    }

    public bool HasKey(Guid id) => _ai.HasKey(id);

    public int RetentionDays
    {
        get => _ai.RetentionDays;
        set => _ai.RetentionDays = value;
    }

    public IReadOnlyList<string> ReadKnownSecrets() => _ai.ReadKnownSecrets();
    public void RemoveExpiredDetails() => _ai.RemoveExpiredDetails();
    public long DiagnosticBytes() => DiagnosticFiles().Sum(path => new FileInfo(path).Length);

    private IEnumerable<string> DiagnosticFiles()
    {
        string diagnosticDirectory = Path.Combine(_ai.DirectoryPath, "automatic-diagnostics");
        if (!Directory.Exists(diagnosticDirectory)) yield break;
        foreach (string path in Directory.EnumerateFiles(diagnosticDirectory, "response-*.dpapi*"))
        {
            string name = Path.GetFileName(path);
            if (name.Length is 47 or 51 && Guid.TryParseExact(name.AsSpan(9, 32), "N", out _) &&
                name[41..] is ".dpapi" or ".dpapi.tmp")
                yield return path;
        }
    }

    public CloudBudgetQuote? Estimate(CloudProfile profile, int? pages = null, bool automatic = false)
    {
        EnsureModelHasNoSecret(profile);
        var snapshot = _ai.GetSnapshot();
        if (IsCurrentProfile(snapshot, profile))
            return Budget.Quote(profile, pages, automatic, admission: CloudAdmissionStrategy.ProviderManaged);
        return Budget.Quote(profile, pages, automatic, CloudProcessingMode.LocalOnly);
    }

    public static string DescribeEstimate(CloudBudgetQuote? quote, int requests = 1)
    {
        if (quote is null) return "Стоимость неизвестна.";
        if (!quote.CanDispatch && quote.Failure is { } failure) return new CloudRequestException(failure).Message;
        if (quote.Approval is null && quote.Available is null && quote.PerOperation is null)
            return "Стоимость и ограничения расходов задаёт провайдер ключа.";
        string amount = quote.Cost.LocalReserve is { } reserve
            ? $"Локальный резерв для {requests} запр. — {reserve * requests:G} {quote.Cost.Currency}."
            : "Денежный резерв не рассчитан.";
        return $"{quote.Cost.Describe()} {amount} Доступно: {Money(quote.Available, quote.Cost.Currency)}. " +
            $"Лимит операции: {Money(quote.PerOperation, quote.Cost.Currency)}, партии: {Money(quote.PerBatch, quote.Cost.Currency)}.";
    }

    private static string Money(decimal? amount, string? currency) =>
        amount is { } known ? $"{known:G} {currency}" : "не установлен";

    public static string DescribeRepeat(CloudRepeatApproval repeat) =>
        (repeat.LegacyUnmapped ? "В журнале есть прежняя отправка для этой модели. Исходный документ в той записи неизвестен. " :
            "Предыдущая отправка по этой операции уже учтена. ") +
        (repeat.PreviousCostKnown ? $"Предыдущее списание {repeat.PreviousHeld:G} {repeat.PreviousCurrency}. " :
            "Стоимость предыдущей попытки не сообщена. ") +
        "Новая отправка может привести к дополнительному списанию. Отправить повторно?";

    public void EnsureNoSecrets(CloudRequestCeiling ceiling)
    {
        if (ceiling.Tariff is { } tariff)
            EnsureNoSecrets(new[] { tariff.Source, tariff.Version }.Concat(tariff.Rates.Select(rate => rate.Component ?? "")));
    }

    private void EnsureNoSecrets(IEnumerable<string> values, IEnumerable<string>? additionalSecrets = null)
    {
        var secrets = ReadKnownSecrets().Concat(additionalSecrets ?? []).Where(secret => secret.Length > 0).ToArray();
        if (values.Any(value => secrets.Any(secret => value.Contains(secret, StringComparison.Ordinal)) ||
                value.Contains("sk-or-v1-", StringComparison.OrdinalIgnoreCase)))
            throw new CloudRequestException(CloudFailure.Configuration);
    }

    public void EnsureModelHasNoSecret(CloudProfile profile) =>
        EnsureNoSecrets(new[] { profile.Model, profile.Name, profile.Endpoint });

    public CloudProfile? ReadAutomaticProfile()
    {
        var state = _ai.ReadState();
        var snapshot = state.Snapshot;
        if (!snapshot.Allows(AiPurpose.MaterialRecognition) || snapshot.ProfileId is not { } id) return null;
        return state.Settings.Profiles?.SingleOrDefault(profile => profile.Id == id && profile.Enabled &&
            _ai.HasKey(id));
    }

    public CloudProfile? AutomaticProfileCandidate()
    {
        var state = _ai.ReadState();
        var candidates = (state.Settings.Profiles ?? []).Where(profile => profile.Enabled && _ai.HasKey(profile.Id)).ToArray();
        Guid? selected = state.ActiveProfileId ?? state.Settings.Primary;
        return candidates.OrderByDescending(profile => profile.Id == selected).FirstOrDefault();
    }

    public void SetAutomaticRecognition(Guid? profileId, bool? captureNextResponse = null, CloudProfile? expectedProfile = null,
        CloudProcessingMode? expectedMode = null)
    {
        if (profileId is null)
        {
            _ai.SetLocalOnly();
            return;
        }
        var state = _ai.ReadState();
        var snapshot = state.Snapshot;
        if (expectedMode is { } mode && mode != ProcessingMode)
            throw new CloudRequestException(CloudFailure.ConsentRevoked);
        var profile = (state.Settings.Profiles ?? []).SingleOrDefault(item => item.Id == profileId)
            ?? throw new CloudRequestException(CloudFailure.ConsentRevoked);
        if (!profile.Enabled || !_ai.HasKey(profile.Id))
            throw new CloudRequestException(CloudFailure.ConsentRevoked);
        if (expectedProfile is not null && !RepresentationMatches(profile, expectedProfile))
            throw new CloudRequestException(CloudFailure.ConsentRevoked);
        if (!snapshot.Allows(AiPurpose.MaterialRecognition) || snapshot.ProfileId != profileId)
            _ai.ActivateProfile(profile, expectedPolicyRevision: snapshot.PolicyRevision);
        if (captureNextResponse is { } capture) _ai.SetCaptureNextResponse(capture);
    }

    public bool SaveIfEnabled(Guid attemptId, string content) => _ai.SaveIfEnabled(attemptId, content);
    public string? ReadDiagnosticResponse(Guid attemptId) => _ai.ReadDiagnosticResponse(attemptId);
    public void ClearDiagnosticResponses() => _ai.ClearDiagnosticResponses();

    public string? Read(CloudProfile profile) => _ai.Read(profile);

    public AiAccessSnapshot SavePolicy(
        AiAccessMode mode,
        Guid? activeProfileId,
        CloudSettings settings,
        IReadOnlyDictionary<Guid, string?>? keyChanges = null,
        Guid? expectedPolicyRevision = null) =>
        _ai.SavePolicy(mode, activeProfileId,
            settings.Reserve == activeProfileId ? settings with { Reserve = null } : settings,
            keyChanges, expectedPolicyRevision);

    public AiAccessSnapshot SavePolicy(
        CloudSettings settings,
        IReadOnlyDictionary<Guid, string?>? keyChanges = null,
        Guid? expectedPolicyRevision = null,
        Guid? activateProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var state = _ai.ReadState();
        if (expectedPolicyRevision is { } expected && state.Snapshot.PolicyRevision != expected)
            throw new InvalidOperationException("Настройки ИИ изменились. Обновите форму и повторите сохранение.");
        expectedPolicyRevision ??= state.Snapshot.PolicyRevision;
        var changes = keyChanges ?? new Dictionary<Guid, string?>();
        if (activateProfileId is { } activate)
            return SavePolicy(AiAccessMode.UseApi, activate,
                settings with { UseOwnApi = true, Primary = activate }, changes, expectedPolicyRevision);
        var snapshot = state.Snapshot;
        var profiles = (settings.Profiles ?? []).ToArray();
        var oldProfiles = (state.Settings.Profiles ?? []).ToDictionary(profile => profile.Id);
        Guid? active = state.ActiveProfileId;
        bool useApi = snapshot.Mode == AiAccessMode.UseApi && settings.UseOwnApi && active is { } activeId &&
            profiles.SingleOrDefault(profile => profile.Id == activeId) is { Enabled: true } activeProfile &&
            CanKeepActiveKey(activeProfile, oldProfiles, changes);
        if (!useApi)
        {
            Guid? preselected = settings.Primary ?? profiles.FirstOrDefault(item => item.Id == active)?.Id;
            return SavePolicy(AiAccessMode.LocalOnly, preselected, settings, changes, expectedPolicyRevision);
        }
        return SavePolicy(AiAccessMode.UseApi, active, settings, changes, expectedPolicyRevision);
    }

    public void Save(CloudSettings settings, IReadOnlyDictionary<Guid, string?> keyChanges) =>
        _ = SavePolicy(settings, keyChanges);

    private bool CanKeepActiveKey(CloudProfile activeProfile, Dictionary<Guid, CloudProfile> oldProfiles,
        IReadOnlyDictionary<Guid, string?> keyChanges)
    {
        if (keyChanges.TryGetValue(activeProfile.Id, out var replacement))
            return replacement is not null;
        return oldProfiles.TryGetValue(activeProfile.Id, out var previous) &&
            SameDestination(previous, activeProfile) && _ai.HasKey(activeProfile.Id);
    }

    private static bool SameDestination(CloudProfile left, CloudProfile right) =>
        left.Provider == right.Provider && CloudEndpoints.Validate(left) == CloudEndpoints.Validate(right);

    private static bool RepresentationMatches(CloudProfile stored, CloudProfile expected) =>
        stored with { Name = "", CheckedAt = null, CheckStatus = null } ==
        expected with { Name = "", CheckedAt = null, CheckStatus = null };

    private bool IsCurrentProfile(AiAccessSnapshot snapshot, CloudProfile profile)
    {
        if (!snapshot.Allows(AiPurpose.MaterialRecognition) || snapshot.ProfileId != profile.Id || !profile.Enabled)
            return false;
        if (snapshot.Route is not { } route) return false;
        if (profile.Provider != route.Provider ||
            !string.Equals(CloudEndpoints.Validate(profile).AbsoluteUri.TrimEnd('/'), route.NormalizedEndpoint.TrimEnd('/'), StringComparison.Ordinal))
            return false;
        if (profile.MaxPages > route.MaxPages || profile.MaxRequestMiB > route.MaxRequestMiB ||
            profile.MaxOutputTokens > route.MaxOutputTokens)
            return false;
        if (profile.Model != route.Model || profile.Output != route.OutputFormat ||
            profile.TokenParameter != route.TokenParameter || profile.EnableThinking != route.EnableThinking)
            return false;
        return _ai.IsCurrent(snapshot, AiPurpose.MaterialRecognition) && _ai.HasKey(profile.Id);
    }
}
