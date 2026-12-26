using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.AI;
using DocSet.Application.Recognition;

namespace DocSet.Infrastructure.Recognition;

public sealed record AiPolicyState(
    AiAccessSnapshot Snapshot,
    CloudSettings Settings,
    Guid? ActiveProfileId,
    bool HasLegacyBackup,
    bool MigrationConfirmationRequired,
    string? MigrationNotice,
    bool CaptureNextResponse,
    int RetentionDays);

/// <summary>
/// Единое хранилище политики доступа к ИИ, активного профиля и защищённых ключей (DPAPI).
/// Совместимо с форматом <c>profiles.json</c> и выполняет безопасную идемпотентную миграцию без расширения прав.
/// </summary>
public sealed class AiProfileStore : IAiAccess, ICloudKeys, IAutomaticResponseCapture
{
    private const int CurrentPolicyVersion = 2;
    private const string LegacyAutomaticTerms = "foundation-f3-profile-text-and-images-v1";
    private const string AutoMigrationNotice =
        "Общий доступ к API перенесён из прежнего контролируемого профиля. Активный профиль действует для всех функций ИИ; лимиты задаются у провайдера.";
    private static readonly TimeSpan DiagnosticRetention = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions StrictJson = new() { AllowDuplicateProperties = false };

    private sealed record ProfileFile(
        CloudSettings Settings,
        Dictionary<Guid, byte[]> Keys,
        Guid? AutomaticProfile = null,
        string? AutomaticTerms = null,
        bool CaptureNextResponse = false,
        CloudProcessingMode Mode = CloudProcessingMode.LocalOnly,
        Guid PolicyRevision = default,
        int PolicyVersion = 0,
        AiAccessMode AccessMode = AiAccessMode.LocalOnly,
        Guid? ActiveProfileId = null,
        AiPurpose[]? AllowedPurposes = null,
        bool MigrationConfirmationRequired = false,
        string? MigrationNotice = null,
        AiAccessUnavailableReason? StoredUnavailableReason = null);

    private readonly string _directory;
    private readonly string _path;
    private readonly string _legacyBackupPath;
    private readonly CloudBudgetLedger? _budget;
    private readonly ISecretProtector _protector;
    private readonly TimeProvider _clock;

    public AiProfileStore(string? directory = null, CloudBudgetLedger? budget = null, TimeProvider? clock = null)
        : this(directory, budget, DpapiSecretProtector.Instance, clock)
    {
    }

    internal AiProfileStore(string? directory, CloudBudgetLedger? budget, ISecretProtector protector, TimeProvider? clock = null)
    {
        _directory = directory is { Length: > 0 } explicitDir ? Path.GetFullPath(explicitDir) : DefaultDirectory;
        _path = Path.Combine(_directory, "profiles.json");
        _legacyBackupPath = Path.Combine(_directory, "profiles.legacy-v1.bak.json");
        _budget = budget;
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _clock = clock ?? TimeProvider.System;
    }

    private static string DefaultDirectory =>
        Environment.GetEnvironmentVariable("DOCSET_AI_PROFILE_DIR") is { Length: > 0 } directory
            ? Path.GetFullPath(directory)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet", "AI");

    public string DirectoryPath => _directory;
    public string ProfilesPath => _path;
    public string LegacyBackupPath => _legacyBackupPath;
    public string TestingDirectory => Path.Combine(_directory, "testing");
    public string TestingHistoryDirectory => Path.Combine(TestingDirectory, "history");
    public CloudBudgetLedger Budget => _budget ?? new(_directory, _clock);
    private string DiagnosticDirectory => Path.Combine(_directory, "automatic-diagnostics");
    private string RetentionPath => Path.Combine(_directory, "retention-days.txt");

    public int RetentionDays
    {
        get => File.Exists(RetentionPath) && int.TryParse(File.ReadAllText(RetentionPath), out int days) && days is >= 1 and <= 365
            ? days : 30;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 365);
            Directory.CreateDirectory(_directory);
            File.WriteAllText(RetentionPath, value.ToString(CultureInfo.InvariantCulture));
        }
    }

    public AiAccessSnapshot GetSnapshot() => ReadState().Snapshot;

    public AiPolicyState ReadState()
    {
        var loaded = TryLoadOrMigrate();
        if (loaded.ErrorReason is { } errorReason)
        {
            return new AiPolicyState(
                AiAccessSnapshot.Unavailable(errorReason),
                new CloudSettings(),
                ActiveProfileId: null,
                HasLegacyBackup: File.Exists(_legacyBackupPath),
                MigrationConfirmationRequired: false,
                MigrationNotice: null,
                CaptureNextResponse: false,
                RetentionDays: RetentionDays);
        }

        var file = loaded.File!;
        var snapshot = BuildSnapshot(file);
        return new AiPolicyState(
            snapshot,
            file.Settings,
            file.ActiveProfileId ?? file.Settings.Primary,
            HasLegacyBackup: File.Exists(_legacyBackupPath),
            MigrationConfirmationRequired: file.MigrationConfirmationRequired,
            MigrationNotice: file.MigrationNotice,
            CaptureNextResponse: file.CaptureNextResponse,
            RetentionDays: RetentionDays);
    }

    public bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.Allows(purpose)) return false;
        var current = GetSnapshot();
        return current.Allows(purpose) && current.MatchesRevision(snapshot);
    }

    internal bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose, CloudProfile profile)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);
        if (!IsCurrent(snapshot, purpose)) return false;
        if (profile.Id != snapshot.ProfileId || snapshot.Route is null || !profile.Enabled) return false;
        if (!TryValidateEndpoint(profile, out var endpoint)) return false;
        if (profile.Provider != snapshot.Route.Provider ||
            !string.Equals(endpoint.AbsoluteUri, snapshot.Route.NormalizedEndpoint, StringComparison.Ordinal))
            return false;
        if (profile.MaxPages > snapshot.Route.MaxPages ||
            profile.MaxRequestMiB > snapshot.Route.MaxRequestMiB ||
            profile.MaxOutputTokens > snapshot.Route.MaxOutputTokens)
            return false;
        if (purpose != AiPurpose.ModelComparison &&
            (profile.Model != snapshot.Route.Model ||
             profile.Output != snapshot.Route.OutputFormat ||
             profile.TokenParameter != snapshot.Route.TokenParameter ||
             profile.EnableThinking != snapshot.Route.EnableThinking))
            return false;
        return HasKey(profile.Id);
    }

    public bool HasKey(Guid profileId)
    {
        if (profileId == Guid.Empty) return false;
        var loaded = TryLoadOrMigrate();
        return loaded.File is { } file &&
            file.Keys.TryGetValue(profileId, out var bytes) &&
            bytes is { Length: > 0 };
    }

    public AiAccessSnapshot ActivateProfile(CloudProfile profile, string? apiKey = null,
        Guid? expectedPolicyRevision = null, IReadOnlyList<AiPurpose>? allowedPurposes = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var state = ReadState();
        var profiles = (state.Settings.Profiles ?? []).Where(item => item.Id != profile.Id).Append(profile with { Enabled = true }).ToArray();
        var updatedSettings = state.Settings with { UseOwnApi = true, Primary = profile.Id, Profiles = profiles };
        IReadOnlyDictionary<Guid, string?>? keyChanges = apiKey is null
            ? null
            : new Dictionary<Guid, string?> { [profile.Id] = apiKey };
        return SavePolicy(AiAccessMode.UseApi, profile.Id, updatedSettings, keyChanges, expectedPolicyRevision, allowedPurposes);
    }

    public AiAccessSnapshot SetLocalOnly(Guid? expectedPolicyRevision = null)
    {
        var state = ReadState();
        return SavePolicy(
            AiAccessMode.LocalOnly,
            state.ActiveProfileId,
            state.Settings with { UseOwnApi = false, Primary = state.ActiveProfileId },
            keyChanges: null,
            expectedPolicyRevision: expectedPolicyRevision);
    }

    public void DeleteKey(Guid profileId, Guid? expectedPolicyRevision = null)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("Идентификатор профиля обязателен.", nameof(profileId));
        var state = ReadState();
        var nextMode = state.Snapshot.Mode == AiAccessMode.UseApi && state.ActiveProfileId == profileId
            ? AiAccessMode.LocalOnly
            : state.Snapshot.Mode;
        SavePolicy(
            nextMode,
            state.ActiveProfileId,
            state.Settings with { UseOwnApi = nextMode == AiAccessMode.UseApi },
            new Dictionary<Guid, string?> { [profileId] = null },
            expectedPolicyRevision);
    }

    public AiAccessSnapshot SavePolicy(
        AiAccessMode mode,
        Guid? activeProfileId,
        CloudSettings settings,
        IReadOnlyDictionary<Guid, string?>? keyChanges = null,
        Guid? expectedPolicyRevision = null,
        IReadOnlyList<AiPurpose>? allowedPurposes = null)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        ArgumentNullException.ThrowIfNull(settings);

        AiPurpose[]? explicitPurposes = allowedPurposes is null
            ? null
            : allowedPurposes.Distinct().Select(purpose =>
            {
                if (!Enum.IsDefined(purpose))
                    throw new ArgumentOutOfRangeException(nameof(allowedPurposes), $"Неизвестное назначение ИИ: {purpose}.");
                return purpose;
            }).ToArray();

        using var gate = LockProfiles();
        var current = ReadOrMigrateLockedForWrite();
        if (expectedPolicyRevision is { } expected && current.PolicyRevision != expected)
            throw new InvalidOperationException("Настройки ИИ изменились. Обновите форму и повторите сохранение.");
        AiPurpose[]? normalizedPurposes = explicitPurposes ?? current.AllowedPurposes;

        var profiles = (settings.Profiles ?? []).ToArray();
        if (profiles.Any(p => p is null) || profiles.Select(p => p.Id).Distinct().Count() != profiles.Length)
            throw new CloudRequestException(CloudFailure.Configuration);

        var oldProfiles = (current.Settings.Profiles ?? []).ToDictionary(p => p.Id);
        var changes = keyChanges ?? new Dictionary<Guid, string?>();

        EnsureNoSecrets(
            current,
            profiles.SelectMany(p => new[] { p.Model, p.Name, p.Endpoint, p.CheckStatus ?? "" }),
            changes.Values.OfType<string>());

        var newKeys = new Dictionary<Guid, byte[]>();
        var deletedKeyIds = new HashSet<Guid>();
        var newProfileIds = profiles.Select(p => p.Id).ToHashSet();

        foreach (var oldId in oldProfiles.Keys)
        {
            if (!newProfileIds.Contains(oldId))
                deletedKeyIds.Add(oldId);
        }

        foreach (var profile in profiles)
        {
            _ = CloudEndpoints.Validate(profile);
            if (changes.TryGetValue(profile.Id, out var replacement))
            {
                if (replacement is null)
                {
                    deletedKeyIds.Add(profile.Id);
                    continue;
                }
                ValidateRawKey(replacement, profile);
                byte[] plain = Encoding.UTF8.GetBytes(replacement);
                try { newKeys.Add(profile.Id, _protector.Protect(plain, Entropy(profile))); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            else if (oldProfiles.TryGetValue(profile.Id, out var previous) &&
                     SameDestination(previous, profile) &&
                     current.Keys.TryGetValue(profile.Id, out var existingEncrypted) &&
                     existingEncrypted.Length > 0)
            {
                newKeys.Add(profile.Id, existingEncrypted);
            }
            else if (current.Keys.ContainsKey(profile.Id))
            {
                deletedKeyIds.Add(profile.Id);
            }
        }

        foreach (var kvp in changes)
        {
            if (kvp.Value is null)
                deletedKeyIds.Add(kvp.Key);
        }

        Guid? normalizedActiveId = activeProfileId is { } id && id != Guid.Empty ? id : null;
        CloudProfile? activeProfile = normalizedActiveId is { } activeKey
            ? profiles.SingleOrDefault(p => p.Id == activeKey)
            : null;

        if (mode == AiAccessMode.UseApi)
        {
            if (activeProfile is null || !activeProfile.Enabled)
                throw new CloudRequestException(CloudFailure.Configuration);
            if (!newKeys.TryGetValue(activeProfile.Id, out var activeEncrypted) ||
                !TryVerifyReadableKey(activeProfile, activeEncrypted))
                throw new CloudRequestException(CloudFailure.MissingKey);
        }

        CloudProfile? oldActive = current.ActiveProfileId is { } oldActiveId && oldProfiles.TryGetValue(oldActiveId, out var oldFound)
            ? oldFound
            : null;
        bool activeKeyChanged = normalizedActiveId is { } aid &&
            (current.Keys.TryGetValue(aid, out var oldBytes) != newKeys.TryGetValue(aid, out var newBytes) ||
             oldBytes is not null && newBytes is not null && !oldBytes.AsSpan().SequenceEqual(newBytes));
        bool termsChanged = activeProfile is not null && oldActive is not null && !SameConsentTerms(oldActive, activeProfile);

        bool policyChanged =
            current.PolicyRevision == Guid.Empty ||
            current.AccessMode != mode ||
            current.ActiveProfileId != normalizedActiveId ||
            current.MigrationConfirmationRequired ||
            !SamePurposes(current.AllowedPurposes, normalizedPurposes) ||
            activeKeyChanged ||
            termsChanged;

        Guid nextRevision = policyChanged ? Guid.NewGuid() : current.PolicyRevision;
        bool useApi = mode == AiAccessMode.UseApi;

        var normalizedSettings = settings with
        {
            UseOwnApi = useApi,
            Primary = normalizedActiveId,
            Profiles = profiles
        };

        var updated = new ProfileFile(
            Settings: normalizedSettings,
            Keys: newKeys,
            AutomaticProfile: useApi ? normalizedActiveId : null,
            AutomaticTerms: useApi ? LegacyAutomaticTerms : null,
            CaptureNextResponse: false,
            Mode: useApi ? CloudProcessingMode.Controlled : CloudProcessingMode.LocalOnly,
            PolicyRevision: nextRevision,
            PolicyVersion: CurrentPolicyVersion,
            AccessMode: mode,
            ActiveProfileId: normalizedActiveId,
            AllowedPurposes: normalizedPurposes,
            MigrationConfirmationRequired: false,
            MigrationNotice: null,
            StoredUnavailableReason: useApi ? null : AiAccessUnavailableReason.LocalOnlyMode);

        if (deletedKeyIds.Count > 0)
            ScrubDeletedKeysFromLegacyBackupLocked(deletedKeyIds);
        WriteFile(updated);

        return BuildSnapshot(updated);
    }

    public void RollbackLegacyMigration()
    {
        using var gate = LockProfiles();
        if (!File.Exists(_legacyBackupPath))
            throw new FileNotFoundException("Резервная копия прежнего формата настроек ИИ не найдена.", _legacyBackupPath);
        if (File.GetAttributes(_legacyBackupPath).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Резервная копия настроек ИИ расположена по ссылке.");

        ProfileFile backup;
        try
        {
            using var stream = File.Open(_legacyBackupPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            backup = JsonSerializer.Deserialize<ProfileFile>(stream, StrictJson)
                ?? throw new InvalidDataException("Не удалось прочитать резервную копию настроек ИИ.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Резервная копия настроек ИИ повреждена.", error);
        }

        if (!IsStructurallyValid(backup))
            throw new InvalidDataException("Резервная копия настроек ИИ повреждена.");

        // При откате исключаем автоматическую сеть со старой ревизией и не трогаем журнал расходов.
        var safeRollback = new ProfileFile(
            Settings: backup.Settings with { UseOwnApi = false },
            Keys: backup.Keys,
            AutomaticProfile: null,
            AutomaticTerms: null,
            CaptureNextResponse: false,
            Mode: CloudProcessingMode.LocalOnly,
            PolicyRevision: Guid.NewGuid(),
            PolicyVersion: 0);

        WriteFile(safeRollback);
    }

    public void SetCaptureNextResponse(bool enabled)
    {
        using var gate = LockProfiles();
        var current = ReadOrMigrateLockedForWrite();
        if (enabled && (current.AccessMode != AiAccessMode.UseApi || current.ActiveProfileId is null))
            throw new CloudRequestException(CloudFailure.ConsentRevoked);
        WriteFile(current with { CaptureNextResponse = enabled });
    }

    public string? Read(CloudProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var loaded = TryLoadOrMigrate();
        if (loaded.File is not { } file) return null;
        var stored = file.Settings.Profiles?.SingleOrDefault(item => item.Id == profile.Id);
        if (stored is null || !SameDestination(stored, profile) || !file.Keys.TryGetValue(profile.Id, out var encrypted))
            return null;
        byte[] plain = _protector.Unprotect(encrypted, Entropy(profile));
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public IReadOnlyList<string> ReadKnownSecrets()
    {
        var loaded = TryLoadOrMigrate();
        if (loaded.File is not { } file) return [];
        var secrets = new List<string>();
        foreach (var profile in file.Settings.Profiles ?? [])
        {
            try
            {
                if (file.Keys.TryGetValue(profile.Id, out var encrypted) && encrypted.Length > 0)
                {
                    byte[] plain = _protector.Unprotect(encrypted, Entropy(profile));
                    try
                    {
                        string text = Encoding.UTF8.GetString(plain);
                        if (text.Length > 0) secrets.Add(text);
                    }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
            }
            catch (Exception error) when (error is CryptographicException or CloudRequestException or PlatformNotSupportedException)
            {
            }
        }
        return secrets;
    }

    public bool SaveIfEnabled(Guid attemptId, string content)
    {
        using var gate = LockProfiles();
        var loaded = TryReadRawFile();
        if (loaded.ErrorReason is not null || loaded.File is not { } file) return false;
        if (file.PolicyVersion == 0) file = MigrateLocked(file, loaded.RawBytes!);
        if (file.AccessMode != AiAccessMode.UseApi || !file.CaptureNextResponse || file.ActiveProfileId is null)
            return false;

        WriteFile(file with { CaptureNextResponse = false });
        RemoveExpiredDiagnostics();
        Directory.CreateDirectory(DiagnosticDirectory);
        string destination = DiagnosticPath(attemptId);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] plain = Encoding.UTF8.GetBytes(content);
        try
        {
            byte[] encrypted = _protector.Protect(plain, DiagnosticEntropy(attemptId));
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public string? ReadDiagnosticResponse(Guid attemptId)
    {
        using var gate = LockProfiles();
        RemoveExpiredDiagnostics();
        string path = DiagnosticPath(attemptId);
        if (!File.Exists(path)) return null;
        byte[] plain = _protector.Unprotect(File.ReadAllBytes(path), DiagnosticEntropy(attemptId));
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void ClearDiagnosticResponses()
    {
        using var gate = LockProfiles();
        var loaded = TryReadRawFile();
        if (loaded.File is { CaptureNextResponse: true } file)
            WriteFile(file with { CaptureNextResponse = false });
        foreach (string path in DiagnosticFiles()) File.Delete(path);
    }

    public void RemoveExpiredDetails()
    {
        using var gate = LockProfiles();
        RemoveExpiredDiagnostics();
        new AiTestingStore(TestingHistoryDirectory, ReadKnownSecrets).Cleanup(_clock.GetUtcNow().AddDays(-RetentionDays));
    }

    public CloudVisionHttp CreateProviderManagedTransport(
        AiAccessSnapshot snapshot,
        AiPurpose purpose,
        bool capture = false,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return CloudVisionHttp.CreateProviderManaged(
            keys: this,
            budget: Budget,
            authorizeDispatch: (profile, _) => AuthorizeDispatch(snapshot, purpose, profile),
            consentIsCurrent: (profile, _) => IsCurrent(snapshot, purpose, profile),
            policyRevision: snapshot.PolicyRevision,
            timeout: timeout,
            capture: capture ? this : null);
    }

    internal CloudVisionHttp CreateProviderManagedTransport(
        AiAccessSnapshot snapshot,
        AiPurpose purpose,
        HttpMessageHandler handler,
        bool capture = false,
        TimeSpan? timeout = null,
        bool disposeHandler = true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(handler);
        return CloudVisionHttp.CreateProviderManagedForTest(
            keys: this,
            handler: handler,
            budget: Budget,
            authorizeDispatch: (profile, _) => AuthorizeDispatch(snapshot, purpose, profile),
            consentIsCurrent: (profile, _) => IsCurrent(snapshot, purpose, profile),
            policyRevision: snapshot.PolicyRevision,
            timeout: timeout,
            capture: capture ? this : null,
            disposeHandler: disposeHandler);
    }

    public IAiTransportAdapter CreateDispatcherTransport(bool capture = false, TimeSpan? timeout = null) =>
        new CloudAiTransportAdapter(this, handler: null, capture: capture, timeout: timeout);

    internal IAiTransportAdapter CreateDispatcherTransport(HttpMessageHandler handler, bool capture = false, TimeSpan? timeout = null) =>
        new CloudAiTransportAdapter(this, handler ?? throw new ArgumentNullException(nameof(handler)), capture: capture, timeout: timeout);

    internal IDisposable? AuthorizeDispatch(AiAccessSnapshot snapshot, AiPurpose purpose, CloudProfile profile)
    {
        var gate = LockProfiles();
        if (IsCurrent(snapshot, purpose, profile))
            return gate;
        gate.Dispose();
        return null;
    }

    private (ProfileFile? File, AiAccessUnavailableReason? ErrorReason) TryLoadOrMigrate()
    {
        var loaded = TryReadRawFile();
        if (loaded.ErrorReason is not null)
            return (null, loaded.ErrorReason);
        if (loaded.File is null)
            return (new ProfileFile(new CloudSettings(), [], PolicyVersion: CurrentPolicyVersion), null);
        if (loaded.File.PolicyVersion == CurrentPolicyVersion)
            return (loaded.File, null);

        // Legacy PolicyVersion == 0: migrate once under LockProfiles with backup and idempotency.
        using var gate = LockProfiles();
        var rechecked = TryReadRawFile();
        if (rechecked.ErrorReason is not null)
            return (null, rechecked.ErrorReason);
        if (rechecked.File is null)
            return (new ProfileFile(new CloudSettings(), [], PolicyVersion: CurrentPolicyVersion), null);
        if (rechecked.File.PolicyVersion == CurrentPolicyVersion)
            return (rechecked.File, null);

        var migrated = MigrateLocked(rechecked.File, rechecked.RawBytes!);
        return (migrated, null);
    }

    private ProfileFile ReadOrMigrateLockedForWrite()
    {
        var loaded = TryReadRawFile();
        if (loaded.ErrorReason == AiAccessUnavailableReason.PolicyCorrupted)
            throw new InvalidDataException("Файл настроек ИИ повреждён.");
        if (loaded.ErrorReason == AiAccessUnavailableReason.UnsupportedPolicyVersion)
            throw new InvalidDataException("Неподдерживаемая версия файла настроек ИИ.");
        if (loaded.File is null)
            return new ProfileFile(new CloudSettings(), [], PolicyVersion: CurrentPolicyVersion);
        if (loaded.File.PolicyVersion == 0)
            return MigrateLocked(loaded.File, loaded.RawBytes!);
        return loaded.File;
    }

    private (ProfileFile? File, byte[]? RawBytes, AiAccessUnavailableReason? ErrorReason) TryReadRawFile()
    {
        if (!File.Exists(_path))
            return (null, null, null);
        try
        {
            if (File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint))
                return (null, null, AiAccessUnavailableReason.PolicyCorrupted);

            byte[] rawBytes;
            using (var stream = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                rawBytes = buffer.ToArray();
            }

            var file = JsonSerializer.Deserialize<ProfileFile>(rawBytes, StrictJson);
            if (file is null)
                return (null, null, AiAccessUnavailableReason.PolicyCorrupted);

            if (file.PolicyVersion is < 0 or 1 or > CurrentPolicyVersion)
                return (null, null, AiAccessUnavailableReason.UnsupportedPolicyVersion);

            if (!IsStructurallyValid(file))
                return (null, null, AiAccessUnavailableReason.PolicyCorrupted);

            return (file, rawBytes, null);
        }
        catch (FileNotFoundException)
        {
            return (null, null, null);
        }
        catch (DirectoryNotFoundException)
        {
            return (null, null, null);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return (null, null, AiAccessUnavailableReason.PolicyCorrupted);
        }
    }

    private ProfileFile MigrateLocked(ProfileFile legacy, byte[] rawLegacyBytes)
    {
        WriteLegacyBackupIfMissing(rawLegacyBytes);

        var profiles = (legacy.Settings.Profiles ?? []).ToArray();
        CloudProfile? primary = legacy.Settings.Primary is { } pid
            ? profiles.SingleOrDefault(p => p.Id == pid)
            : null;
        CloudProfile? automatic = legacy.AutomaticProfile is { } aid
            ? profiles.SingleOrDefault(p => p.Id == aid)
            : null;

        bool legacyLocalOnly = !legacy.Settings.UseOwnApi || legacy.Mode == CloudProcessingMode.LocalOnly;
        if (legacyLocalOnly)
        {
            Guid? preselectedLocal = primary?.Id ?? automatic?.Id ?? legacy.Settings.Primary ?? legacy.AutomaticProfile;
            var migratedLocal = new ProfileFile(
                Settings: legacy.Settings with { UseOwnApi = false, Primary = preselectedLocal },
                Keys: legacy.Keys,
                AutomaticProfile: null,
                AutomaticTerms: null,
                CaptureNextResponse: false,
                Mode: CloudProcessingMode.LocalOnly,
                PolicyRevision: legacy.PolicyRevision == Guid.Empty ? Guid.NewGuid() : legacy.PolicyRevision,
                PolicyVersion: CurrentPolicyVersion,
                AccessMode: AiAccessMode.LocalOnly,
                ActiveProfileId: preselectedLocal,
                AllowedPurposes: null,
                MigrationConfirmationRequired: false,
                MigrationNotice: null,
                StoredUnavailableReason: AiAccessUnavailableReason.LocalOnlyMode);
            WriteFile(migratedLocal);
            return migratedLocal;
        }

        bool hasMonetaryLimitsOrCorruptBudget = HasMonetaryLimitsOrCorruptBudget();
        bool conflictingIds =
            legacy.Settings.Primary is not null &&
            legacy.AutomaticProfile is not null &&
            legacy.Settings.Primary != legacy.AutomaticProfile;

        bool canAutoPromote =
            legacy.Mode == CloudProcessingMode.Controlled &&
            legacy.PolicyRevision != Guid.Empty &&
            legacy.AutomaticTerms == LegacyAutomaticTerms &&
            !conflictingIds &&
            automatic is not null &&
            primary is not null &&
            automatic.Id == primary.Id &&
            automatic.Enabled &&
            TryValidateEndpoint(automatic, out _) &&
            legacy.Keys.TryGetValue(automatic.Id, out var autoEncrypted) &&
            TryVerifyReadableKey(automatic, autoEncrypted) &&
            !hasMonetaryLimitsOrCorruptBudget;

        if (canAutoPromote)
        {
            var promoted = new ProfileFile(
                Settings: legacy.Settings with { UseOwnApi = true, Primary = automatic!.Id },
                Keys: legacy.Keys,
                AutomaticProfile: automatic.Id,
                AutomaticTerms: LegacyAutomaticTerms,
                CaptureNextResponse: false,
                Mode: CloudProcessingMode.Controlled,
                PolicyRevision: Guid.NewGuid(),
                PolicyVersion: CurrentPolicyVersion,
                AccessMode: AiAccessMode.UseApi,
                ActiveProfileId: automatic.Id,
                AllowedPurposes: null,
                MigrationConfirmationRequired: false,
                MigrationNotice: AutoMigrationNotice,
                StoredUnavailableReason: null);
            WriteFile(promoted);
            return promoted;
        }

        Guid? preselected = primary?.Id ?? automatic?.Id ?? legacy.Settings.Primary ?? legacy.AutomaticProfile;
        CloudProfile? candidate = preselected is { } candidateId
            ? profiles.SingleOrDefault(p => p.Id == candidateId)
            : null;

        bool hasCandidateKey = candidate is not null &&
            legacy.Keys.TryGetValue(candidate.Id, out var candBytes) &&
            TryVerifyReadableKey(candidate, candBytes);

        bool requireConfirmation =
            conflictingIds ||
            legacy.Mode == CloudProcessingMode.Strict ||
            hasMonetaryLimitsOrCorruptBudget ||
            (candidate is not null && candidate.Enabled && TryValidateEndpoint(candidate, out _) && hasCandidateKey);

        AiAccessUnavailableReason reason = requireConfirmation
            ? AiAccessUnavailableReason.MigrationConfirmationRequired
            : candidate is null
                ? AiAccessUnavailableReason.NoActiveProfile
                : !candidate.Enabled
                    ? AiAccessUnavailableReason.ProfileDisabled
                    : !TryValidateEndpoint(candidate, out _)
                        ? AiAccessUnavailableReason.InvalidConfiguration
                        : AiAccessUnavailableReason.MissingApiKey;

        var migratedSafe = new ProfileFile(
            Settings: legacy.Settings with { UseOwnApi = false, Primary = preselected },
            Keys: legacy.Keys,
            AutomaticProfile: null,
            AutomaticTerms: null,
            CaptureNextResponse: false,
            Mode: CloudProcessingMode.LocalOnly,
            PolicyRevision: Guid.NewGuid(),
            PolicyVersion: CurrentPolicyVersion,
            AccessMode: AiAccessMode.LocalOnly,
            ActiveProfileId: preselected,
            AllowedPurposes: null,
            MigrationConfirmationRequired: requireConfirmation,
            MigrationNotice: null,
            StoredUnavailableReason: reason);

        WriteFile(migratedSafe);
        return migratedSafe;
    }

    private AiAccessSnapshot BuildSnapshot(ProfileFile file)
    {
        var profiles = file.Settings.Profiles ?? [];
        Guid? activeId = file.ActiveProfileId ?? file.Settings.Primary;
        CloudProfile? active = activeId is { } id && id != Guid.Empty
            ? profiles.SingleOrDefault(p => p.Id == id)
            : null;

        if (file.MigrationConfirmationRequired)
        {
            return AiAccessSnapshot.LocalOnly(
                file.PolicyRevision,
                AiAccessUnavailableReason.MigrationConfirmationRequired,
                selectedProfileId: active?.Id ?? activeId,
                selectedProfileName: active?.Name);
        }

        if (file.AccessMode == AiAccessMode.LocalOnly)
        {
            var reason = file.StoredUnavailableReason is { } stored && stored != AiAccessUnavailableReason.None
                ? stored
                : AiAccessUnavailableReason.LocalOnlyMode;
            return AiAccessSnapshot.LocalOnly(
                file.PolicyRevision,
                reason,
                selectedProfileId: active?.Id ?? activeId,
                selectedProfileName: active?.Name);
        }

        if (active is null)
            return AiAccessSnapshot.Unavailable(AiAccessUnavailableReason.NoActiveProfile, policyRevision: file.PolicyRevision);
        if (!active.Enabled)
            return AiAccessSnapshot.Unavailable(AiAccessUnavailableReason.ProfileDisabled, policyRevision: file.PolicyRevision, profileId: active.Id, profileName: active.Name);
        if (file.PolicyRevision == Guid.Empty)
            return AiAccessSnapshot.Unavailable(AiAccessUnavailableReason.PolicyCorrupted, policyRevision: file.PolicyRevision, profileId: active.Id, profileName: active.Name);
        if (!TryValidateEndpoint(active, out var validatedUri))
            return AiAccessSnapshot.Unavailable(AiAccessUnavailableReason.InvalidConfiguration, policyRevision: file.PolicyRevision, profileId: active.Id, profileName: active.Name);
        if (!file.Keys.TryGetValue(active.Id, out var encrypted) || encrypted is not { Length: > 0 })
            return AiAccessSnapshot.Unavailable(AiAccessUnavailableReason.MissingApiKey, policyRevision: file.PolicyRevision, profileId: active.Id, profileName: active.Name);

        var route = new AiRouteDescriptor(
            active.Provider,
            validatedUri.AbsoluteUri.TrimEnd('/'),
            active.Model,
            active.Output,
            active.TokenParameter,
            active.MaxPages,
            active.MaxRequestMiB,
            active.MaxOutputTokens,
            active.EnableThinking);

        return AiAccessSnapshot.ApiEnabled(active.Id, active.Name, route, file.PolicyRevision, file.AllowedPurposes);
    }

    private bool HasMonetaryLimitsOrCorruptBudget()
    {
        try
        {
            var (settings, _) = Budget.Read();
            return settings.UserLimits.Length > 0 ||
                settings.Ceilings.Any(c => c.Monthly is not null || c.PerOperation is not null || c.PerBatch is not null);
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    private bool TryVerifyReadableKey(CloudProfile profile, byte[] encrypted)
    {
        if (encrypted is not { Length: > 0 }) return false;
        try
        {
            byte[] plain = _protector.Unprotect(encrypted, Entropy(profile));
            try
            {
                string key = Encoding.UTF8.GetString(plain);
                return key.Length is >= 1 and <= 2048 && key.All(c => c > ' ' && c < 127);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (error is CryptographicException or CloudRequestException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private void WriteLegacyBackupIfMissing(byte[] rawBytes)
    {
        if (File.Exists(_legacyBackupPath)) return;
        Directory.CreateDirectory(_directory);
        string temp = _legacyBackupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(rawBytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _legacyBackupPath, overwrite: false);
        }
        catch (IOException) when (File.Exists(_legacyBackupPath))
        {
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private void ScrubDeletedKeysFromLegacyBackupLocked(HashSet<Guid> deletedKeyIds)
    {
        if (new FileInfo(_legacyBackupPath).LinkTarget is not null)
            throw new InvalidDataException("Резервная копия настроек ИИ расположена по ссылке.");
        if (!Path.Exists(_legacyBackupPath))
            return;
        var attributes = File.GetAttributes(_legacyBackupPath);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Резервная копия настроек ИИ расположена по ссылке.");

        ProfileFile backup;
        try
        {
            using var stream = File.Open(_legacyBackupPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            backup = JsonSerializer.Deserialize<ProfileFile>(stream, StrictJson)
                ?? throw new InvalidDataException("Не удалось прочитать резервную копию настроек ИИ.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Резервная копия настроек ИИ повреждена.", error);
        }

        if (!IsStructurallyValid(backup))
            throw new InvalidDataException("Резервная копия настроек ИИ повреждена.");

        bool changed = false;
        foreach (var id in deletedKeyIds)
            changed |= backup.Keys.Remove(id);
        if (!changed) return;

        if (attributes.HasFlag(FileAttributes.ReadOnly))
            throw new UnauthorizedAccessException("Резервная копия настроек ИИ защищена от записи.");

        JsonRecognitionStore.WriteAtomic(_legacyBackupPath, backup);
    }

    private void EnsureNoSecrets(ProfileFile current, IEnumerable<string> values, IEnumerable<string> additionalSecrets)
    {
        var known = new List<string>(additionalSecrets.Where(s => s.Length > 0));
        foreach (var profile in current.Settings.Profiles ?? [])
        {
            try
            {
                if (current.Keys.TryGetValue(profile.Id, out var encrypted) && encrypted.Length > 0)
                {
                    byte[] plain = _protector.Unprotect(encrypted, Entropy(profile));
                    try
                    {
                        string text = Encoding.UTF8.GetString(plain);
                        if (text.Length > 0) known.Add(text);
                    }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
            }
            catch (Exception error) when (error is CryptographicException or CloudRequestException or PlatformNotSupportedException)
            {
            }
        }

        if (values.Any(value =>
                known.Any(secret => value.Contains(secret, StringComparison.Ordinal)) ||
                value.Contains("sk-or-v1-", StringComparison.OrdinalIgnoreCase)))
            throw new CloudRequestException(CloudFailure.Configuration);
    }

    private static void ValidateRawKey(string key, CloudProfile profile)
    {
        if (key.Length is < 1 or > 2048 || key.Any(c => c <= ' ' || c >= 127))
            throw new CloudRequestException(CloudFailure.Configuration);
        if (profile.Model.Contains(key, StringComparison.Ordinal) ||
            profile.Name.Contains(key, StringComparison.Ordinal) ||
            profile.Endpoint.Contains(key, StringComparison.Ordinal))
            throw new CloudRequestException(CloudFailure.Configuration);
    }

    private static bool IsStructurallyValid(ProfileFile file)
    {
        if (file.Settings is null || file.Keys is null) return false;
        if (!Enum.IsDefined(file.Mode) || !Enum.IsDefined(file.AccessMode)) return false;
        if (file.StoredUnavailableReason is { } reason && !Enum.IsDefined(reason)) return false;
        if (file.AllowedPurposes is { } purposes && purposes.Any(p => !Enum.IsDefined(p))) return false;
        var profiles = file.Settings.Profiles ?? [];
        if (profiles.Any(p => p is null || p.Id == Guid.Empty)) return false;
        if (profiles.Select(p => p.Id).Distinct().Count() != profiles.Count) return false;
        if (file.Keys.Any(kvp => kvp.Key == Guid.Empty || kvp.Value is not { Length: > 0 })) return false;
        return true;
    }

    private static bool TryValidateEndpoint(CloudProfile profile, out Uri uri)
    {
        try
        {
            uri = CloudEndpoints.Validate(profile);
            return true;
        }
        catch (CloudRequestException)
        {
            uri = null!;
            return false;
        }
    }

    private static bool SameDestination(CloudProfile left, CloudProfile right) =>
        left.Provider == right.Provider && CloudEndpoints.Validate(left) == CloudEndpoints.Validate(right);

    private static bool SameConsentTerms(CloudProfile left, CloudProfile right) =>
        left with { Name = "", CheckedAt = null, CheckStatus = null } ==
        right with { Name = "", CheckedAt = null, CheckStatus = null };

    private static bool SamePurposes(AiPurpose[]? left, AiPurpose[]? right)
    {
        if (left is null && right is null) return true;
        IEnumerable<AiPurpose> leftSeq = left ?? AiAccessSnapshot.AllPurposes;
        IEnumerable<AiPurpose> rightSeq = right ?? AiAccessSnapshot.AllPurposes;
        return leftSeq.Order().SequenceEqual(rightSeq.Order());
    }

    private static byte[] Entropy(CloudProfile profile) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"DocSet AI\n{profile.Id:N}\n{profile.Provider}\n{CloudEndpoints.Validate(profile)}"));

    private static byte[] DiagnosticEntropy(Guid attemptId) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"DocSet AI diagnostic\n{attemptId:N}"));

    private void RemoveExpiredDiagnostics()
    {
        var cutoff = _clock.GetUtcNow().UtcDateTime - DiagnosticRetention;
        foreach (string path in DiagnosticFiles())
            if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path);
    }

    private IEnumerable<string> DiagnosticFiles()
    {
        if (!Directory.Exists(DiagnosticDirectory)) yield break;
        foreach (string path in Directory.EnumerateFiles(DiagnosticDirectory, "response-*.dpapi*"))
        {
            string name = Path.GetFileName(path);
            if (name.Length is 47 or 51 && Guid.TryParseExact(name.AsSpan(9, 32), "N", out _) &&
                name[41..] is ".dpapi" or ".dpapi.tmp")
                yield return path;
        }
    }

    private string DiagnosticPath(Guid attemptId) => Path.Combine(DiagnosticDirectory, $"response-{attemptId:N}.dpapi");

    private FileStream LockProfiles() => RecognitionStorageLock.Acquire(_path + ".lock");

    private void WriteFile(ProfileFile file)
    {
        Directory.CreateDirectory(_directory);
        JsonRecognitionStore.WriteAtomic(_path, file);
    }
}
