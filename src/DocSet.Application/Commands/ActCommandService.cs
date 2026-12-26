using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Commands;

/// <summary>Результат сохранения рабочего набора через единый прикладной слой.</summary>
public sealed record SaveWorkingSetOutcome(int ActsUpserted, int ActsDeleted, int LibraryRecordsSaved, long NewObjectRevision);

/// <summary>
/// Единый прикладной сервис операций над актами и рабочим набором (D.1–D.9, D.1 стабилизация D-01..D-09).
/// Используется Desktop и пригоден для прямого тестирования и будущей автоматизации (MCP/ИИ/AutoCAD)
/// без зависимостей от WPF и SQLite.
/// </summary>
public sealed class ActCommandService(ObjectSession session, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<(Guid ActId, string ActionCode), ConfirmedDraftOperation> _confirmedOperations = [];
    private readonly Dictionary<Guid, (string Token, string State, long Revision)> _correctionRequests = [];
    private readonly object _confirmLock = new();

    public CommandResult<Act> CreateAct(ObjectCatalog? catalog = null)
    {
        var activeCatalog = catalog ?? session.Catalog;
        var site = activeCatalog.Site;
        var now = _clock();
        var act = new Act
        {
            ObjectId = site.Id,
            ActType = ActTypes.Aosr,
            Copies = site.Settings.DefaultCopies,
            NumberSuffix = site.Settings.DefaultSuffix,
            Status = ActStatus.Draft,
            MarkedForGeneration = false,
            CreatedAt = now,
            UpdatedAt = now,
            Lifecycle = new ActLifecycleState(),
        };
        foreach (var (role, assignment) in site.Settings.DefaultSignatories)
        {
            if (activeCatalog.Assignment(assignment) is not null)
                act.Signatories[role] = assignment;
        }

        return CommandResult<Act>.Success(
            act,
            operation: new OperationRecord(Guid.NewGuid(), "act.create", "Создание акта", IsReversible: true, [act.Id],
                AfterSnapshotJson: SnapshotJson.Write(act.CloneSnapshot())));
    }

    /// <summary>
    /// Безопасное копирование одного или нескольких актов (D.2).
    /// Согласованно проверяет весь выбранный набор до создания копий — частичное создание при ошибке исключено.
    /// </summary>
    public CommandResult<IReadOnlyList<Act>> CopyActs(
        IReadOnlyList<Act> sources,
        ActCopyOptions? options = null,
        ObjectCatalog? catalog = null)
    {
        if (sources is null || sources.Count == 0)
            return CommandResult<IReadOnlyList<Act>>.Blocked("act.copy.empty_selection", "Не выбраны акты для копирования.");

        var activeCatalog = catalog ?? session.Catalog;
        var diagnostics = new List<CommandDiagnostic>();
        var seen = new HashSet<Guid>();
        foreach (var source in sources)
        {
            if (source is null)
            {
                diagnostics.Add(new CommandDiagnostic("act.copy.null_source", DiagnosticSeverity.Error, "Act", null, null, "Выбрана пустая запись акта."));
                continue;
            }
            if (!seen.Add(source.Id))
            {
                diagnostics.Add(new CommandDiagnostic("act.copy.duplicate_source", DiagnosticSeverity.Error, "Act", source.Id, null, "Один и тот же акт указан в списке копирования дважды."));
                continue;
            }
            if (!BelongsToCatalogObject(source, activeCatalog))
            {
                diagnostics.Add(new CommandDiagnostic("act.object.mismatch", DiagnosticSeverity.Error, "Act", source.Id, nameof(Act.ObjectId),
                    "Нельзя скопировать акт другого объекта."));
            }
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return CommandResult<IReadOnlyList<Act>>.Blocked(diagnostics);

        var effective = (options ?? ActCopyOptions.Full).Normalized();
        var now = _clock();
        var copies = sources.Select(source => source.Copy(effective, activeCatalog, now)).ToArray();

        if (!effective.Materials && (options?.MaterialDocuments == true))
        {
            diagnostics.Add(new CommandDiagnostic("act.copy.material_documents_skipped", DiagnosticSeverity.Info, "Act", null, nameof(Act.Materials),
                "Документы материалов не скопированы, так как копирование материалов отключено."));
        }

        return CommandResult<IReadOnlyList<Act>>.Success(
            copies,
            diagnostics,
            new OperationRecord(
                Guid.NewGuid(),
                "act.copy",
                copies.Length == 1 ? "Копирование акта" : $"Копирование {copies.Length} актов",
                IsReversible: true,
                copies.Select(c => c.Id).ToArray(),
                AfterSnapshotJson: SnapshotJson.Write(copies.Select(c => c.CloneSnapshot()).ToArray())));
    }

    /// <summary>Начать корректировку подписанного акта с проверкой актуальности подтверждения (D.5).</summary>
    public CommandResult<ActCorrectionRecord> BeginSignedCorrection(
        Act act,
        string? confirmationToken = null,
        string reason = "",
        ObjectCatalog? catalog = null)
    {
        var activeCatalog = catalog ?? session.Catalog;
        if (!BelongsToCatalogObject(act, activeCatalog))
            return CommandResult<ActCorrectionRecord>.Blocked("act.object.mismatch", "Акт принадлежит другому объекту.", entityId: act.Id);

        int baseRevision = act.Lifecycle.RevisionNumber;
        string preFingerprint = ActLifecycleRules.StateFingerprint(act, ActLifecycleRules.SignedEditConfirmationCode);
        string display = ActNumbering.FinalNumber(act, activeCatalog.Site.Settings.NumberMask);
        CommandResult<ActCorrectionRecord> result;
        lock (_confirmLock)
        {
            bool matches = confirmationToken is not null &&
                _correctionRequests.TryGetValue(act.Id, out var request) &&
                request == (confirmationToken, preFingerprint, session.Repository.ExpectedRevision);
            result = ActLifecycleRules.BeginSignedCorrection(act, display, matches ? preFingerprint : null, reason, _clock());
            if (result.Confirmation is { } confirmation)
            {
                string token = Guid.NewGuid().ToString("N");
                _correctionRequests[act.Id] = (token, preFingerprint, session.Repository.ExpectedRevision);
                return result with { Confirmation = confirmation with { Fingerprint = token } };
            }
            _correctionRequests.Remove(act.Id);
        }
        if (result.IsSuccess && act.Lifecycle.ActiveCorrection is { } corr && result.Operation is { } op)
        {
            RecordConfirmedOperation(new ConfirmedDraftOperation(
                op.OperationId,
                op.OperationKind,
                ActLifecycleRules.SignedEditConfirmationCode,
                act.Id,
                baseRevision,
                session.Repository.ExpectedRevision,
                preFingerprint,
                corr.CorrectionId,
                corr.StartedAt));
        }
        return result;
    }

    /// <summary>Отменить начатую в сеансе корректировку после отмены её правок.</summary>
    public bool UndoSignedCorrection(Act act, Guid operationId, string expectedWorkingState)
    {
        lock (_confirmLock)
        {
            var key = (act.Id, ActLifecycleRules.SignedEditConfirmationCode);
            if (!_confirmedOperations.TryGetValue(key, out var operation) ||
                operation.OperationId != operationId ||
                operation.ObjectRevision != session.Repository.ExpectedRevision ||
                operation.LifecycleRecordId != act.Lifecycle.ActiveCorrection?.CorrectionId ||
                ActLifecycleRules.StateFingerprint(act) != expectedWorkingState)
                return false;

            var saved = session.Repository.LoadActs().SingleOrDefault(item => item.Id == act.Id);
            if (saved is null || saved.Status != ActStatus.Signed || saved.ObjectId != act.ObjectId ||
                ActLifecycleRules.StateFingerprint(saved, key.Item2) != operation.ConfirmationFingerprint ||
                ActLifecycleRules.ContentFingerprint(saved) != ActLifecycleRules.ContentFingerprint(act))
                return false;

            act.Status = saved.Status;
            act.Lifecycle = saved.Lifecycle.Copy();
            act.UpdatedAt = saved.UpdatedAt;
            _confirmedOperations.Remove(key);
            _correctionRequests.Remove(act.Id);
            return true;
        }
    }

    public void CancelCorrectionRequest(Guid actId)
    {
        lock (_confirmLock)
            _correctionRequests.Remove(actId);
    }

    /// <summary>Редактирование реквизитов или связей акта с единой защитой подписанной редакции и запретом правки отменённых актов (D.1, D.5, D-03).</summary>
    public CommandResult<Act> EditAct(
        Act act,
        Action<Act> mutate,
        string description,
        string? confirmationToken = null,
        string correctionReason = "",
        ObjectCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(mutate);
        var activeCatalog = catalog ?? session.Catalog;
        if (!BelongsToCatalogObject(act, activeCatalog))
            return CommandResult<Act>.Blocked("act.object.mismatch", "Акт принадлежит другому объекту.", entityId: act.Id);

        if (act.Status == ActStatus.Cancelled)
        {
            return CommandResult<Act>.Blocked(
                "lifecycle.cancelled.immutable",
                "Отменённый акт защищён от редактирования. Сначала верните его в статус «Черновик».",
                entityId: act.Id,
                field: nameof(Act.Status));
        }

        var preCorrectionSnapshot = act.CloneSnapshot();
        bool openedCorrection = false;
        var diagnostics = new List<CommandDiagnostic>();
        if (ActLifecycleRules.RequiresSignedEditConfirmation(act))
        {
            var correction = BeginSignedCorrection(act, confirmationToken, correctionReason, activeCatalog);
            if (!correction.IsSuccess)
            {
                return correction.Status == CommandStatus.ConfirmationRequired
                    ? CommandResult<Act>.NeedsConfirmation(correction.Confirmation!, correction.Diagnostics)
                    : CommandResult<Act>.Blocked(correction.Diagnostics);
            }
            openedCorrection = true;
            diagnostics.AddRange(correction.Diagnostics);
        }

        string before = SnapshotJson.Write(act.CloneSnapshot());
        try
        {
            mutate(act);
            act.UpdatedAt = _clock();
        }
        catch
        {
            RestoreActInPlace(act, preCorrectionSnapshot);
            if (openedCorrection)
                ClearConfirmedTransitions([act.Id]);
            throw;
        }
        string after = SnapshotJson.Write(act.CloneSnapshot());
        return CommandResult<Act>.Success(
            act,
            diagnostics,
            new OperationRecord(Guid.NewGuid(), "act.edit", description, IsReversible: true, [act.Id], before, after));
    }

    /// <summary>Управляемая смена статуса акта с проверками готовности и подтверждениями (D.4, D.5).</summary>
    public CommandResult<ActStatus> ChangeActStatus(
        Act act,
        ActStatus targetStatus,
        IReadOnlyList<Act>? workingActs = null,
        string? confirmationToken = null,
        string reason = "",
        ObjectCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(act);
        var activeCatalog = catalog ?? session.Catalog;
        if (!BelongsToCatalogObject(act, activeCatalog))
            return CommandResult<ActStatus>.Blocked("act.object.mismatch", "Акт принадлежит другому объекту.", entityId: act.Id);

        if (act.Status == ActStatus.Signed && targetStatus == ActStatus.Draft)
        {
            var correction = BeginSignedCorrection(act, confirmationToken, reason, activeCatalog);
            return new(correction.Status, act.Status, correction.Diagnostics, correction.Confirmation, correction.Operation);
        }

        var actsList = workingActs ?? session.Repository.LoadActs();
        string display = ActNumbering.FinalNumber(act, activeCatalog.Site.Settings.NumberMask);
        var previousStatus = act.Status;
        int previousRevision = act.Lifecycle.RevisionNumber;
        string? preActionCode = (previousStatus, targetStatus) switch
        {
            (ActStatus.Signed, ActStatus.Cancelled) => ActLifecycleRules.SignedCancelConfirmationCode,
            (ActStatus.Cancelled, ActStatus.Draft) => ActLifecycleRules.CancelledReopenConfirmationCode,
            _ => null,
        };
        string? preFingerprint = preActionCode is null ? null : ActLifecycleRules.StateFingerprint(act, preActionCode);
        var now = _clock();

        var result = ActLifecycleRules.TransitionStatus(
            act,
            targetStatus,
            display,
            candidate => HasCurrentFinalRelease(candidate, activeCatalog),
            candidate => Validate(candidate, ValidationLevel.FinalRelease, activeCatalog, actsList).Diagnostics,
            confirmationToken,
            reason,
            now);

        if (result.IsSuccess && previousStatus != targetStatus && preActionCode is not null && result.Operation is { } op)
        {
            if (previousStatus == ActStatus.Signed && targetStatus == ActStatus.Cancelled && act.Lifecycle.Cancellations.Count > 0)
            {
                var cancel = act.Lifecycle.Cancellations[^1];
                RecordConfirmedOperation(new ConfirmedDraftOperation(
                    op.OperationId, op.OperationKind, preActionCode, act.Id, previousRevision,
                    session.Repository.ExpectedRevision, preFingerprint!, cancel.CancellationId, cancel.CancelledAt));
            }
            else if (previousStatus == ActStatus.Cancelled && targetStatus == ActStatus.Draft && act.Lifecycle.Cancellations.Count > 0)
            {
                var reopen = act.Lifecycle.Cancellations[^1];
                RecordConfirmedOperation(new ConfirmedDraftOperation(
                    op.OperationId, op.OperationKind, preActionCode, act.Id, previousRevision,
                    session.Repository.ExpectedRevision, preFingerprint!, reopen.CancellationId, reopen.ReopenedAt ?? now));
            }
        }

        if (result.IsSuccess && previousStatus != targetStatus &&
            (targetStatus is ActStatus.Signed or ActStatus.Cancelled || previousStatus == ActStatus.Cancelled))
        {
            if (targetStatus == ActStatus.Signed)
                ClearConfirmedTransitions([act.Id]);
            session.EditingHistory.Clear();
        }

        return result;
    }

    public CommandResult<ActStatus> RegisterActSigning(
        Act act,
        IReadOnlyList<Act>? workingActs = null,
        string note = "",
        ObjectCatalog? catalog = null)
        => ChangeActStatus(act, ActStatus.Signed, workingActs, confirmationToken: null, reason: note, catalog: catalog);

    public CommandResult<ActStatus> CancelAct(
        Act act,
        IReadOnlyList<Act>? workingActs = null,
        string? confirmationToken = null,
        string reason = "",
        ObjectCatalog? catalog = null)
        => ChangeActStatus(act, ActStatus.Cancelled, workingActs, confirmationToken, reason, catalog);

    public CommandResult<ActStatus> ReopenCancelledAct(
        Act act,
        IReadOnlyList<Act>? workingActs = null,
        string? confirmationToken = null,
        ObjectCatalog? catalog = null)
        => ChangeActStatus(act, ActStatus.Draft, workingActs, confirmationToken, reason: string.Empty, catalog: catalog);

    /// <summary>Проверка удаления актов (требует подтверждения для подписанных или официально выпущенных актов).</summary>
    public CommandResult<IReadOnlyList<Guid>> PrepareDeleteActs(
        IReadOnlyList<Act> targets,
        string? confirmationToken = null,
        ObjectCatalog? catalog = null)
    {
        if (targets is null || targets.Count == 0)
            return CommandResult<IReadOnlyList<Guid>>.Blocked("act.delete.empty_selection", "Не выбраны акты для удаления.");

        var activeCatalog = catalog ?? session.Catalog;
        foreach (var act in targets)
        {
            if (act is null)
                return CommandResult<IReadOnlyList<Guid>>.Blocked("act.delete.null_target", "Выбрана пустая запись акта.");
            if (!BelongsToCatalogObject(act, activeCatalog))
                return CommandResult<IReadOnlyList<Guid>>.Blocked("act.object.mismatch", "Выбран акт другого объекта.", entityId: act.Id);
        }

        var opId = Guid.NewGuid();
        var now = _clock();
        var sensitive = targets.Where(a => a.Status == ActStatus.Signed || a.Lifecycle.HasOfficialRelease).ToArray();
        if (sensitive.Length > 0)
        {
            string expected = string.Join(';', sensitive.Select(a =>
                ActLifecycleRules.StateFingerprint(a, ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode)));
            if (!string.Equals(confirmationToken, expected, StringComparison.Ordinal))
            {
                return CommandResult<IReadOnlyList<Guid>>.NeedsConfirmation(new ConfirmationRequest(
                    ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode,
                    "Удаление выпущенных или подписанных актов",
                    $"Среди выбранных актов есть официально выпущенные или подписанные ({sensitive.Length}).\n" +
                    "Исторические комплекты и запись в корзине сохранятся, но акты будут удалены из рабочего реестра.\n\nПродолжить удаление?",
                    sensitive[0].Id,
                    expected));
            }

            var savedById = session.Repository.LoadActs().ToDictionary(a => a.Id);
            long objRev = session.Repository.ExpectedRevision;
            ClearConfirmedTransitions(targets.Select(t => t.Id));
            foreach (var s in sensitive)
            {
                var baseline = savedById.GetValueOrDefault(s.Id) ?? s;
                if (baseline.Status != ActStatus.Signed && !baseline.Lifecycle.HasOfficialRelease)
                    continue;
                string singleFp = ActLifecycleRules.StateFingerprint(baseline, ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode);
                Guid? recId = baseline.Lifecycle.CurrentSigning?.SigningId ?? baseline.Lifecycle.CurrentRelease?.ReleaseId;
                RecordConfirmedOperation(new ConfirmedDraftOperation(
                    opId,
                    "act.delete",
                    ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode,
                    s.Id,
                    baseline.Lifecycle.RevisionNumber,
                    objRev,
                    singleFp,
                    recId,
                    now));
            }
        }
        else
        {
            ClearConfirmedTransitions(targets.Select(t => t.Id));
        }

        return CommandResult<IReadOnlyList<Guid>>.Success(
            targets.Select(a => a.Id).ToArray(),
            operation: new OperationRecord(
                opId,
                "act.delete",
                $"Удаление {targets.Count} актов",
                IsReversible: true,
                targets.Select(a => a.Id).ToArray(),
                BeforeSnapshotJson: SnapshotJson.Write(targets.Select(a => a.CloneSnapshot()).ToArray())));
    }

    /// <summary>Единая трёхуровневая валидация акта (D.6).</summary>
    public ValidationReport Validate(
        Act act,
        ValidationLevel level,
        ObjectCatalog? catalog = null,
        IReadOnlyList<Act>? workingActs = null,
        bool includeDesign = false)
    {
        ArgumentNullException.ThrowIfNull(act);
        var activeCatalog = catalog ?? session.Catalog;
        var actsList = workingActs ?? session.Repository.LoadActs();

        if (level == ValidationLevel.Save)
        {
            var diagnostics = new List<CommandDiagnostic>();
            if (!BelongsToCatalogObject(act, activeCatalog))
                diagnostics.Add(new("save.object_mismatch", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.ObjectId), "Акт принадлежит другому объекту."));
            if (act.NumberBase < 0)
                diagnostics.Add(new("save.number.negative", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.NumberBase), "Номер акта не может быть отрицательным."));
            if (act.Quantity < 0)
                diagnostics.Add(new("save.volume.negative", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.Quantity), "Объём работ не может быть отрицательным."));
            ValidateActReferences(act, activeCatalog, diagnostics);

            var historical = (session.Repository as IActInputVersions)?.LoadActInputHistory() ?? [];
            var construction = session.ConstructionNumbers?.Inspect(session.Location);
            diagnostics.AddRange(ActNumberPolicy.CheckAct(act, activeCatalog, actsList, historical, construction, strictVerification: false));
            return new ValidationReport(level, act.Id, diagnostics);
        }

        var preflight = session.Generation.Check(act, activeCatalog, level, actsList, includeDesign);
        return new ValidationReport(level, act.Id, preflight.Diagnostics);
    }

    public IReadOnlyList<string> ValidateWorkingActEdits(IReadOnlyList<Act> working, IReadOnlyList<Act> edited,
        ObjectCatalog catalog, bool numbersChanged)
    {
        var diagnostics = new List<CommandDiagnostic>();
        foreach (var act in edited)
        {
            if (!BelongsToCatalogObject(act, catalog))
                diagnostics.Add(new("save.object_mismatch", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.ObjectId),
                    "Акт принадлежит другому объекту."));
            ValidateActReferences(act, catalog, diagnostics);
        }
        if (numbersChanged)
        {
            var historical = (session.Repository as IActInputVersions)?.LoadActInputHistory() ?? [];
            var construction = session.ConstructionNumbers?.Inspect(session.Location);
            var mask = catalog.Site.Settings.NumberMask;
            var sameNumber = working.ToLookup(act => ActNumbering.ComparisonKey(act, mask));
            foreach (var act in edited)
            {
                var key = ActNumbering.ComparisonKey(act, mask);
                if (key is not null)
                    diagnostics.AddRange(ActNumberPolicy.CheckAct(act, catalog, sameNumber[key].ToArray(),
                        historical, construction, strictVerification: true));
            }
        }
        return diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.Message).Distinct().ToArray();
    }

    /// <summary>
    /// Сохранение рабочего набора через единый прикладной слой (D.1, D.3, D.6 уровень 1, D-03, D-04).
    /// Проверяет биекцию проверяемого и сохраняемого наборов, ссылочную целостность, ревизии,
    /// переходы жизненного цикла и конфликты номеров строительства под согласованной блокировкой.
    /// </summary>
    public CommandResult<SaveWorkingSetOutcome> SaveWorkingSet(
        LibraryChanges libraryChanges,
        ObjectCatalog catalog,
        IReadOnlyList<Act> workingActs,
        IReadOnlyCollection<Act> upserts,
        IReadOnlyCollection<Guid> deletes,
        IReadOnlyList<string>? inputValidationErrors = null,
        IReadOnlyList<MaterialVersionEdit>? materialVersions = null,
        DraftEntry? draft = null,
        long? expectedObjectRevision = null)
        => SaveWorkingSetCore(libraryChanges, catalog, workingActs, upserts, deletes, inputValidationErrors,
            materialVersions, draft, expectedObjectRevision, propagateStorageExceptions: false);

    internal CommandResult<SaveWorkingSetOutcome> SaveWorkingSetCore(
        LibraryChanges libraryChanges,
        ObjectCatalog catalog,
        IReadOnlyList<Act> workingActs,
        IReadOnlyCollection<Act> upserts,
        IReadOnlyCollection<Guid> deletes,
        IReadOnlyList<string>? inputValidationErrors,
        IReadOnlyList<MaterialVersionEdit>? materialVersions,
        DraftEntry? draft,
        long? expectedObjectRevision,
        bool propagateStorageExceptions)
    {
        ArgumentNullException.ThrowIfNull(libraryChanges);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(workingActs);
        ArgumentNullException.ThrowIfNull(upserts);
        ArgumentNullException.ThrowIfNull(deletes);

        Guid expectedObjectId = session.Repository.ObjectId ?? Guid.Empty;
        var diagnostics = new List<CommandDiagnostic>();

        if (expectedObjectRevision.HasValue && session.Repository.ExpectedRevision != expectedObjectRevision.Value)
        {
            return CommandResult<SaveWorkingSetOutcome>.Conflict(
                "save.revision_conflict",
                "Рабочая база изменилась после подготовки сохранения.",
                "ObjectSite",
                catalog.Site.Id);
        }

        if (expectedObjectId == Guid.Empty || catalog.Site.Id != expectedObjectId)
        {
            diagnostics.Add(new("save.object_mismatch", DiagnosticSeverity.Error, "ObjectSite", catalog.Site.Id, nameof(ObjectSite.Id),
                "Каталог рабочего набора не соответствует открытому объекту."));
        }

        foreach (string err in inputValidationErrors ?? [])
        {
            diagnostics.Add(new("save.invalid_input", DiagnosticSeverity.Error, "Workspace", catalog.Site.Id, null, err));
        }

        ValidateCatalogAndLibrary(catalog, libraryChanges, expectedObjectId, diagnostics);

        var workingById = new Dictionary<Guid, Act>(workingActs.Count);
        foreach (var act in workingActs)
        {
            if (act is null)
            {
                diagnostics.Add(new("save.null_act", DiagnosticSeverity.Error, "Act", null, null, "Рабочий набор содержит пустую ссылку на акт."));
                continue;
            }
            if (act.Id == Guid.Empty)
            {
                diagnostics.Add(new("save.empty_act_id", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.Id), "Идентификатор акта не может быть пустым."));
                continue;
            }
            if (!workingById.TryAdd(act.Id, act))
            {
                diagnostics.Add(new("save.duplicate_act_id", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.Id), "Повторяющийся идентификатор акта в рабочем наборе."));
                continue;
            }
            if (act.ObjectId == Guid.Empty || act.ObjectId != expectedObjectId)
                diagnostics.Add(new("save.object_mismatch", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.ObjectId), "Акт принадлежит другому объекту или не привязан к объекту."));
            if (act.NumberBase < 0)
                diagnostics.Add(new("save.number.negative", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.NumberBase), "Номер акта не может быть отрицательным."));
            if (act.Quantity < 0)
                diagnostics.Add(new("save.volume.negative", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.Quantity), "Объём работ не может быть отрицательным."));
            ValidateActReferences(act, catalog, diagnostics);
        }

        var upsertById = new Dictionary<Guid, Act>(upserts.Count);
        foreach (var upsert in upserts)
        {
            if (upsert is null)
            {
                diagnostics.Add(new("save.null_upsert", DiagnosticSeverity.Error, "Act", null, null, "Список сохраняемых актов содержит пустую запись."));
                continue;
            }
            if (upsert.Id == Guid.Empty)
            {
                diagnostics.Add(new("save.empty_act_id", DiagnosticSeverity.Error, "Act", upsert.Id, nameof(Act.Id), "Идентификатор сохраняемого акта не может быть пустым."));
                continue;
            }
            if (!upsertById.TryAdd(upsert.Id, upsert))
            {
                diagnostics.Add(new("save.duplicate_upsert_id", DiagnosticSeverity.Error, "Act", upsert.Id, nameof(Act.Id), "Повторяющийся идентификатор акта в списке записи."));
                continue;
            }
            if (!workingById.TryGetValue(upsert.Id, out var inWorking))
            {
                diagnostics.Add(new("save.unverified_upsert", DiagnosticSeverity.Error, "Act", upsert.Id, nameof(Act.Id),
                    "Сохраняемый акт отсутствует в проверяемом рабочем наборе workingActs."));
            }
            else if (!ActLifecycleRules.ActSnapshotEquals(inWorking, upsert))
            {
                diagnostics.Add(new("save.working_upsert_mismatch", DiagnosticSeverity.Error, "Act", upsert.Id, null,
                    "Состояние акта в upserts отличается от проверенного состояния в workingActs."));
            }
        }

        var deleteSet = new HashSet<Guid>(deletes.Count);
        foreach (var deleteId in deletes)
        {
            if (deleteId == Guid.Empty)
            {
                diagnostics.Add(new("save.empty_delete_id", DiagnosticSeverity.Error, "Act", deleteId, nameof(Act.Id), "Пустой идентификатор в списке удаления актов."));
                continue;
            }
            if (!deleteSet.Add(deleteId))
            {
                diagnostics.Add(new("save.duplicate_delete_id", DiagnosticSeverity.Error, "Act", deleteId, nameof(Act.Id), "Повторяющийся идентификатор в списке удаления актов."));
                continue;
            }
            if (upsertById.ContainsKey(deleteId))
            {
                diagnostics.Add(new("save.contradictory_upsert_delete", DiagnosticSeverity.Error, "Act", deleteId, nameof(Act.Id),
                    "Один и тот же акт одновременно указан в upserts и deletes."));
            }
            if (workingById.ContainsKey(deleteId))
            {
                diagnostics.Add(new("save.deleted_present_in_working_set", DiagnosticSeverity.Error, "Act", deleteId, nameof(Act.Id),
                    "Удаляемый акт не должен оставаться в итоговом рабочем наборе workingActs."));
            }
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return CommandResult<SaveWorkingSetOutcome>.Blocked(diagnostics);

        try
        {
            return ExecuteUnderNumberLock(snapshot =>
            {
                if (expectedObjectRevision.HasValue && session.Repository.ExpectedRevision != expectedObjectRevision.Value)
                {
                    return CommandResult<SaveWorkingSetOutcome>.Conflict(
                        "save.revision_conflict",
                        "Рабочая база изменилась после подготовки сохранения.",
                        "ObjectSite",
                        catalog.Site.Id);
                }

                var savedActsById = session.Repository.LoadActs().ToDictionary(a => a.Id);
                var savedCatalog = session.Repository.LoadCatalog();
                var savedMask = savedCatalog.Site.Settings.NumberMask;
                var savedDesignIds = savedCatalog.DesignDocuments.Select(d => d.Id).ToHashSet();
                Guid? archiveSiteId = session.ConstructionDesign?.SiteId;
                var historical = (session.Repository as IActInputVersions)?.LoadActInputHistory() ?? [];
                var postLockErrors = new List<CommandDiagnostic>();

                foreach (var des in catalog.DesignDocuments)
                {
                    if (des.ProjectId is null && !savedDesignIds.Contains(des.Id) &&
                        des.ObjectId != Guid.Empty && des.ObjectId != expectedObjectId && des.ObjectId != archiveSiteId)
                    {
                        postLockErrors.Add(new("save.catalog_object_mismatch", DiagnosticSeverity.Error, "DesignDocument", des.Id, nameof(des.ObjectId),
                            "Документ РД принадлежит другому объекту."));
                    }
                }

                // D-04: Доказуемая полнота workingActs относительно сохранённых актов БД.
                foreach (var (savedId, savedAct) in savedActsById)
                {
                    if (deleteSet.Contains(savedId))
                        continue;

                    if (!workingById.TryGetValue(savedId, out var workingAct))
                    {
                        postLockErrors.Add(new("save.incomplete_working_set", DiagnosticSeverity.Error, "Act", savedId, nameof(Act.Id),
                            "Передан неполный рабочий набор workingActs: сохранённый акт отсутствует как в workingActs, так и в deletes."));
                        continue;
                    }

                    if (!upsertById.ContainsKey(savedId) && !ActLifecycleRules.ActSnapshotEquals(workingAct, savedAct))
                    {
                        postLockErrors.Add(new("save.unpersisted_working_mutation", DiagnosticSeverity.Error, "Act", savedId, null,
                            "Акт изменён в workingActs, но не включён в список сохраняемых изменений upserts."));
                    }
                }

                foreach (var (workingId, _) in workingById)
                {
                    if (!savedActsById.ContainsKey(workingId) && !upsertById.ContainsKey(workingId))
                    {
                        postLockErrors.Add(new("save.unsaved_act_missing_from_upserts", DiagnosticSeverity.Error, "Act", workingId, nameof(Act.Id),
                            "Новый несохранённый акт присутствует в workingActs, но отсутствует в upserts."));
                    }
                }

                long currentObjectRevision = session.Repository.ExpectedRevision;

                // D-03: Проверка подтверждения удаления выпущенных/подписанных актов и защита жизненного цикла каждого акта.
                foreach (var deleteId in deleteSet)
                {
                    if (savedActsById.TryGetValue(deleteId, out var savedToDelete) &&
                        (savedToDelete.Status == ActStatus.Signed || savedToDelete.Lifecycle.HasOfficialRelease) &&
                        !HasConfirmedDelete(deleteId, savedToDelete, currentObjectRevision))
                    {
                        postLockErrors.Add(new("lifecycle.delete.unconfirmed", DiagnosticSeverity.Error, "Act", deleteId, nameof(Act.Status),
                            "Удаление официально выпущенного или подписанного акта требует предварительного подтверждения актуального состояния."));
                    }
                }

                foreach (var act in workingActs)
                {
                    savedActsById.TryGetValue(act.Id, out var savedAct);
                    var mutationIssues = ActLifecycleRules.ValidateMutation(
                        savedAct,
                        act,
                        candidate => HasCurrentFinalRelease(candidate, catalog),
                        candidate => Validate(candidate, ValidationLevel.FinalRelease, catalog, workingActs).Diagnostics,
                        (code, rev, recordId) => HasConfirmedTransition(act.Id, code, rev, recordId, currentObjectRevision));
                    postLockErrors.AddRange(mutationIssues);
                }

                if (postLockErrors.Count > 0)
                    return CommandResult<SaveWorkingSetOutcome>.Blocked([.. diagnostics, .. postLockErrors]);

                var numberDiagnostics = new List<CommandDiagnostic>();
                bool maskChanged = !savedMask.SequenceEqual(catalog.Site.Settings.NumberMask);

                foreach (var (act, key, issues) in ActNumberPolicy.CheckWorkingSet(catalog, workingActs, historical, snapshot))
                {
                    bool isNewOrChangedNumber = maskChanged ||
                        !savedActsById.TryGetValue(act.Id, out var prev) ||
                        ActNumbering.ComparisonKey(prev, savedMask) != key;

                    foreach (var issue in issues)
                    {
                        if (issue.Code == ActNumberPolicy.VerificationIncompleteCode)
                        {
                            numberDiagnostics.Add(issue with { Severity = DiagnosticSeverity.Warning });
                        }
                        else if (isNewOrChangedNumber)
                        {
                            numberDiagnostics.Add(issue with { Severity = DiagnosticSeverity.Error });
                        }
                        else
                        {
                            numberDiagnostics.Add(issue with { Severity = DiagnosticSeverity.Warning });
                        }
                    }
                }

                var allDiagnostics = diagnostics.Concat(numberDiagnostics).ToArray();
                if (numberDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    var firstErr = numberDiagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
                    return CommandResult<SaveWorkingSetOutcome>.Conflict(
                        firstErr.Code,
                        firstErr.Message,
                        "Act",
                        firstErr.EntityId,
                        nameof(Act.NumberBase),
                        allDiagnostics);
                }

                session.SaveVerifiedFromCommand(
                    libraryChanges,
                    new ObjectChanges(upserts, deletes, catalog) { MaterialVersions = materialVersions },
                    draft);
                ClearAllConfirmedTransitions();

                int libCount = libraryChanges.Materials.Count + libraryChanges.Normative.Count +
                               libraryChanges.Organizations.Count + libraryChanges.Persons.Count;
                return CommandResult<SaveWorkingSetOutcome>.Success(
                    new SaveWorkingSetOutcome(upserts.Count, deletes.Count, libCount, session.Repository.ExpectedRevision),
                    allDiagnostics,
                    new OperationRecord(Guid.NewGuid(), "workspace.save", "Сохранение рабочего набора", IsReversible: false,
                        upserts.Select(a => a.Id).Concat(deletes).Distinct().ToArray()));
            });
        }
        catch (SaveConflictException conflict) when (!propagateStorageExceptions)
        {
            return CommandResult<SaveWorkingSetOutcome>.Conflict("save.conflict", conflict.Message, "ObjectSite", catalog.Site.Id);
        }
        catch (Exception ex) when (!propagateStorageExceptions &&
            ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            return CommandResult<SaveWorkingSetOutcome>.Blocked("save.failed", ex.Message, "ObjectSite", catalog.Site.Id);
        }
    }

    /// <summary>Черновое формирование документа из актуального рабочего состояния (D.7, уровень 2).</summary>
    public CommandResult<AosrGenerationOutcome> GenerateDraft(
        Guid actId,
        Act? workingAct = null,
        ObjectCatalog? workingCatalog = null,
        bool includeDesign = false)
    {
        try
        {
            var outcome = session.Generation.GenerateDraft(actId, workingAct, workingCatalog, includeDesign);
            return CommandResult<AosrGenerationOutcome>.Success(
                outcome,
                outcome.Preflight.Diagnostics,
                new OperationRecord(Guid.NewGuid(), "act.generate_draft", "Черновое формирование документа", IsReversible: false, [actId]));
        }
        catch (PreflightException ex)
        {
            return CommandResult<AosrGenerationOutcome>.Blocked(ex.Preflight.Diagnostics);
        }
        catch (SaveConflictException ex)
        {
            return CommandResult<AosrGenerationOutcome>.Conflict("draft.conflict", ex.Message, "Act", actId);
        }
        catch (Exception ex) when (ex is TemplateValidationException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return CommandResult<AosrGenerationOutcome>.Blocked("draft.failed", ex.Message, "Act", actId);
        }
    }

    /// <summary>Официальный окончательный выпуск акта (D.7, уровень 3).</summary>
    public CommandResult<AosrGenerationOutcome> ReleaseFinal(Guid actId, bool includeDesign = false)
    {
        try
        {
            var outcome = session.Generation.ReleaseFinal(actId, includeDesign);
            ClearConfirmedTransitions([actId]);
            session.EditingHistory.Clear();
            return CommandResult<AosrGenerationOutcome>.Success(
                outcome,
                outcome.Preflight.Diagnostics,
                new OperationRecord(Guid.NewGuid(), "act.release_final", "Окончательный выпуск акта", IsReversible: false, [actId]));
        }
        catch (PreflightException ex)
        {
            var diags = ex.Preflight.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
                ? ex.Preflight.Diagnostics
                : ex.Preflight.Diagnostics.Select(d => d with { Severity = DiagnosticSeverity.Error }).ToArray();
            return CommandResult<AosrGenerationOutcome>.Blocked(diags);
        }
        catch (SaveConflictException ex)
        {
            return CommandResult<AosrGenerationOutcome>.Conflict("release.conflict", ex.Message, "Act", actId);
        }
        catch (Exception ex) when (ex is TemplateValidationException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return CommandResult<AosrGenerationOutcome>.Blocked("release.failed", ex.Message, "Act", actId);
        }
    }

    public IReadOnlyList<HistoricalRevisionSummary> ListHistoricalRevisions(Guid actId)
        => session.Generation.ListHistoricalRevisions(actId);

    /// <summary>Явное воспроизведение исторической редакции без изменения исходного комплекта (D.8).</summary>
    public CommandResult<AosrGenerationOutcome> ReproduceHistoricalRevision(Guid actId, Guid inputVersionId, bool includeDesign = false)
    {
        try
        {
            var outcome = session.Generation.ReproduceHistoricalRevision(actId, inputVersionId, includeDesign);
            return CommandResult<AosrGenerationOutcome>.Success(
                outcome,
                outcome.Preflight.Diagnostics,
                new OperationRecord(Guid.NewGuid(), "act.reproduce_historical", "Воспроизведение исторической редакции", IsReversible: false, [actId]));
        }
        catch (PreflightException ex)
        {
            return CommandResult<AosrGenerationOutcome>.Blocked(ex.Preflight.Diagnostics);
        }
        catch (Exception ex) when (ex is TemplateValidationException or NotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return CommandResult<AosrGenerationOutcome>.Blocked("historical.failed", ex.Message, "Act", actId);
        }
    }

    internal ConfirmedDraftOperation[] ExportConfirmedDraftOperations(long objectRevision, IReadOnlyList<Act>? workingActs = null)
    {
        var actsById = workingActs?.Where(a => a is not null).ToDictionary(a => a.Id);
        lock (_confirmLock)
        {
            return _confirmedOperations.Values
                .Where(op => op.ObjectRevision == objectRevision && IsConfirmedOperationApplicable(op, actsById))
                .OrderBy(op => op.ActId)
                .ThenBy(op => op.ActionCode, StringComparer.Ordinal)
                .ToArray();
        }
    }

    private static bool IsConfirmedOperationApplicable(ConfirmedDraftOperation op, Dictionary<Guid, Act>? actsById)
    {
        if (actsById is null) return true;
        if (op.ActionCode == ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode)
            return !actsById.ContainsKey(op.ActId);
        if (!actsById.TryGetValue(op.ActId, out var act))
            return false;
        return op.ActionCode switch
        {
            ActLifecycleRules.SignedEditConfirmationCode =>
                act.Status == ActStatus.Draft && act.Lifecycle.ActiveCorrection?.CorrectionId == op.LifecycleRecordId,
            ActLifecycleRules.SignedCancelConfirmationCode =>
                act.Status == ActStatus.Cancelled && act.Lifecycle.Cancellations.LastOrDefault()?.CancellationId == op.LifecycleRecordId,
            ActLifecycleRules.CancelledReopenConfirmationCode =>
                act.Status == ActStatus.Draft && act.Lifecycle.Cancellations.LastOrDefault() is { ReopenedAt: not null } last &&
                last.CancellationId == op.LifecycleRecordId,
            _ => true,
        };
    }

    internal void VerifyAndAuthorizeRestoredDraft(
        DraftRevision revision,
        DraftContent restored,
        ObjectCatalog restoredCatalog,
        IReadOnlyList<Act> savedActs)
    {
        if (restored.Acts is null)
            throw new InvalidDataException("Нарушен состав актов черновика.");

        var savedById = savedActs.ToDictionary(a => a.Id);
        var restoredById = new Dictionary<Guid, Act>(restored.Acts.Length);
        foreach (var act in restored.Acts)
        {
            if (act is null || act.Id == Guid.Empty || !restoredById.TryAdd(act.Id, act))
                throw new InvalidDataException("Ошибочно сформированный черновик: некорректный или дублирующийся идентификатор акта.");
            if (act.ObjectId != revision.ObjectId)
                throw new InvalidDataException("Ошибочно сформированный черновик: акт принадлежит другому объекту.");
        }

        var opsByKey = new Dictionary<(Guid ActId, string ActionCode), ConfirmedDraftOperation>();
        foreach (var op in restored.ConfirmedOperations ?? [])
        {
            if (op is null ||
                op.OperationId == Guid.Empty ||
                op.ActId == Guid.Empty ||
                string.IsNullOrWhiteSpace(op.ActionCode) ||
                string.IsNullOrWhiteSpace(op.CommandName) ||
                string.IsNullOrWhiteSpace(op.ConfirmationFingerprint) ||
                op.ObjectRevision != revision.ObjectRevision ||
                !opsByKey.TryAdd((op.ActId, op.ActionCode), op))
            {
                throw new InvalidDataException("Ошибочно сформированный черновик: некорректная запись подтверждённой операции.");
            }
        }

        var usedOps = new HashSet<(Guid ActId, string ActionCode)>();
        var verifiedToRecord = new List<ConfirmedDraftOperation>();

        ConfirmedDraftOperation RequireVerifiedOperation(
            Guid actId,
            string expectedActionCode,
            string expectedCommandName,
            int expectedBaseRevision,
            string expectedFingerprint,
            Guid? expectedRecordId,
            DateTimeOffset? expectedTimestamp,
            string missingError)
        {
            if (!opsByKey.TryGetValue((actId, expectedActionCode), out var op))
                throw new InvalidDataException(missingError);
            if (!string.Equals(op.CommandName, expectedCommandName, StringComparison.Ordinal) ||
                op.BaseRevision != expectedBaseRevision ||
                !string.Equals(op.ConfirmationFingerprint, expectedFingerprint, StringComparison.Ordinal) ||
                op.LifecycleRecordId != expectedRecordId ||
                (expectedTimestamp.HasValue && op.ConfirmedAt != expectedTimestamp.Value))
            {
                throw new InvalidDataException("Ошибочно сформированный черновик: сведения о подтверждённой операции не соответствуют состоянию акта.");
            }

            usedOps.Add((actId, expectedActionCode));
            verifiedToRecord.Add(op);
            return op;
        }

        // 1. Проверка отсутствующих в черновике защищённых (подписанных или официально выпущенных) актов.
        foreach (var (savedId, saved) in savedById)
        {
            if (restoredById.ContainsKey(savedId))
                continue;
            if (saved.Status == ActStatus.Signed || saved.Lifecycle.HasOfficialRelease)
            {
                string expectedFp = ActLifecycleRules.StateFingerprint(saved, ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode);
                Guid? expectedRecId = saved.Lifecycle.CurrentSigning?.SigningId ?? saved.Lifecycle.CurrentRelease?.ReleaseId;
                RequireVerifiedOperation(
                    savedId,
                    ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode,
                    "act.delete",
                    saved.Lifecycle.RevisionNumber,
                    expectedFp,
                    expectedRecId,
                    expectedTimestamp: null,
                    missingError: "В черновике отсутствует защищённый подписанный или выпущенный акт без подтверждённой операции удаления.");
            }
        }

        // 2. Проверка каждого акта в черновике и его подтверждённых операций.
        foreach (var act in restored.Acts)
        {
            savedById.TryGetValue(act.Id, out var saved);
            ConfirmedDraftOperation? matchedForAct = null;

            if (saved is null)
            {
                if (act.Status == ActStatus.Draft &&
                    act.Lifecycle.Cancellations.Count == 1 &&
                    act.Lifecycle.Cancellations[0] is { ReopenedAt: { } newReopenAt } newReopen)
                {
                    var preCancelled = act.CloneSnapshot();
                    preCancelled.Status = ActStatus.Cancelled;
                    preCancelled.Lifecycle.Cancellations[0] = newReopen with { ReopenedAt = null };
                    matchedForAct = RequireVerifiedOperation(
                        act.Id,
                        ActLifecycleRules.CancelledReopenConfirmationCode,
                        "act.reopen",
                        1,
                        ActLifecycleRules.StateFingerprint(preCancelled, ActLifecycleRules.CancelledReopenConfirmationCode),
                        newReopen.CancellationId,
                        newReopenAt,
                        "Черновик содержит неподтверждённое повторное открытие отменённого акта.");
                }
            }
            else if (!ActLifecycleRules.ActSnapshotEquals(saved, act))
            {
                if (saved.Status == ActStatus.Signed)
                {
                    if (act.Status == ActStatus.Draft && act.Lifecycle.ActiveCorrection is { } corr)
                    {
                        matchedForAct = RequireVerifiedOperation(
                            act.Id,
                            ActLifecycleRules.SignedEditConfirmationCode,
                            "act.begin_correction",
                            saved.Lifecycle.RevisionNumber,
                            ActLifecycleRules.StateFingerprint(saved, ActLifecycleRules.SignedEditConfirmationCode),
                            corr.CorrectionId,
                            corr.StartedAt,
                            "Черновик содержит неподтверждённую корректировку подписанного акта.");
                    }
                    else if (act.Status == ActStatus.Cancelled && act.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1)
                    {
                        var cancel = act.Lifecycle.Cancellations[^1];
                        matchedForAct = RequireVerifiedOperation(
                            act.Id,
                            ActLifecycleRules.SignedCancelConfirmationCode,
                            "act.cancel",
                            saved.Lifecycle.RevisionNumber,
                            ActLifecycleRules.StateFingerprint(saved, ActLifecycleRules.SignedCancelConfirmationCode),
                            cancel.CancellationId,
                            cancel.CancelledAt,
                            "Черновик содержит неподтверждённую отмену подписанного акта.");
                    }
                    else
                    {
                        throw new InvalidDataException("Черновик содержит недопустимое неподтверждённое изменение подписанного акта.");
                    }
                }
                else if (saved.Status == ActStatus.Cancelled)
                {
                    if (act.Status == ActStatus.Draft &&
                        act.Lifecycle.Cancellations.Count > 0 &&
                        act.Lifecycle.Cancellations[^1] is { ReopenedAt: { } reopenedAt } reopen)
                    {
                        matchedForAct = RequireVerifiedOperation(
                            act.Id,
                            ActLifecycleRules.CancelledReopenConfirmationCode,
                            "act.reopen",
                            saved.Lifecycle.RevisionNumber,
                            ActLifecycleRules.StateFingerprint(saved, ActLifecycleRules.CancelledReopenConfirmationCode),
                            reopen.CancellationId,
                            reopenedAt,
                            "Черновик содержит неподтверждённое повторное открытие отменённого акта.");
                    }
                    else
                    {
                        throw new InvalidDataException("Черновик содержит недопустимое изменение отменённого акта.");
                    }
                }
                else if (saved.Status is ActStatus.Draft or ActStatus.Ready)
                {
                    if (act.Lifecycle.SignedHistory.Count == saved.Lifecycle.SignedHistory.Count + 1 &&
                        act.Status is ActStatus.Draft or ActStatus.Cancelled)
                    {
                        var signing = act.Lifecycle.SignedHistory[^1];
                        var preSigned = saved.CloneSnapshot();
                        preSigned.Status = ActStatus.Signed;
                        preSigned.Lifecycle.IsInheritedSignedState = false;
                        preSigned.Lifecycle.CurrentSigning = signing;
                        preSigned.Lifecycle.SignedHistory.Add(signing);
                        preSigned.Lifecycle.ActiveCorrection = null;

                        if (act.Status == ActStatus.Draft && act.Lifecycle.ActiveCorrection is { } corr)
                        {
                            matchedForAct = RequireVerifiedOperation(
                                act.Id,
                                ActLifecycleRules.SignedEditConfirmationCode,
                                "act.begin_correction",
                                saved.Lifecycle.RevisionNumber,
                                ActLifecycleRules.StateFingerprint(preSigned, ActLifecycleRules.SignedEditConfirmationCode),
                                corr.CorrectionId,
                                corr.StartedAt,
                                "Черновик содержит неподтверждённую составную корректировку подписанного акта.");
                        }
                        else if (act.Status == ActStatus.Cancelled && act.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1)
                        {
                            var cancel = act.Lifecycle.Cancellations[^1];
                            matchedForAct = RequireVerifiedOperation(
                                act.Id,
                                ActLifecycleRules.SignedCancelConfirmationCode,
                                "act.cancel",
                                saved.Lifecycle.RevisionNumber,
                                ActLifecycleRules.StateFingerprint(preSigned, ActLifecycleRules.SignedCancelConfirmationCode),
                                cancel.CancellationId,
                                cancel.CancelledAt,
                                "Черновик содержит неподтверждённую составную отмену подписанного акта.");
                        }
                    }
                    else if (act.Status == ActStatus.Draft &&
                             act.Lifecycle.Cancellations.Count == saved.Lifecycle.Cancellations.Count + 1 &&
                             act.Lifecycle.Cancellations[^1] is { ReopenedAt: { } inSessionReopenAt } inSessionCancel)
                    {
                        var preCancelled = act.CloneSnapshot();
                        preCancelled.Status = ActStatus.Cancelled;
                        preCancelled.Lifecycle.Cancellations[^1] = inSessionCancel with { ReopenedAt = null };
                        matchedForAct = RequireVerifiedOperation(
                            act.Id,
                            ActLifecycleRules.CancelledReopenConfirmationCode,
                            "act.reopen",
                            saved.Lifecycle.RevisionNumber,
                            ActLifecycleRules.StateFingerprint(preCancelled, ActLifecycleRules.CancelledReopenConfirmationCode),
                            inSessionCancel.CancellationId,
                            inSessionReopenAt,
                            "Черновик содержит неподтверждённое повторное открытие отменённого акта.");
                    }
                }
            }

            var mutationErrors = ActLifecycleRules.ValidateMutation(
                saved,
                act,
                candidate => HasCurrentFinalRelease(candidate, restoredCatalog),
                candidate => Validate(candidate, ValidationLevel.FinalRelease, restoredCatalog, restored.Acts).Diagnostics,
                (code, rev, recId) => matchedForAct is not null &&
                                      matchedForAct.ActionCode == code &&
                                      matchedForAct.BaseRevision == rev &&
                                      matchedForAct.LifecycleRecordId == recId);
            if (mutationErrors.Count > 0)
            {
                throw new InvalidDataException("Ошибочно сформированный черновик: " + mutationErrors[0].Message);
            }
        }

        if (usedOps.Count != opsByKey.Count)
            throw new InvalidDataException("Ошибочно сформированный черновик: присутствуют лишние или неприменимые подтверждения операций.");

        lock (_confirmLock)
        {
            _confirmedOperations.Clear();
            foreach (var verified in verifiedToRecord)
                _confirmedOperations[(verified.ActId, verified.ActionCode)] = verified;
        }
    }

    /// <summary>
    /// Строгая проверка целостности и актуальности официального выпуска перед регистрацией подписания (D-06):
    /// точное совпадение ReleaseId, InputVersionId, ActId, рабочей редакции, закреплённого входа, манифеста комплекта и SHA-256 файлов.
    /// </summary>
    private bool HasCurrentFinalRelease(Act act, ObjectCatalog catalog)
    {
        if (act.Lifecycle.CurrentRelease is not { } release)
            return false;
        if (release.ReleaseId == Guid.Empty || release.RevisionNumber != act.Lifecycle.RevisionNumber)
            return false;
        if (release.InputVersionId is not { } inputVersionId || inputVersionId == Guid.Empty)
            return false;

        // Никакого произвольного резервного поиска другого артефакта — только точный ReleaseId!
        var artifacts = session.Repository.LoadGeneratedArtifacts(act.Id);
        var artifact = artifacts.SingleOrDefault(a => a.Id == release.ReleaseId);
        if (artifact is null ||
            artifact.ActId != act.Id ||
            artifact.ObjectId != catalog.Site.Id ||
            !string.Equals(artifact.DocumentKind, act.ActType, StringComparison.Ordinal) ||
            artifact.Status is not (GeneratedArtifact.StatusOk or GeneratedArtifact.StatusWarnings) ||
            !string.Equals(artifact.InputHash, release.InputHash, StringComparison.Ordinal))
        {
            return false;
        }

        // Сверка номера, рабочей редакции и закреплённого снимка ActInputVersion.
        string currentNumber = ActNumbering.FinalNumber(act, catalog.Site.Settings.NumberMask);
        if (!string.Equals(currentNumber, release.ActNumber, StringComparison.Ordinal))
            return false;

        if (session.Repository is not IActInputVersions versions)
            return false;
        var currentPinned = versions.LoadActInput(act.Id);
        var releasePinned = versions.LoadActInputById(inputVersionId);
        if (currentPinned is null || releasePinned is null || currentPinned.Id != inputVersionId || releasePinned.Act.Id != act.Id)
            return false;

        string currentHash = session.Renderer.ComputeInputHash(act, catalog, artifact.TemplateVersion);
        string pinnedHash = session.Renderer.ComputeInputHash(releasePinned.Act, releasePinned.Catalog.ToCatalog(), artifact.TemplateVersion);
        if (!string.Equals(currentHash, artifact.InputHash, StringComparison.Ordinal) ||
            !string.Equals(pinnedHash, artifact.InputHash, StringComparison.Ordinal))
        {
            return false;
        }

        // Сверка физического официального комплекта, манифеста .docset-kit.json и контрольных сумм SHA-256 всех файлов и входов.
        string? kitFolder = StoragePath.Resolve(session.Location.Folder, release.KitFolder);
        string? docxPath = StoragePath.Resolve(session.Location.Folder, artifact.OutputPath);
        if (kitFolder is null || docxPath is null || !Directory.Exists(kitFolder) || !File.Exists(docxPath))
            return false;

        try
        {
            if (!string.Equals(session.Files.Hash(docxPath), artifact.OutputHash, StringComparison.OrdinalIgnoreCase))
                return false;

            string manifestPath = StoragePath.Require(kitFolder, AosrGenerationService.ManifestName);
            if (!File.Exists(manifestPath))
                return false;

            var manifest = JsonSerializer.Deserialize<KitManifest>(File.ReadAllText(manifestPath));
            if (manifest is null ||
                manifest.GenerationId != release.ReleaseId ||
                manifest.ActId != act.Id ||
                manifest.InputVersionId != inputVersionId ||
                !string.Equals(manifest.ReleaseKind, "Final", StringComparison.Ordinal) ||
                !string.Equals(manifest.InputHash, release.InputHash, StringComparison.Ordinal) ||
                manifest.Outputs is not { Count: > 0 })
            {
                return false;
            }

            foreach (var output in manifest.Outputs)
            {
                if (string.IsNullOrWhiteSpace(output.Name) || string.IsNullOrWhiteSpace(output.Hash))
                    return false;
                string outputPath = StoragePath.Require(kitFolder, output.Name);
                if (!File.Exists(outputPath) || !string.Equals(session.Files.Hash(outputPath), output.Hash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            foreach (var att in manifest.Attachments ?? [])
            {
                if (string.IsNullOrWhiteSpace(att.Name) || string.IsNullOrWhiteSpace(att.Hash))
                    return false;
                string attPath = StoragePath.Require(kitFolder, att.Name);
                if (!File.Exists(attPath) || !string.Equals(session.Files.Hash(attPath), att.Hash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var historicalCheck = session.Generation.CheckHistoricalRevision(act.Id, inputVersionId);
            if (!historicalCheck.CanGenerate || historicalCheck.Attachments.Any(a => !a.Exists))
                return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }

        return true;
    }

    private void RecordConfirmedOperation(ConfirmedDraftOperation operation)
    {
        lock (_confirmLock)
        {
            var priorKeys = _confirmedOperations.Keys.Where(k => k.ActId == operation.ActId).ToArray();
            foreach (var key in priorKeys)
                _confirmedOperations.Remove(key);
            _confirmedOperations[(operation.ActId, operation.ActionCode)] = operation;
        }
    }

    private void ClearAllConfirmedTransitions()
    {
        lock (_confirmLock)
        {
            _confirmedOperations.Clear();
            _correctionRequests.Clear();
        }
    }

    private static void RestoreActInPlace(Act target, Act source)
    {
        target.ObjectId = source.ObjectId;
        target.ActType = source.ActType;
        target.NumberBase = source.NumberBase;
        target.NumberSuffix = source.NumberSuffix;
        target.WorkName = source.WorkName;
        target.Level1 = source.Level1;
        target.Level2 = source.Level2;
        target.Level3 = source.Level3;
        target.Elevation = source.Elevation;
        target.Axes = source.Axes;
        target.Quantity = source.Quantity;
        target.Unit = source.Unit;
        target.ProductionConditions = source.ProductionConditions;
        target.StartDate = source.StartDate;
        target.EndDate = source.EndDate;
        target.ActDate = source.ActDate;
        target.NextWorks = source.NextWorks;
        target.Copies = source.Copies;
        target.AdditionalInfo = source.AdditionalInfo;
        target.ManualAppendices = source.ManualAppendices;
        target.Note = source.Note;
        target.Status = source.Status;
        target.MarkedForGeneration = source.MarkedForGeneration;
        target.SortOrder = source.SortOrder;
        target.LegacyId = source.LegacyId;
        target.UpdatedAt = source.UpdatedAt;
        target.Lifecycle = source.Lifecycle.Copy();
        target.Signatories.Clear();
        foreach (var (r, id) in source.Signatories) target.Signatories[r] = id;
        target.DesignRefs.Clear();
        target.DesignRefs.AddRange(source.DesignRefs);
        target.Materials.Clear();
        target.Materials.AddRange(source.Materials.Select(m => m.Copy()));
        target.SupportingDocumentIds.Clear();
        target.SupportingDocumentIds.AddRange(source.SupportingDocumentIds);
        target.NormativeRefs.Clear();
        target.NormativeRefs.AddRange(source.NormativeRefs);
    }

    private bool HasConfirmedTransition(Guid actId, string actionCode, int revision, Guid? lifecycleRecordId, long currentObjectRevision)
    {
        lock (_confirmLock)
        {
            return _confirmedOperations.TryGetValue((actId, actionCode), out var op) &&
                   op.ObjectRevision == currentObjectRevision &&
                   op.BaseRevision == revision &&
                   op.LifecycleRecordId == lifecycleRecordId;
        }
    }

    private bool HasConfirmedDelete(Guid actId, Act savedAct, long currentObjectRevision)
    {
        string expectedFp = ActLifecycleRules.StateFingerprint(savedAct, ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode);
        Guid? expectedRecId = savedAct.Lifecycle.CurrentSigning?.SigningId ?? savedAct.Lifecycle.CurrentRelease?.ReleaseId;
        lock (_confirmLock)
        {
            return _confirmedOperations.TryGetValue((actId, ActLifecycleRules.DeleteReleasedOrSignedConfirmationCode), out var op) &&
                   op.ObjectRevision == currentObjectRevision &&
                   op.BaseRevision == savedAct.Lifecycle.RevisionNumber &&
                   op.LifecycleRecordId == expectedRecId &&
                   string.Equals(op.ConfirmationFingerprint, expectedFp, StringComparison.Ordinal);
        }
    }

    private void ClearConfirmedTransitions(IEnumerable<Guid> actIds)
    {
        var ids = actIds.ToHashSet();
        if (ids.Count == 0) return;
        lock (_confirmLock)
        {
            var keysToRemove = _confirmedOperations.Keys.Where(k => ids.Contains(k.ActId)).ToArray();
            foreach (var key in keysToRemove)
                _confirmedOperations.Remove(key);
            foreach (var id in ids)
                _correctionRequests.Remove(id);
        }
    }

    private T ExecuteUnderNumberLock<T>(Func<ConstructionNumberSnapshot?, T> action)
    {
        if (session.ConstructionNumbers is null)
            return action(null);
        return session.ConstructionNumbers.ExecuteLocked(session.Location, snapshot => action(snapshot));
    }

    private static bool BelongsToCatalogObject(Act act, ObjectCatalog catalog) =>
        act.ObjectId != Guid.Empty && catalog.Site.Id != Guid.Empty && act.ObjectId == catalog.Site.Id;

    private void ValidateCatalogAndLibrary(ObjectCatalog catalog, LibraryChanges libraryChanges, Guid expectedObjectId, List<CommandDiagnostic> diagnostics)
    {
        void CheckUnique<T>(IEnumerable<T> items, Func<T, Guid> idSelector, string entityKind)
        {
            var set = new HashSet<Guid>();
            foreach (var item in items)
            {
                if (item is null) continue;
                var id = idSelector(item);
                if (id == Guid.Empty || !set.Add(id))
                {
                    diagnostics.Add(new("save.duplicate_catalog_id", DiagnosticSeverity.Error, entityKind, id, "Id",
                        $"Некорректный или дублирующийся идентификатор в справочнике ({entityKind})."));
                }
            }
        }

        CheckUnique(catalog.ObjectMaterials, m => m.Id, "ObjectMaterial");
        CheckUnique(catalog.SupportingDocuments, d => d.Id, "SupportingDocument");
        CheckUnique(catalog.DesignDocuments, d => d.Id, "DesignDocument");
        CheckUnique(catalog.Assignments, a => a.Id, "PersonAssignment");
        CheckUnique(catalog.Organizations, o => o.Id, "Organization");
        CheckUnique(catalog.Persons, p => p.Id, "Person");
        CheckUnique(catalog.Materials, m => m.Id, "Material");
        CheckUnique(catalog.NormativeDocuments, n => n.Id, "NormativeDocument");

        foreach (var om in catalog.ObjectMaterials)
        {
            if (om.ObjectId == Guid.Empty)
                om.ObjectId = expectedObjectId;
            else if (om.ObjectId != expectedObjectId)
            {
                diagnostics.Add(new("save.catalog_object_mismatch", DiagnosticSeverity.Error, "ObjectMaterial", om.Id, nameof(om.ObjectId),
                    "Материал объекта принадлежит другому объекту."));
            }
            CheckUnique(om.Documents, d => d.Id, "MaterialDocument");
        }

        foreach (var sup in catalog.SupportingDocuments)
        {
            if (sup.ObjectId == Guid.Empty)
                sup.ObjectId = expectedObjectId;
            else if (sup.ObjectId != expectedObjectId)
            {
                diagnostics.Add(new("save.catalog_object_mismatch", DiagnosticSeverity.Error, "SupportingDocument", sup.Id, nameof(sup.ObjectId),
                    "Исполнительный документ принадлежит другому объекту."));
            }
        }

        foreach (var des in catalog.DesignDocuments)
        {
            if (des.ObjectId == Guid.Empty)
                des.ObjectId = expectedObjectId;
        }

        foreach (var assignment in catalog.Assignments)
        {
            if (assignment.ObjectId is { } aid && aid != Guid.Empty && aid != expectedObjectId)
            {
                diagnostics.Add(new("save.catalog_object_mismatch", DiagnosticSeverity.Error, "PersonAssignment", assignment.Id, nameof(assignment.ObjectId),
                    "Назначение подписанта принадлежит другому объекту."));
            }
        }

        void CheckLibraryPair<T>(IReadOnlyCollection<T> upsertsList, IReadOnlyCollection<Guid>? deletesList, Func<T, Guid> idSelector, string kind)
        {
            var upIds = new HashSet<Guid>();
            foreach (var item in upsertsList)
            {
                if (item is null) continue;
                var id = idSelector(item);
                if (id == Guid.Empty || !upIds.Add(id))
                {
                    diagnostics.Add(new("save.duplicate_library_id", DiagnosticSeverity.Error, kind, id, "Id",
                        $"Дублирующийся или пустой идентификатор в изменениях общей библиотеки ({kind})."));
                }
            }
            if (deletesList is null) return;
            var delIds = new HashSet<Guid>();
            foreach (var delId in deletesList)
            {
                if (delId == Guid.Empty || !delIds.Add(delId))
                {
                    diagnostics.Add(new("save.duplicate_library_delete", DiagnosticSeverity.Error, kind, delId, "Id",
                        $"Дублирующийся или пустой идентификатор удаления в общей библиотеке ({kind})."));
                }
                if (upIds.Contains(delId))
                {
                    diagnostics.Add(new("save.contradictory_library_change", DiagnosticSeverity.Error, kind, delId, "Id",
                        $"Запись общей библиотеки ({kind}) одновременно указана на сохранение и удаление."));
                }
            }
        }

        CheckLibraryPair(libraryChanges.Materials, libraryChanges.MaterialDeletes, m => m.Id, "Material");
        CheckLibraryPair(libraryChanges.Normative, libraryChanges.NormativeDeletes, n => n.Id, "NormativeDocument");
        CheckLibraryPair(libraryChanges.Organizations, libraryChanges.OrganizationDeletes, o => o.Id, "Organization");
        CheckLibraryPair(libraryChanges.Persons, libraryChanges.PersonDeletes, p => p.Id, "Person");
    }

    private static void ValidateActReferences(Act act, ObjectCatalog catalog, List<CommandDiagnostic> diagnostics)
    {
        bool isProtected = act.Status is ActStatus.Signed or ActStatus.Cancelled;

        foreach (var (role, assignmentId) in act.Signatories)
        {
            if (catalog.Assignment(assignmentId) is null)
            {
                diagnostics.Add(new CommandDiagnostic(
                    isProtected ? "lifecycle.protected_act_link_removed" : "save.dangling_signatory",
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    role.ToString(),
                    isProtected
                        ? "Нельзя удалить назначение подписанта, используемое в подписанном или отменённом акте."
                        : "Назначение подписанта акта отсутствует в справочнике объекта."));
            }
        }

        var seenMaterials = new HashSet<Guid>();
        foreach (var material in act.Materials)
        {
            if (!seenMaterials.Add(material.ObjectMaterialId))
            {
                diagnostics.Add(new CommandDiagnostic(
                    "save.duplicate_act_material",
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    nameof(Act.Materials),
                    "Один и тот же материал объекта повторяется в составе акта."));
            }

            if (catalog.ObjectMaterial(material.ObjectMaterialId) is not { } om)
            {
                diagnostics.Add(new CommandDiagnostic(
                    isProtected ? "lifecycle.protected_act_link_removed" : "save.dangling_material",
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    nameof(Act.Materials),
                    isProtected
                        ? "Нельзя удалить материал объекта, используемый в подписанном или отменённом акте."
                        : "Материал акта отсутствует в составе материалов объекта."));
                continue;
            }

            var allowed = catalog.DocumentsOf(om).Select(d => d.Id).ToHashSet();
            foreach (var docId in material.DocumentIds)
            {
                if (!allowed.Contains(docId))
                {
                    diagnostics.Add(new CommandDiagnostic(
                        isProtected ? "lifecycle.protected_act_link_removed" : "save.invalid_material_document_link",
                        DiagnosticSeverity.Error,
                        "Act",
                        act.Id,
                        nameof(Act.Materials),
                        isProtected
                            ? "Нельзя исключить или удалить документ материала, используемый в подписанном или отменённом акте."
                            : "Ссылка на документ материала не относится к доступным на объекте документам выбранного материала."));
                }
            }
        }

        foreach (var supId in act.SupportingDocumentIds)
        {
            if (catalog.SupportingDocument(supId) is null)
            {
                diagnostics.Add(new CommandDiagnostic(
                    isProtected ? "lifecycle.protected_act_link_removed" : "save.dangling_supporting_document",
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    nameof(Act.SupportingDocumentIds),
                    isProtected
                        ? "Нельзя удалить исполнительную схему или протокол, используемые в подписанном или отменённом акте."
                        : "Исполнительный документ акта отсутствует в справочнике объекта."));
            }
        }

        foreach (var desRef in act.DesignRefs)
        {
            if (catalog.DesignDocument(desRef.DesignDocumentId) is null)
            {
                diagnostics.Add(new CommandDiagnostic(
                    isProtected ? "lifecycle.protected_act_link_removed" : "save.dangling_design_document",
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    nameof(Act.DesignRefs),
                    isProtected
                        ? "Нельзя удалить документ РД, используемый в подписанном или отменённом акте."
                        : "Документ РД акта отсутствует в справочнике объекта."));
            }
        }
    }
}
