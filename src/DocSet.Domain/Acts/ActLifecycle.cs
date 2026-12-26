namespace DocSet.Domain.Acts;

/// <summary>Состав копирования акта (D.2). Служебные поля, номер, статус и история выпуска не копируются.</summary>
public sealed record ActCopyOptions(
    bool BasicRequisites = true,
    bool Dates = true,
    bool VolumesAndUnits = true,
    bool Materials = true,
    bool MaterialDocuments = true,
    bool DesignDocuments = true,
    bool Normatives = true,
    bool Schemes = true,
    bool Protocols = true,
    bool Signatories = true,
    bool AdditionalInfo = true)
{
    public static ActCopyOptions Full { get; } = new();

    public static ActCopyOptions None { get; } = new(false, false, false, false, false, false, false, false, false, false, false);

    /// <summary>Нормализованный состав с учётом зависимости «документы материалов требуют материалы».</summary>
    public ActCopyOptions Normalized() => Materials ? this : this with { MaterialDocuments = false };
}

/// <summary>Зафиксированный официальный окончательный выпуск редакции акта.</summary>
public sealed record ActReleaseRecord(
    Guid ReleaseId,
    Guid? InputVersionId,
    DateTimeOffset ReleasedAt,
    string ActNumber,
    string InputHash,
    string KitFolder,
    int RevisionNumber);

/// <summary>Зарегистрированный факт подписания выпущенной редакции акта (не криптографическая ЭЦП).</summary>
public sealed record ActSigningRecord(
    Guid SigningId,
    DateTimeOffset? SignedAt,
    int RevisionNumber,
    Guid? InputVersionId,
    Guid? ReleaseId,
    string ActNumber,
    string Note = "",
    bool IsInherited = false);

/// <summary>Событие начала корректировки ранее выпущенного или подписанного акта.</summary>
public sealed record ActCorrectionRecord(
    Guid CorrectionId,
    DateTimeOffset StartedAt,
    int FromRevisionNumber,
    int ToRevisionNumber,
    ActStatus PreviousStatus,
    ActSigningRecord? PreviousSigning,
    ActReleaseRecord? PreviousRelease,
    string Reason = "");

/// <summary>Событие отмены акта и его возможного повторного открытия.</summary>
public sealed record ActCancellationRecord(
    Guid CancellationId,
    DateTimeOffset CancelledAt,
    ActStatus PreviousStatus,
    ActSigningRecord? PreviousSigning,
    ActReleaseRecord? PreviousRelease,
    string Reason = "",
    DateTimeOffset? ReopenedAt = null);

/// <summary>
/// Состояние жизненного цикла акта, отделённое от рабочего <see cref="ActStatus"/>:
/// номер редакции, история официальных выпусков, регистрация подписания, корректировки и отмены.
/// </summary>
public sealed class ActLifecycleState
{
    public int RevisionNumber { get; set; } = 1;

    /// <summary>
    /// Явный признак наследованного состояния «Подписан» для актов, созданных до введения управляемого жизненного цикла (схема &lt;= 14),
    /// у которых отсутствуют подлинные сведения о событии подписания.
    /// </summary>
    public bool IsInheritedSignedState { get; set; }

    public DateTimeOffset? LastDraftGeneratedAt { get; set; }

    public ActReleaseRecord? CurrentRelease { get; set; }

    public ActSigningRecord? CurrentSigning { get; set; }

    public ActCorrectionRecord? ActiveCorrection { get; set; }

    public List<ActReleaseRecord> ReleaseHistory { get; init; } = [];

    public List<ActSigningRecord> SignedHistory { get; init; } = [];

    public List<ActCorrectionRecord> Corrections { get; init; } = [];

    public List<ActCancellationRecord> Cancellations { get; init; } = [];

    public bool HasOfficialRelease => CurrentRelease is not null || ReleaseHistory.Count > 0;

    public bool HasSigningHistory => CurrentSigning is not null || SignedHistory.Count > 0 || IsInheritedSignedState;

    public ActLifecycleState Copy() => new()
    {
        RevisionNumber = RevisionNumber,
        IsInheritedSignedState = IsInheritedSignedState,
        LastDraftGeneratedAt = LastDraftGeneratedAt,
        CurrentRelease = CurrentRelease,
        CurrentSigning = CurrentSigning,
        ActiveCorrection = ActiveCorrection,
        ReleaseHistory = [.. ReleaseHistory],
        SignedHistory = [.. SignedHistory],
        Corrections = [.. Corrections],
        Cancellations = [.. Cancellations],
    };
}
