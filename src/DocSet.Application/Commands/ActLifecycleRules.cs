using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;

namespace DocSet.Application.Commands;

/// <summary>
/// Управляемые переходы жизненного цикла акта, привязка подтверждений к действию/редакции/содержимому
/// и авторитетная проверка мутаций на границе сохранения (D.4, D.5, D.1/D-03, D-06).
/// Работает на уровне прикладных правил без зависимостей от UI и SQLite.
/// </summary>
public static class ActLifecycleRules
{
    public const string SignedEditConfirmationCode = "act.signed.edit_confirmation";
    public const string SignedCancelConfirmationCode = "act.signed.cancel_confirmation";
    public const string CancelledReopenConfirmationCode = "act.cancelled.reopen_confirmation";
    public const string DeleteReleasedOrSignedConfirmationCode = "act.delete.released_confirmation";

    /// <summary>Отпечаток предметного содержимого и идентичности акта (без служебных позиций строки/флажка выделения).</summary>
    public static string ContentFingerprint(Act act)
    {
        ArgumentNullException.ThrowIfNull(act);
        var sb = new StringBuilder(512);
        void Append(string? value)
        {
            sb.Append(value?.Length ?? -1).Append(':').Append(value).Append('|');
        }

        Append(act.Id.ToString("N"));
        Append(act.ObjectId.ToString("N"));
        Append(act.LegacyId?.ToString(CultureInfo.InvariantCulture));
        Append(act.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture));
        Append(act.ActType);
        Append(act.NumberBase?.ToString(CultureInfo.InvariantCulture));
        Append(act.NumberSuffix);
        Append(act.WorkName);
        Append(act.Level1);
        Append(act.Level2);
        Append(act.Level3);
        Append(act.Elevation);
        Append(act.Axes);
        Append(act.Quantity?.ToString("G29", CultureInfo.InvariantCulture));
        Append(act.Unit);
        Append(act.ProductionConditions);
        Append(act.NextWorks);
        Append(act.StartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Append(act.EndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Append(act.ActDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Append(act.Copies);
        Append(act.AdditionalInfo);
        Append(act.ManualAppendices);
        Append(act.Note);

        sb.Append("sig=").Append(act.Signatories.Count).Append('|');
        foreach (var (role, assignmentId) in act.Signatories.OrderBy(kv => kv.Key))
        {
            sb.Append((int)role).Append('=').Append(assignmentId.ToString("N")).Append(';');
        }

        sb.Append("|mat=").Append(act.Materials.Count).Append('|');
        foreach (var mat in act.Materials)
        {
            sb.Append(mat.ObjectMaterialId.ToString("N")).Append(':');
            Append(mat.DisplayNameOverride);
            foreach (var docId in mat.DocumentIds.Order())
                sb.Append(docId.ToString("N")).Append(',');
            sb.Append(';');
        }

        sb.Append("|sup=").Append(act.SupportingDocumentIds.Count).Append('|');
        foreach (var supId in act.SupportingDocumentIds)
            sb.Append(supId.ToString("N")).Append(',');

        sb.Append("|des=").Append(act.DesignRefs.Count).Append('|');
        foreach (var des in act.DesignRefs)
            sb.Append(des.DesignDocumentId.ToString("N")).Append(':').Append(des.InPoint2 ? '1' : '0').Append(des.InPoint6 ? '1' : '0').Append(';');

        sb.Append("|norm=").Append(act.NormativeRefs.Count).Append('|');
        foreach (var norm in act.NormativeRefs)
        {
            sb.Append(norm.NormativeDocumentId?.ToString("N") ?? "-").Append(':');
            Append(norm.Text);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>
    /// Отпечаток подтверждения пользователя, привязанный к конкретному действию, сущности, редакции и актуальному содержимому акта (D-03).
    /// </summary>
    public static string StateFingerprint(Act act, string actionCode)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionCode);
        return string.Join('|',
            actionCode,
            act.Id.ToString("N"),
            (int)act.Status,
            act.Lifecycle.RevisionNumber,
            act.Lifecycle.IsInheritedSignedState ? "1" : "0",
            act.Lifecycle.CurrentRelease?.ReleaseId.ToString("N") ?? "-",
            act.Lifecycle.CurrentSigning?.SigningId.ToString("N") ?? "-",
            act.Lifecycle.ActiveCorrection?.CorrectionId.ToString("N") ?? "-",
            act.Lifecycle.Cancellations.Count,
            ContentFingerprint(act));
    }

    public static string StateFingerprint(Act act) => StateFingerprint(act, "act.state");

    public static bool ActSnapshotEquals(Act left, Act right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return left.Id == right.Id &&
               left.Status == right.Status &&
               left.SortOrder == right.SortOrder &&
               left.MarkedForGeneration == right.MarkedForGeneration &&
               string.Equals(ContentFingerprint(left), ContentFingerprint(right), StringComparison.Ordinal) &&
               LifecycleEquals(left.Lifecycle, right.Lifecycle);
    }

    public static bool LifecycleEquals(ActLifecycleState a, ActLifecycleState b) =>
        a.RevisionNumber == b.RevisionNumber &&
        a.IsInheritedSignedState == b.IsInheritedSignedState &&
        a.LastDraftGeneratedAt == b.LastDraftGeneratedAt &&
        a.CurrentRelease == b.CurrentRelease &&
        a.CurrentSigning == b.CurrentSigning &&
        a.ActiveCorrection == b.ActiveCorrection &&
        a.ReleaseHistory.SequenceEqual(b.ReleaseHistory) &&
        a.SignedHistory.SequenceEqual(b.SignedHistory) &&
        a.Corrections.SequenceEqual(b.Corrections) &&
        a.Cancellations.SequenceEqual(b.Cancellations);

    public static bool RequiresSignedEditConfirmation(Act act)
    {
        ArgumentNullException.ThrowIfNull(act);
        return act.Status == ActStatus.Signed;
    }

    public static ConfirmationRequest BuildSignedEditConfirmation(Act act, string displayNumber) => new(
        SignedEditConfirmationCode,
        "Редактирование подписанного акта",
        $"Акт {(string.IsNullOrWhiteSpace(displayNumber) ? act.Id.ToString("N")[..8] : "№ " + displayNumber)} имеет статус «Подписан».\n\n" +
        "После подтверждения начнётся корректировка новой рабочей редакции:\n" +
        "• прежняя подписанная редакция и исторические комплекты сохранятся;\n" +
        "• изменённый акт перейдёт в статус «Черновик» и не будет считаться подписанным автоматически;\n" +
        "• для новой редакции потребуется повторный окончательный выпуск и регистрация подписания.\n\n" +
        "Перевести акт в корректировку и разрешить редактирование?",
        act.Id,
        StateFingerprint(act, SignedEditConfirmationCode));

    public static ConfirmationRequest BuildSignedCancelConfirmation(Act act, string displayNumber) => new(
        SignedCancelConfirmationCode,
        "Отмена подписанного акта",
        $"Акт {(string.IsNullOrWhiteSpace(displayNumber) ? act.Id.ToString("N")[..8] : "№ " + displayNumber)} имеет статус «Подписан».\n\n" +
        "Прежняя подписанная редакция и исторические комплекты сохранятся, но новый выпуск этого акта будет запрещён.\n\n" +
        "Отменить подписанный акт?",
        act.Id,
        StateFingerprint(act, SignedCancelConfirmationCode));

    public static ConfirmationRequest BuildReopenConfirmation(Act act, string displayNumber) => new(
        CancelledReopenConfirmationCode,
        "Повторное открытие отменённого акта",
        $"Вернуть отменённый акт {(string.IsNullOrWhiteSpace(displayNumber) ? act.Id.ToString("N")[..8] : "№ " + displayNumber)} в статус «Черновик»?\n\n" +
        "История прежних выпусков, подписаний и отмены сохранится. Акт не станет автоматически подписанным.",
        act.Id,
        StateFingerprint(act, CancelledReopenConfirmationCode));

    /// <summary>Начать корректировку подписанного акта: сохраняет предыдущее подписание, увеличивает редакцию и переводит в Черновик.</summary>
    public static CommandResult<ActCorrectionRecord> BeginSignedCorrection(
        Act act,
        string displayNumber,
        string? confirmationToken = null,
        string reason = "",
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(act);
        if (act.Status != ActStatus.Signed)
        {
            return CommandResult<ActCorrectionRecord>.Blocked(
                "lifecycle.correction.not_signed",
                "Корректировка подписанной редакции применима только к акту в статусе «Подписан».",
                entityId: act.Id,
                field: nameof(Act.Status));
        }

        string expected = StateFingerprint(act, SignedEditConfirmationCode);
        if (!string.Equals(confirmationToken, expected, StringComparison.Ordinal))
        {
            return CommandResult<ActCorrectionRecord>.NeedsConfirmation(
                BuildSignedEditConfirmation(act, displayNumber),
                [new CommandDiagnostic(SignedEditConfirmationCode, DiagnosticSeverity.Warning, "Act", act.Id, nameof(Act.Status),
                    "Требуется подтверждение редактирования подписанного акта.")]);
        }

        var timestamp = now ?? DateTimeOffset.UtcNow;
        string before = SnapshotJson.Write(act.CloneSnapshot());

        var previousSigning = EnsureSignedRecordPreserved(act, displayNumber);
        int fromRevision = act.Lifecycle.RevisionNumber;
        int toRevision = fromRevision + 1;
        var correction = new ActCorrectionRecord(
            Guid.NewGuid(),
            timestamp,
            fromRevision,
            toRevision,
            ActStatus.Signed,
            previousSigning,
            act.Lifecycle.CurrentRelease,
            reason?.Trim() ?? string.Empty);

        act.Lifecycle.RevisionNumber = toRevision;
        act.Lifecycle.IsInheritedSignedState = false;
        act.Lifecycle.CurrentSigning = null;
        act.Lifecycle.ActiveCorrection = correction;
        act.Lifecycle.Corrections.Add(correction);
        act.Status = ActStatus.Draft;
        act.UpdatedAt = timestamp;

        string after = SnapshotJson.Write(act.CloneSnapshot());
        return CommandResult<ActCorrectionRecord>.Success(
            correction,
            [new CommandDiagnostic("lifecycle.correction.started", DiagnosticSeverity.Info, "Act", act.Id, nameof(Act.Status),
                $"Начата корректировка подписанного акта: редакция {fromRevision} сохранена в истории, открыта рабочая редакция {toRevision} (Черновик).")],
            new OperationRecord(Guid.NewGuid(), "act.begin_correction", "Корректировка подписанного акта", IsReversible: false, [act.Id], before, after));
    }

    /// <summary>Управляемый переход статуса акта по утверждённой матрице жизненного цикла.</summary>
    public static CommandResult<ActStatus> TransitionStatus(
        Act act,
        ActStatus target,
        string displayNumber,
        Func<Act, bool> hasCurrentFinalRelease,
        Func<Act, IReadOnlyList<CommandDiagnostic>> checkFinalReadiness,
        string? confirmationToken = null,
        string reason = "",
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(act);
        if (act.Status == target)
        {
            return CommandResult<ActStatus>.Success(target);
        }

        var timestamp = now ?? DateTimeOffset.UtcNow;
        string before = SnapshotJson.Write(act.CloneSnapshot());

        switch (act.Status, target)
        {
            case (ActStatus.Draft, ActStatus.Ready):
            {
                var readiness = checkFinalReadiness(act);
                var warnings = readiness
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d with { Severity = DiagnosticSeverity.Warning })
                    .ToList();
                act.Status = ActStatus.Ready;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Ready,
                    warnings,
                    new OperationRecord(Guid.NewGuid(), "act.change_status", "Статус «Готов»", IsReversible: true, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            case (ActStatus.Ready, ActStatus.Draft):
            {
                act.Status = ActStatus.Draft;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Draft,
                    [],
                    new OperationRecord(Guid.NewGuid(), "act.change_status", "Статус «Черновик»", IsReversible: true, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            case (ActStatus.Draft or ActStatus.Ready, ActStatus.Signed):
            {
                var readiness = checkFinalReadiness(act);
                var errors = readiness.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                if (!hasCurrentFinalRelease(act))
                {
                    errors.Insert(0, new CommandDiagnostic(
                        act.Lifecycle.HasOfficialRelease ? "lifecycle.sign.stale_release" : "lifecycle.sign.requires_final_release",
                        DiagnosticSeverity.Error,
                        "Act",
                        act.Id,
                        nameof(Act.Status),
                        act.Lifecycle.HasOfficialRelease
                            ? "Данные акта или файлы комплекта изменились после последнего официального выпуска. Перед регистрацией подписания выполните новый окончательный выпуск."
                            : "Регистрация подписания возможна только после официального окончательного выпуска акта."));
                }

                if (errors.Count > 0)
                {
                    return CommandResult<ActStatus>.Blocked(errors);
                }

                var release = act.Lifecycle.CurrentRelease!;
                var signing = new ActSigningRecord(
                    Guid.NewGuid(),
                    timestamp,
                    act.Lifecycle.RevisionNumber,
                    release.InputVersionId,
                    release.ReleaseId,
                    displayNumber,
                    reason?.Trim() ?? string.Empty,
                    IsInherited: false);
                act.Lifecycle.IsInheritedSignedState = false;
                act.Lifecycle.CurrentSigning = signing;
                act.Lifecycle.SignedHistory.Add(signing);
                act.Lifecycle.ActiveCorrection = null;
                act.Status = ActStatus.Signed;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Signed,
                    [new CommandDiagnostic("lifecycle.signed", DiagnosticSeverity.Info, "Act", act.Id, nameof(Act.Status),
                        $"Зарегистрировано подписание редакции {signing.RevisionNumber}.")],
                    new OperationRecord(Guid.NewGuid(), "act.register_signing", "Регистрация подписания акта", IsReversible: false, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            case (ActStatus.Signed, ActStatus.Draft):
            {
                var correction = BeginSignedCorrection(act, displayNumber, confirmationToken, reason, timestamp);
                return correction.Status switch
                {
                    CommandStatus.Succeeded => CommandResult<ActStatus>.Success(ActStatus.Draft, correction.Diagnostics, correction.Operation),
                    CommandStatus.ConfirmationRequired => CommandResult<ActStatus>.NeedsConfirmation(correction.Confirmation!, correction.Diagnostics),
                    CommandStatus.Conflict => new CommandResult<ActStatus>(CommandStatus.Conflict, default, correction.Diagnostics),
                    _ => CommandResult<ActStatus>.Blocked(correction.Diagnostics),
                };
            }

            case (ActStatus.Signed, ActStatus.Ready):
                return CommandResult<ActStatus>.Blocked(
                    "lifecycle.transition.invalid",
                    "Нельзя перевести подписанный акт напрямую в «Готов». Сначала подтвердите корректировку и переведите его в «Черновик».",
                    entityId: act.Id,
                    field: nameof(Act.Status));

            case (ActStatus.Signed, ActStatus.Cancelled):
            {
                string expected = StateFingerprint(act, SignedCancelConfirmationCode);
                if (!string.Equals(confirmationToken, expected, StringComparison.Ordinal))
                {
                    return CommandResult<ActStatus>.NeedsConfirmation(
                        BuildSignedCancelConfirmation(act, displayNumber),
                        [new CommandDiagnostic(SignedCancelConfirmationCode, DiagnosticSeverity.Warning, "Act", act.Id, nameof(Act.Status),
                            "Требуется подтверждение отмены подписанного акта.")]);
                }

                var previousSigning = EnsureSignedRecordPreserved(act, displayNumber);
                var cancellation = new ActCancellationRecord(
                    Guid.NewGuid(),
                    timestamp,
                    ActStatus.Signed,
                    previousSigning,
                    act.Lifecycle.CurrentRelease,
                    reason?.Trim() ?? string.Empty);
                act.Lifecycle.IsInheritedSignedState = false;
                act.Lifecycle.CurrentSigning = null;
                act.Lifecycle.ActiveCorrection = null;
                act.Lifecycle.Cancellations.Add(cancellation);
                act.Status = ActStatus.Cancelled;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Cancelled,
                    [new CommandDiagnostic("lifecycle.cancelled", DiagnosticSeverity.Info, "Act", act.Id, nameof(Act.Status),
                        "Подписанный акт отменён. Исторические редакции и комплекты сохранены.")],
                    new OperationRecord(Guid.NewGuid(), "act.cancel", "Отмена подписанного акта", IsReversible: false, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            case (ActStatus.Draft or ActStatus.Ready, ActStatus.Cancelled):
            {
                var previousStatus = act.Status;
                var cancellation = new ActCancellationRecord(
                    Guid.NewGuid(),
                    timestamp,
                    previousStatus,
                    act.Lifecycle.CurrentSigning,
                    act.Lifecycle.CurrentRelease,
                    reason?.Trim() ?? string.Empty);
                act.Lifecycle.ActiveCorrection = null;
                act.Lifecycle.Cancellations.Add(cancellation);
                act.Status = ActStatus.Cancelled;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Cancelled,
                    [new CommandDiagnostic("lifecycle.cancelled", DiagnosticSeverity.Info, "Act", act.Id, nameof(Act.Status),
                        "Акт отменён. Новый окончательный выпуск запрещён; исторические редакции сохранены.")],
                    new OperationRecord(Guid.NewGuid(), "act.cancel", "Отмена акта", IsReversible: true, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            case (ActStatus.Cancelled, ActStatus.Draft):
            {
                string expected = StateFingerprint(act, CancelledReopenConfirmationCode);
                if (!string.Equals(confirmationToken, expected, StringComparison.Ordinal))
                {
                    return CommandResult<ActStatus>.NeedsConfirmation(
                        BuildReopenConfirmation(act, displayNumber),
                        [new CommandDiagnostic(CancelledReopenConfirmationCode, DiagnosticSeverity.Warning, "Act", act.Id, nameof(Act.Status),
                            "Требуется подтверждение повторного открытия отменённого акта.")]);
                }

                if (act.Lifecycle.Cancellations.Count > 0)
                {
                    int last = act.Lifecycle.Cancellations.Count - 1;
                    act.Lifecycle.Cancellations[last] = act.Lifecycle.Cancellations[last] with { ReopenedAt = timestamp };
                }
                else
                {
                    act.Lifecycle.Cancellations.Add(new ActCancellationRecord(
                        Guid.NewGuid(), timestamp, ActStatus.Cancelled, null, act.Lifecycle.CurrentRelease, "Повторно открыт", timestamp));
                }

                act.Lifecycle.CurrentSigning = null;
                act.Lifecycle.ActiveCorrection = null;
                act.Status = ActStatus.Draft;
                act.UpdatedAt = timestamp;
                return CommandResult<ActStatus>.Success(
                    ActStatus.Draft,
                    [new CommandDiagnostic("lifecycle.reopened", DiagnosticSeverity.Info, "Act", act.Id, nameof(Act.Status),
                        "Отменённый акт возвращён в «Черновик». История прежних выпусков и отмен сохранена.")],
                    new OperationRecord(Guid.NewGuid(), "act.reopen", "Повторное открытие отменённого акта", IsReversible: false, [act.Id], before, SnapshotJson.Write(act.CloneSnapshot())));
            }

            default:
                return CommandResult<ActStatus>.Blocked(
                    "lifecycle.transition.invalid",
                    $"Переход из статуса «{ActStatuses.Title(act.Status)}» в «{ActStatuses.Title(target)}» недопустим.",
                    entityId: act.Id,
                    field: nameof(Act.Status));
        }
    }

    /// <summary>
    /// Авторитетная проверка допустимости мутации акта относительно сохранённого состояния БД на границе сохранения (D-03, D-06).
    /// </summary>
    public static IReadOnlyList<CommandDiagnostic> ValidateMutation(
        Act? saved,
        Act current,
        Func<Act, bool> hasCurrentFinalRelease,
        Func<Act, IReadOnlyList<CommandDiagnostic>> checkFinalReadiness,
        Func<string, int, bool> hasConfirmedTransition)
        => ValidateMutation(saved, current, hasCurrentFinalRelease, checkFinalReadiness,
            (code, rev, _) => hasConfirmedTransition(code, rev));

    /// <summary>
    /// Авторитетная проверка допустимости мутации акта относительно сохранённого состояния БД на границе сохранения (D-03, D-06),
    /// включая точную привязку подтверждения к идентификатору созданной записи жизненного цикла.
    /// </summary>
    public static IReadOnlyList<CommandDiagnostic> ValidateMutation(
        Act? saved,
        Act current,
        Func<Act, bool> hasCurrentFinalRelease,
        Func<Act, IReadOnlyList<CommandDiagnostic>> checkFinalReadiness,
        Func<string, int, Guid?, bool> hasConfirmedTransition)
    {
        ArgumentNullException.ThrowIfNull(current);
        var diagnostics = new List<CommandDiagnostic>();
        void Error(string code, string message, string? field = null)
            => diagnostics.Add(new CommandDiagnostic(code, DiagnosticSeverity.Error, "Act", current.Id, field, message));

        if (saved is null)
        {
            if (current.Lifecycle.RevisionNumber != 1)
                Error("lifecycle.save.invalid_initial_revision", "Новый несохранённый акт должен иметь номер редакции 1.", nameof(Act.Lifecycle));
            if (current.Status == ActStatus.Signed)
                Error("lifecycle.save.signed_without_release", "Нельзя сохранить новый акт в статусе «Подписан» без предварительного официального выпуска.", nameof(Act.Status));
            if (current.Lifecycle.CurrentRelease is not null || current.Lifecycle.ReleaseHistory.Count > 0)
                Error("lifecycle.save.forged_release", "Официальный выпуск может фиксироваться только конвейером окончательного выпуска, а не сохранением набора.", nameof(Act.Lifecycle));
            if (current.Lifecycle.CurrentSigning is not null || current.Lifecycle.SignedHistory.Count > 0 || current.Lifecycle.IsInheritedSignedState)
                Error("lifecycle.save.forged_signing", "Нельзя сохранить произвольную историю подписания для нового несохранённого акта.", nameof(Act.Lifecycle));
            if (current.Lifecycle.ActiveCorrection is not null || current.Lifecycle.Corrections.Count > 0)
                Error("lifecycle.save.forged_corrections", "Новый несохранённый акт не может содержать записи о корректировке подписанных редакций.", nameof(Act.Lifecycle));

            if (current.Status == ActStatus.Cancelled)
            {
                if (current.Lifecycle.Cancellations.Count != 1 ||
                    current.Lifecycle.Cancellations[0] is not { PreviousSigning: null, PreviousRelease: null, ReopenedAt: null } cNew ||
                    cNew.CancellationId == Guid.Empty ||
                    cNew.PreviousStatus is not (ActStatus.Draft or ActStatus.Ready))
                {
                    Error("lifecycle.save.forged_cancellations", "Отмена нового акта должна содержать единственную корректную запись об отмене черновика.", nameof(Act.Lifecycle));
                }
            }
            else if (current.Lifecycle.Cancellations.Count > 0)
            {
                bool validNewCancelReopen =
                    current.Status == ActStatus.Draft &&
                    current.Lifecycle.Cancellations.Count == 1 &&
                    current.Lifecycle.Cancellations[0] is { PreviousSigning: null, PreviousRelease: null, ReopenedAt: not null } cReopen &&
                    cReopen.CancellationId != Guid.Empty &&
                    cReopen.PreviousStatus is ActStatus.Draft or ActStatus.Ready &&
                    hasConfirmedTransition(CancelledReopenConfirmationCode, 1, cReopen.CancellationId);
                if (!validNewCancelReopen)
                    Error("lifecycle.save.forged_cancellations", "Новый несохранённый акт содержит фиктивную запись об отмене.", nameof(Act.Lifecycle));
            }
            return diagnostics;
        }

        // 1. Защита идентичности сохранённого акта.
        if (current.ObjectId != saved.ObjectId)
            Error("lifecycle.identity.object_changed", "Нельзя изменить принадлежность сохранённого акта объекту.", nameof(Act.ObjectId));
        if (current.CreatedAt != saved.CreatedAt)
            Error("lifecycle.identity.created_changed", "Нельзя изменить дату создания сохранённого акта.", nameof(Act.CreatedAt));
        if (current.LegacyId != saved.LegacyId)
            Error("lifecycle.identity.legacy_id_changed", "Нельзя произвольно изменять идентификатор наследуемой записи акта.", nameof(Act.LegacyId));
        if ((saved.Lifecycle.HasOfficialRelease || saved.Lifecycle.HasSigningHistory) &&
            !string.Equals(current.ActType, saved.ActType, StringComparison.Ordinal))
            Error("lifecycle.identity.type_changed", "Нельзя изменить вид ранее выпущенного или подписанного акта.", nameof(Act.ActType));

        // 2. Неизменность истории выпусков, подписаний, корректировок и ревизий.
        if (current.Lifecycle.RevisionNumber < saved.Lifecycle.RevisionNumber)
            Error("lifecycle.history.revision_regression", "Номер редакции акта не может уменьшаться.", nameof(Act.Lifecycle));

        if (current.Lifecycle.CurrentRelease != saved.Lifecycle.CurrentRelease ||
            !current.Lifecycle.ReleaseHistory.SequenceEqual(saved.Lifecycle.ReleaseHistory))
        {
            Error("lifecycle.history.release_tampered", "История и запись официального выпуска неизменны на границе сохранения.", nameof(Act.Lifecycle));
        }

        if (!IsPrefix(saved.Lifecycle.SignedHistory, current.Lifecycle.SignedHistory))
            Error("lifecycle.history.signing_tampered", "Нельзя удалить или изменить ранее сохранённую историю подписания акта.", nameof(Act.Lifecycle));

        if (!IsPrefix(saved.Lifecycle.Corrections, current.Lifecycle.Corrections))
            Error("lifecycle.history.corrections_tampered", "Нельзя удалить или изменить историю корректировок акта.", nameof(Act.Lifecycle));

        if (!ValidCancellationsEvolution(saved, current))
            Error("lifecycle.history.cancellations_tampered", "Нельзя удалить или подменить историю отмен акта.", nameof(Act.Lifecycle));

        bool sameContent = string.Equals(ContentFingerprint(saved), ContentFingerprint(current), StringComparison.Ordinal);

        // 3. Правила переходов из защищённых и рабочих статусов.
        switch (saved.Status)
        {
            case ActStatus.Signed:
                switch (current.Status)
                {
                    case ActStatus.Signed:
                        if (!sameContent ||
                            current.Lifecycle.RevisionNumber != saved.Lifecycle.RevisionNumber ||
                            current.Lifecycle.CurrentSigning != saved.Lifecycle.CurrentSigning ||
                            current.Lifecycle.IsInheritedSignedState != saved.Lifecycle.IsInheritedSignedState ||
                            current.Lifecycle.SignedHistory.Count != saved.Lifecycle.SignedHistory.Count ||
                            current.Lifecycle.Corrections.Count != saved.Lifecycle.Corrections.Count ||
                            current.Lifecycle.ActiveCorrection != saved.Lifecycle.ActiveCorrection ||
                            current.Lifecycle.Cancellations.Count != saved.Lifecycle.Cancellations.Count)
                        {
                            Error("lifecycle.signed.unconfirmed_edit", "Нельзя изменить подписанный акт или его историю без подтверждённой корректировки и перехода в новую рабочую редакцию.", nameof(Act.Status));
                        }
                        break;

                    case ActStatus.Draft:
                    {
                        int expectedSignedCount = saved.Lifecycle.SignedHistory.Count > 0 ? saved.Lifecycle.SignedHistory.Count : 1;
                        Guid? corrId = null;
                        bool validStructure =
                            current.Lifecycle.RevisionNumber == saved.Lifecycle.RevisionNumber + 1 &&
                            current.Lifecycle.CurrentSigning is null &&
                            !current.Lifecycle.IsInheritedSignedState &&
                            current.Lifecycle.SignedHistory.Count == expectedSignedCount &&
                            current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count &&
                            current.Lifecycle.ActiveCorrection is { } corr &&
                            corr.CorrectionId != Guid.Empty &&
                            corr.FromRevisionNumber == saved.Lifecycle.RevisionNumber &&
                            corr.ToRevisionNumber == current.Lifecycle.RevisionNumber &&
                            corr.PreviousStatus == ActStatus.Signed &&
                            corr.PreviousSigning == current.Lifecycle.SignedHistory[^1] &&
                            corr.PreviousRelease == saved.Lifecycle.CurrentRelease &&
                            current.Lifecycle.Corrections.Count == saved.Lifecycle.Corrections.Count + 1 &&
                            current.Lifecycle.Corrections[^1] == corr &&
                            (corrId = corr.CorrectionId) != Guid.Empty;
                        if (!validStructure || !hasConfirmedTransition(SignedEditConfirmationCode, saved.Lifecycle.RevisionNumber, corrId))
                        {
                            Error("lifecycle.signed.unconfirmed_edit", "Редактирование подписанного акта требует подтверждённой команды начала корректировки для актуальной редакции.", nameof(Act.Status));
                        }
                        break;
                    }

                    case ActStatus.Cancelled:
                    {
                        int expectedSignedCount = saved.Lifecycle.SignedHistory.Count > 0 ? saved.Lifecycle.SignedHistory.Count : 1;
                        Guid? cancelId = null;
                        bool validCancel =
                            sameContent &&
                            current.Lifecycle.RevisionNumber == saved.Lifecycle.RevisionNumber &&
                            current.Lifecycle.CurrentSigning is null &&
                            !current.Lifecycle.IsInheritedSignedState &&
                            current.Lifecycle.SignedHistory.Count == expectedSignedCount &&
                            current.Lifecycle.Corrections.Count == saved.Lifecycle.Corrections.Count &&
                            current.Lifecycle.ActiveCorrection is null &&
                            current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1 &&
                            current.Lifecycle.Cancellations[^1] is { PreviousStatus: ActStatus.Signed, ReopenedAt: null } cancel &&
                            cancel.CancellationId != Guid.Empty &&
                            cancel.PreviousSigning == current.Lifecycle.SignedHistory[^1] &&
                            cancel.PreviousRelease == saved.Lifecycle.CurrentRelease &&
                            (cancelId = cancel.CancellationId) != Guid.Empty;
                        if (!validCancel || !hasConfirmedTransition(SignedCancelConfirmationCode, saved.Lifecycle.RevisionNumber, cancelId))
                        {
                            Error("lifecycle.signed.unconfirmed_cancel", "Отмена подписанного акта требует подтверждения для актуальной редакции без изменения содержимого и истории.", nameof(Act.Status));
                        }
                        break;
                    }

                    default:
                        Error("lifecycle.transition.invalid", "Нельзя перевести подписанный акт напрямую в статус «Готов».", nameof(Act.Status));
                        break;
                }
                break;

            case ActStatus.Cancelled:
                switch (current.Status)
                {
                    case ActStatus.Cancelled:
                        if (!sameContent ||
                            current.Lifecycle.RevisionNumber != saved.Lifecycle.RevisionNumber ||
                            current.Lifecycle.CurrentSigning != saved.Lifecycle.CurrentSigning ||
                            current.Lifecycle.IsInheritedSignedState != saved.Lifecycle.IsInheritedSignedState ||
                            current.Lifecycle.SignedHistory.Count != saved.Lifecycle.SignedHistory.Count ||
                            current.Lifecycle.Corrections.Count != saved.Lifecycle.Corrections.Count ||
                            current.Lifecycle.ActiveCorrection != saved.Lifecycle.ActiveCorrection ||
                            current.Lifecycle.Cancellations.Count != saved.Lifecycle.Cancellations.Count)
                        {
                            Error("lifecycle.cancelled.immutable", "Отменённый акт и его история защищены от изменений. Сначала подтвердите повторное открытие.", nameof(Act.Status));
                        }
                        break;

                    case ActStatus.Draft:
                    {
                        Guid? reopenId = null;
                        bool hasReopenStamp = saved.Lifecycle.Cancellations.Count == 0
                            ? current.Lifecycle.Cancellations.Count == 1 &&
                              current.Lifecycle.Cancellations[0] is { ReopenedAt: not null } r0 &&
                              r0.CancellationId != Guid.Empty &&
                              (reopenId = r0.CancellationId) != Guid.Empty
                            : current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count &&
                              saved.Lifecycle.Cancellations[^1].ReopenedAt is null &&
                              current.Lifecycle.Cancellations[^1] is { ReopenedAt: not null } rLast &&
                              rLast.CancellationId != Guid.Empty &&
                              (reopenId = rLast.CancellationId) != Guid.Empty;
                        bool validReopenInvariants =
                            current.Lifecycle.RevisionNumber == saved.Lifecycle.RevisionNumber &&
                            current.Lifecycle.CurrentSigning is null &&
                            !current.Lifecycle.IsInheritedSignedState &&
                            current.Lifecycle.SignedHistory.Count == saved.Lifecycle.SignedHistory.Count &&
                            current.Lifecycle.Corrections.Count == saved.Lifecycle.Corrections.Count &&
                            current.Lifecycle.ActiveCorrection is null;
                        if (!hasReopenStamp || !validReopenInvariants || !hasConfirmedTransition(CancelledReopenConfirmationCode, saved.Lifecycle.RevisionNumber, reopenId))
                        {
                            Error("lifecycle.cancelled.unconfirmed_reopen", "Восстановление отменённого акта требует явного подтверждения для актуальной редакции без подмены истории.", nameof(Act.Status));
                        }
                        break;
                    }

                    default:
                        Error("lifecycle.transition.invalid", "Отменённый акт может быть возвращён только в статус «Черновик» после подтверждения.", nameof(Act.Status));
                        break;
                }
                break;

            case ActStatus.Draft or ActStatus.Ready:
                if (current.Status == ActStatus.Signed)
                {
                    var readinessErrors = checkFinalReadiness(current).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                    diagnostics.AddRange(readinessErrors);
                    if (!hasCurrentFinalRelease(current))
                    {
                        Error("lifecycle.sign.requires_final_release",
                            "Нельзя сохранить статус «Подписан» без актуального проверенного официального выпуска этой редакции.",
                            nameof(Act.Status));
                    }
                    else if (current.Lifecycle.RevisionNumber != saved.Lifecycle.RevisionNumber ||
                             current.Lifecycle.IsInheritedSignedState ||
                             current.Lifecycle.Corrections.Count != saved.Lifecycle.Corrections.Count ||
                             current.Lifecycle.ActiveCorrection is not null ||
                             current.Lifecycle.Cancellations.Count != saved.Lifecycle.Cancellations.Count ||
                             current.Lifecycle.CurrentRelease is not { } release ||
                             current.Lifecycle.CurrentSigning is not { } signing ||
                             signing.SigningId == Guid.Empty ||
                             signing.IsInherited ||
                             signing.SignedAt is null ||
                             signing.ReleaseId != release.ReleaseId ||
                             signing.InputVersionId != release.InputVersionId ||
                             signing.RevisionNumber != current.Lifecycle.RevisionNumber ||
                             current.Lifecycle.SignedHistory.Count != saved.Lifecycle.SignedHistory.Count + 1 ||
                             current.Lifecycle.SignedHistory[^1] != signing)
                    {
                        Error("lifecycle.sign.invalid_record",
                            "Регистрация подписания должна ссылаться на актуальный официальный выпуск и рабочую редакцию акта без сторонних изменений истории.",
                            nameof(Act.Lifecycle));
                    }
                }
                else if (current.Status == ActStatus.Draft &&
                         current.Lifecycle.SignedHistory.Count == saved.Lifecycle.SignedHistory.Count + 1)
                {
                    // Допустимый составной переход в одной рабочей сессии:
                    // Ready/Draft (с актуальным выпуском) -> RegisterActSigning -> подтверждённый BeginSignedCorrection -> Draft (ред. +1).
                    bool savedWasSignable =
                        checkFinalReadiness(saved).All(d => d.Severity != DiagnosticSeverity.Error) &&
                        hasCurrentFinalRelease(saved) &&
                        saved.Lifecycle.CurrentRelease is not null;
                    var signing = current.Lifecycle.SignedHistory[^1];
                    Guid? corrId = null;
                    bool validCompoundCorrection =
                        savedWasSignable &&
                        signing.SigningId != Guid.Empty &&
                        !signing.IsInherited &&
                        signing.SignedAt is not null &&
                        signing.ReleaseId == saved.Lifecycle.CurrentRelease!.ReleaseId &&
                        signing.InputVersionId == saved.Lifecycle.CurrentRelease.InputVersionId &&
                        signing.RevisionNumber == saved.Lifecycle.RevisionNumber &&
                        current.Lifecycle.CurrentSigning is null &&
                        !current.Lifecycle.IsInheritedSignedState &&
                        current.Lifecycle.RevisionNumber == saved.Lifecycle.RevisionNumber + 1 &&
                        current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count &&
                        current.Lifecycle.ActiveCorrection is { } corr &&
                        corr.CorrectionId != Guid.Empty &&
                        corr.FromRevisionNumber == saved.Lifecycle.RevisionNumber &&
                        corr.ToRevisionNumber == current.Lifecycle.RevisionNumber &&
                        corr.PreviousStatus == ActStatus.Signed &&
                        corr.PreviousSigning == signing &&
                        corr.PreviousRelease == saved.Lifecycle.CurrentRelease &&
                        current.Lifecycle.Corrections.Count == saved.Lifecycle.Corrections.Count + 1 &&
                        current.Lifecycle.Corrections[^1] == corr &&
                        (corrId = corr.CorrectionId) != Guid.Empty &&
                        hasConfirmedTransition(SignedEditConfirmationCode, saved.Lifecycle.RevisionNumber, corrId);
                    if (!validCompoundCorrection)
                    {
                        Error("lifecycle.history.signing_tampered",
                            "Составной переход подписания и корректировки требует актуального официального выпуска исходной редакции и подтверждения пользователя.",
                            nameof(Act.Lifecycle));
                    }
                }
                else if (current.Status == ActStatus.Cancelled)
                {
                    if (current.Lifecycle.SignedHistory.Count == saved.Lifecycle.SignedHistory.Count + 1)
                    {
                        // Составной переход в памяти: Ready/Draft (с актуальным выпуском) -> RegisterActSigning -> подтверждённая отмена подписанного акта.
                        bool savedWasSignable =
                            sameContent &&
                            checkFinalReadiness(saved).All(d => d.Severity != DiagnosticSeverity.Error) &&
                            hasCurrentFinalRelease(saved) &&
                            saved.Lifecycle.CurrentRelease is not null;
                        var signing = current.Lifecycle.SignedHistory[^1];
                        Guid? cancelId = null;
                        bool validCompoundSignedCancel =
                            savedWasSignable &&
                            signing.SigningId != Guid.Empty &&
                            !signing.IsInherited &&
                            signing.SignedAt is not null &&
                            signing.ReleaseId == saved.Lifecycle.CurrentRelease!.ReleaseId &&
                            signing.InputVersionId == saved.Lifecycle.CurrentRelease.InputVersionId &&
                            signing.RevisionNumber == saved.Lifecycle.RevisionNumber &&
                            current.Lifecycle.CurrentSigning is null &&
                            !current.Lifecycle.IsInheritedSignedState &&
                            current.Lifecycle.RevisionNumber == saved.Lifecycle.RevisionNumber &&
                            current.Lifecycle.Corrections.Count == saved.Lifecycle.Corrections.Count &&
                            current.Lifecycle.ActiveCorrection is null &&
                            current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1 &&
                            current.Lifecycle.Cancellations[^1] is { PreviousStatus: ActStatus.Signed, ReopenedAt: null } cancel &&
                            cancel.CancellationId != Guid.Empty &&
                            cancel.PreviousSigning == signing &&
                            cancel.PreviousRelease == saved.Lifecycle.CurrentRelease &&
                            (cancelId = cancel.CancellationId) != Guid.Empty &&
                            hasConfirmedTransition(SignedCancelConfirmationCode, saved.Lifecycle.RevisionNumber, cancelId);
                        if (!validCompoundSignedCancel)
                        {
                            Error("lifecycle.signed.unconfirmed_cancel",
                                "Отмена подписанного в сеансе акта требует актуального официального выпуска и подтверждения отмены.",
                                nameof(Act.Lifecycle));
                        }
                    }
                    else if (current.Lifecycle.RevisionNumber != saved.Lifecycle.RevisionNumber ||
                             current.Lifecycle.CurrentSigning is not null ||
                             current.Lifecycle.SignedHistory.Count != saved.Lifecycle.SignedHistory.Count ||
                             current.Lifecycle.IsInheritedSignedState ||
                             current.Lifecycle.Corrections.Count != saved.Lifecycle.Corrections.Count ||
                             current.Lifecycle.ActiveCorrection is not null ||
                             current.Lifecycle.Cancellations.Count != saved.Lifecycle.Cancellations.Count + 1 ||
                             current.Lifecycle.Cancellations[^1] is not { ReopenedAt: null } directCancel ||
                             directCancel.CancellationId == Guid.Empty ||
                             directCancel.PreviousStatus != saved.Status ||
                             directCancel.PreviousSigning is not null ||
                             directCancel.PreviousRelease != saved.Lifecycle.CurrentRelease)
                    {
                        Error("lifecycle.cancel.invalid_record", "Переход в статус «Отменён» должен фиксировать корректную запись об отмене без сторонних изменений истории.", nameof(Act.Lifecycle));
                    }
                }
                else
                {
                    if (current.Lifecycle.RevisionNumber != saved.Lifecycle.RevisionNumber)
                    {
                        Error("lifecycle.history.revision_tampered",
                            "Произвольное изменение номера редакции акта без подтверждённой корректировки подписанной редакции запрещено.",
                            nameof(Act.Lifecycle));
                    }
                    if (current.Lifecycle.CurrentSigning is not null ||
                        current.Lifecycle.SignedHistory.Count != saved.Lifecycle.SignedHistory.Count ||
                        current.Lifecycle.IsInheritedSignedState)
                    {
                        Error("lifecycle.history.signing_tampered",
                            "Нельзя добавить запись о подписании без перевода акта в статус «Подписан».",
                            nameof(Act.Lifecycle));
                    }
                    if (current.Lifecycle.Corrections.Count != saved.Lifecycle.Corrections.Count ||
                        current.Lifecycle.ActiveCorrection != saved.Lifecycle.ActiveCorrection)
                    {
                        Error("lifecycle.history.corrections_tampered",
                            "Нельзя добавить фиктивную запись о корректировке без подтверждённой корректировки подписанного акта.",
                            nameof(Act.Lifecycle));
                    }
                    if (current.Lifecycle.Cancellations.Count != saved.Lifecycle.Cancellations.Count)
                    {
                        bool validInSessionCancelReopen =
                            current.Status == ActStatus.Draft &&
                            current.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1 &&
                            current.Lifecycle.Cancellations[^1] is { ReopenedAt: not null } c &&
                            c.CancellationId != Guid.Empty &&
                            c.PreviousStatus is ActStatus.Draft or ActStatus.Ready &&
                            c.PreviousSigning is null &&
                            c.PreviousRelease == saved.Lifecycle.CurrentRelease &&
                            hasConfirmedTransition(CancelledReopenConfirmationCode, saved.Lifecycle.RevisionNumber, c.CancellationId);
                        if (!validInSessionCancelReopen)
                        {
                            Error("lifecycle.history.cancellations_tampered",
                                "Нельзя добавить фиктивную запись об отмене без перевода акта в статус «Отменён».",
                                nameof(Act.Lifecycle));
                        }
                    }
                }
                break;
        }

        return diagnostics;
    }

    private static bool IsPrefix<T>(IReadOnlyList<T> prefix, IReadOnlyList<T> full)
    {
        if (full.Count < prefix.Count) return false;
        for (int i = 0; i < prefix.Count; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(prefix[i], full[i]))
                return false;
        }
        return true;
    }

    private static bool ValidCancellationsEvolution(Act saved, Act current)
    {
        var oldList = saved.Lifecycle.Cancellations;
        var newList = current.Lifecycle.Cancellations;
        if (newList.Count < oldList.Count) return false;
        for (int i = 0; i < oldList.Count; i++)
        {
            var oldItem = oldList[i];
            var newItem = newList[i];
            if (i == oldList.Count - 1 && saved.Status == ActStatus.Cancelled && oldItem.ReopenedAt is null && newItem.ReopenedAt is not null)
            {
                if ((newItem with { ReopenedAt = null }) != oldItem)
                    return false;
                continue;
            }

            if (oldItem != newItem)
                return false;
        }
        return true;
    }

    private static ActSigningRecord EnsureSignedRecordPreserved(Act act, string displayNumber)
    {
        if (act.Lifecycle.CurrentSigning is { } existing)
        {
            if (act.Lifecycle.SignedHistory.All(s => s.SigningId != existing.SigningId))
                act.Lifecycle.SignedHistory.Add(existing);
            return existing;
        }

        if (act.Lifecycle.SignedHistory.Count > 0)
            return act.Lifecycle.SignedHistory[^1];

        // Наследованное состояние из схемы <= 14: не выдумываем отсутствующую дату подписания (SignedAt = null, IsInherited = true).
        var inherited = new ActSigningRecord(
            Guid.NewGuid(),
            SignedAt: null,
            act.Lifecycle.RevisionNumber,
            act.Lifecycle.CurrentRelease?.InputVersionId,
            act.Lifecycle.CurrentRelease?.ReleaseId,
            displayNumber,
            "Наследованное состояние подписания (схема <= 14)",
            IsInherited: true);
        act.Lifecycle.SignedHistory.Add(inherited);
        return inherited;
    }
}
