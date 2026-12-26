using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Tests;

/// <summary>
/// Регрессионные модульные тесты Foundation D.1 (D-03, D-05):
/// привязка подтверждений к действию/редакции/содержимому, совпадение ActId в разных БД строительства
/// и неназначенный итоговый номер копии для масок без NumberBase и с LegacyId.
/// </summary>
public sealed class FoundationD1ApplicationTests
{
    [Fact]
    public void D03_Confirmation_token_is_bound_to_specific_action_entity_revision_and_content()
    {
        var siteId = Guid.NewGuid();
        var release = new ActReleaseRecord(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, "10", "hash-1", "generated/acts/10", 1);
        var signing = new ActSigningRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, release.InputVersionId, release.ReleaseId, "10", "Подписан");
        var act = new Act
        {
            ObjectId = siteId,
            NumberBase = 10,
            WorkName = "Исходная подписанная работа",
            Status = ActStatus.Signed,
            Lifecycle = new ActLifecycleState
            {
                RevisionNumber = 1,
                CurrentRelease = release,
                CurrentSigning = signing,
                ReleaseHistory = { release },
                SignedHistory = { signing },
            },
        };

        // 1. Получаем токен подтверждения РЕДАКТИРОВАНИЯ подписанного акта.
        var editPrompt = ActLifecycleRules.BeginSignedCorrection(act, "10");
        Assert.Equal(CommandStatus.ConfirmationRequired, editPrompt.Status);
        string editToken = editPrompt.Confirmation!.Fingerprint!;

        // 2. Попытка использовать токен редактирования для ОТМЕНЫ того же акта должна быть отклонена!
        var cancelAttempt = ActLifecycleRules.TransitionStatus(
            act,
            ActStatus.Cancelled,
            "10",
            _ => true,
            _ => [],
            confirmationToken: editToken);
        Assert.Equal(CommandStatus.ConfirmationRequired, cancelAttempt.Status);
        Assert.Equal(ActStatus.Signed, act.Status);

        // 3. Изменение содержимого акта до подтверждения делает ранее выданный токен недействительным!
        var mutated = act.CloneSnapshot();
        mutated.WorkName = "Изменённое содержимое до подтверждения";
        var staleAttempt = ActLifecycleRules.BeginSignedCorrection(mutated, "10", confirmationToken: editToken);
        Assert.Equal(CommandStatus.ConfirmationRequired, staleAttempt.Status);

        // 4. Подтверждение с актуальным токеном этого же действия проходит.
        var validCorrection = ActLifecycleRules.BeginSignedCorrection(act, "10", confirmationToken: editToken);
        Assert.True(validCorrection.IsSuccess);
        Assert.Equal(ActStatus.Draft, act.Status);
        Assert.Equal(2, act.Lifecycle.RevisionNumber);
    }

    [Fact]
    public void D05_CrossDb_conflict_is_detected_even_when_two_databases_share_the_same_ActId()
    {
        var siteId = Guid.NewGuid();
        var objectA = Guid.NewGuid();
        var objectB = Guid.NewGuid();
        var sharedActId = Guid.NewGuid();

        var site = new ObjectSite { Id = objectA, Name = "База А" };
        var catalog = new ObjectCatalog(site, [], [], [], [], [], [], [], []);
        var act = new Act
        {
            Id = sharedActId,
            ObjectId = objectA,
            NumberBase = 42,
            WorkName = "Работа в Базе А",
        };

        // В Базе Б того же строительства есть акт с ТЕМ ЖЕ ActId и тем же номером 42 (например, клон БД с перебитым ObjectId).
        var snapshot = new ConstructionNumberSnapshot(
            siteId,
            [new ConstructionActNumber(objectB, "База Б", sharedActId, ActTypes.Aosr, "42", "42", ActStatus.Draft, IsHistorical: false)],
            []);

        var diagnostics = ActNumberPolicy.CheckAct(act, catalog, [act], [], snapshot, strictVerification: true);
        Assert.Contains(diagnostics, d => d.Code == ActNumberPolicy.DuplicateConstructionCode && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void D05_Copy_of_act_has_unassigned_number_across_masks_without_NumberBase_and_with_LegacyId()
    {
        var siteId = Guid.NewGuid();
        var source = new Act
        {
            ObjectId = siteId,
            LegacyId = 43,
            NumberBase = 12,
            NumberSuffix = "КАН",
            Level1 = "Секция 3",
            Level2 = "Этаж 2",
            Level3 = "Помещение 5",
            WorkName = "Монтаж стояков",
            StartDate = new DateOnly(2026, 10, 1),
            EndDate = new DateOnly(2026, 10, 2),
            ActDate = new DateOnly(2026, 10, 3),
        };

        string[][] masks =
        [
            ["", ActNumberFields.Number],
            ["", ActNumberFields.LegacyId],
            ["АОСР-", ActNumberFields.Suffix, "-", ActNumberFields.LegacyId],
            ["", ActNumberFields.Level1, "/", ActNumberFields.Suffix],
            ["", ActNumberFields.Level1, "-", ActNumberFields.Level2],
            ["ФИКС-НОМЕР"],
        ];

        foreach (var mask in masks)
        {
            var site = new ObjectSite
            {
                Id = siteId,
                Settings = ObjectSettings.Default with { NumberMask = mask },
            };
            var catalog = new ObjectCatalog(site, [], [], [], [], [], [], [], []);
            var copy = source.Copy(ActCopyOptions.Full, catalog);

            Assert.False(ActNumbering.HasAssignedNumber(copy, mask), $"Маска [{string.Join(", ", mask)}] ошибочно посчитала номер копии назначенным.");
            Assert.Equal(string.Empty, ActNumbering.FinalNumber(copy, mask));
            Assert.Null(ActNumbering.ComparisonKey(copy, mask));
            // Предметные поля при этом сохранены по правилам владельца!
            Assert.Equal("Секция 3", copy.Level1);
            Assert.Equal(source.ActDate, copy.ActDate);
        }
    }

    [Fact]
    public void Lifecycle_ValidateMutation_rejects_arbitrary_revision_fictitious_corrections_cancellations_signing_and_history()
    {
        var siteId = Guid.NewGuid();
        var release = new ActReleaseRecord(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, "15", "hash-15", "generated/acts/15", 1);
        var signing = new ActSigningRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, release.InputVersionId, release.ReleaseId, "15", "Подписан");

        static IReadOnlyList<CommandDiagnostic> Check(Act? saved, Act current, bool hasFinalRelease = true, bool confirmed = false) =>
            ActLifecycleRules.ValidateMutation(
                saved,
                current,
                _ => hasFinalRelease,
                _ => [],
                (_, _) => confirmed);

        // 1. Произвольное увеличение RevisionNumber (новый акт и сохранённый Draft/Ready/Cancelled).
        var newWithHighRev = new Act { ObjectId = siteId, WorkName = "Новый", Lifecycle = new ActLifecycleState { RevisionNumber = 5 } };
        Assert.NotEmpty(Check(null, newWithHighRev));

        var savedDraft = new Act { ObjectId = siteId, NumberBase = 15, WorkName = "Черновик", Status = ActStatus.Draft };
        var bumpedDraft = savedDraft.CloneSnapshot();
        bumpedDraft.Lifecycle.RevisionNumber = 3;
        Assert.NotEmpty(Check(savedDraft, bumpedDraft));

        // 2. Фиктивные записи Corrections / ActiveCorrection без реальной корректировки подписанного акта.
        var fakeCorr = new ActCorrectionRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, 1, 2, ActStatus.Signed, signing, release, "Фиктивная");
        var newWithCorr = new Act { ObjectId = siteId, WorkName = "Новый с фиктивной корректировкой" };
        newWithCorr.Lifecycle.Corrections.Add(fakeCorr);
        Assert.NotEmpty(Check(null, newWithCorr));

        var draftWithCorr = savedDraft.CloneSnapshot();
        draftWithCorr.Lifecycle.Corrections.Add(fakeCorr);
        Assert.NotEmpty(Check(savedDraft, draftWithCorr));

        // 3. Фиктивные записи Cancellations без перевода акта в Cancelled.
        var fakeCancel = new ActCancellationRecord(Guid.NewGuid(), DateTimeOffset.UtcNow, ActStatus.Draft, null, null, "Фиктивная отмена");
        var draftWithCancel = savedDraft.CloneSnapshot();
        draftWithCancel.Lifecycle.Cancellations.Add(fakeCancel);
        Assert.NotEmpty(Check(savedDraft, draftWithCancel));

        var savedSigned = new Act
        {
            ObjectId = siteId,
            NumberBase = 15,
            WorkName = "Подписанный",
            Status = ActStatus.Signed,
            Lifecycle = new ActLifecycleState
            {
                RevisionNumber = 1,
                CurrentRelease = release,
                CurrentSigning = signing,
                ReleaseHistory = { release },
                SignedHistory = { signing },
            },
        };
        var correctedWithExtraCancel = savedSigned.CloneSnapshot();
        var prompt = ActLifecycleRules.BeginSignedCorrection(correctedWithExtraCancel, "15");
        Assert.True(ActLifecycleRules.BeginSignedCorrection(correctedWithExtraCancel, "15", prompt.Confirmation!.Fingerprint).IsSuccess);
        correctedWithExtraCancel.Lifecycle.Cancellations.Add(fakeCancel);
        Assert.NotEmpty(Check(savedSigned, correctedWithExtraCancel, confirmed: true));

        // 4. Изменение CurrentSigning и добавление лишней истории SignedHistory на отменённом акте или при корректировке.
        var savedCancelled = new Act
        {
            ObjectId = siteId,
            NumberBase = 15,
            WorkName = "Отменённый",
            Status = ActStatus.Cancelled,
            Lifecycle = new ActLifecycleState { RevisionNumber = 1, Cancellations = { fakeCancel } },
        };
        var cancelledWithSigning = savedCancelled.CloneSnapshot();
        cancelledWithSigning.Lifecycle.CurrentSigning = signing;
        Assert.NotEmpty(Check(savedCancelled, cancelledWithSigning));

        var cancelledWithHistory = savedCancelled.CloneSnapshot();
        cancelledWithHistory.Lifecycle.SignedHistory.Add(signing);
        Assert.NotEmpty(Check(savedCancelled, cancelledWithHistory));

        var correctedWithExtraSignHistory = savedSigned.CloneSnapshot();
        var prompt2 = ActLifecycleRules.BeginSignedCorrection(correctedWithExtraSignHistory, "15");
        Assert.True(ActLifecycleRules.BeginSignedCorrection(correctedWithExtraSignHistory, "15", prompt2.Confirmation!.Fingerprint).IsSuccess);
        correctedWithExtraSignHistory.Lifecycle.SignedHistory.Add(signing with { SigningId = Guid.NewGuid() });
        Assert.NotEmpty(Check(savedSigned, correctedWithExtraSignHistory, confirmed: true));
    }
}
