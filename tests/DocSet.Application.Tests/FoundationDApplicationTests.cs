using DocSet.Application.Acts;
using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Tests;

public sealed class FoundationDApplicationTests
{
    [Theory]
    [InlineData(ActStatus.Draft)]
    [InlineData(ActStatus.Ready)]
    [InlineData(ActStatus.Signed)]
    [InlineData(ActStatus.Cancelled)]
    public void Safe_copy_from_every_status_clears_number_resets_lifecycle_and_copies_all_dates(ActStatus sourceStatus)
    {
        var (catalog, source, om, doc1, doc2, scheme, protocol, design, assignment) = BuildRichAct(sourceStatus);
        var copyTime = source.CreatedAt.AddHours(3);

        var copy = source.Copy(ActCopyOptions.Full, catalog, copyTime);

        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal(source.ObjectId, copy.ObjectId);
        Assert.Null(copy.LegacyId);
        Assert.Null(copy.NumberBase);
        Assert.Equal(string.Empty, copy.NumberSuffix);
        Assert.Equal(string.Empty, ActNumbering.FinalNumber(copy, catalog.Site.Settings.NumberMask));
        Assert.Equal(ActStatus.Draft, copy.Status);
        Assert.False(copy.MarkedForGeneration);

        // Все предметные даты скопированы, служебные — сформированы заново.
        Assert.Equal(source.StartDate, copy.StartDate);
        Assert.Equal(source.EndDate, copy.EndDate);
        Assert.Equal(source.ActDate, copy.ActDate);
        Assert.Equal(copyTime, copy.CreatedAt);
        Assert.Equal(copyTime, copy.UpdatedAt);
        Assert.NotEqual(source.CreatedAt, copy.CreatedAt);

        // История выпуска и подписания не наследуется.
        Assert.Equal(1, copy.Lifecycle.RevisionNumber);
        Assert.Null(copy.Lifecycle.CurrentRelease);
        Assert.Null(copy.Lifecycle.CurrentSigning);
        Assert.Null(copy.Lifecycle.ActiveCorrection);
        Assert.Empty(copy.Lifecycle.ReleaseHistory);
        Assert.Empty(copy.Lifecycle.SignedHistory);
        Assert.Empty(copy.Lifecycle.Corrections);
        Assert.Empty(copy.Lifecycle.Cancellations);

        // Полный состав связей перенесён и независим.
        Assert.Equal(source.WorkName, copy.WorkName);
        Assert.Equal(source.Quantity, copy.Quantity);
        Assert.Equal(source.Unit, copy.Unit);
        Assert.Equal(assignment.Id, copy.Signatories[SignatoryRole.GeneralContractor]);
        Assert.Contains(copy.DesignRefs, r => r.DesignDocumentId == design.Id);
        Assert.Single(copy.NormativeRefs);
        Assert.Equal([scheme.Id, protocol.Id], copy.SupportingDocumentIds);
        Assert.Equal(new[] { doc1.Id, doc2.Id }.Order(), copy.Materials.Single(m => m.ObjectMaterialId == om.Id).DocumentIds.Order());

        // Независимость редактирования копии и оригинала.
        copy.WorkName = "Изменённая копия";
        copy.Materials[0].DocumentIds.Remove(doc1.Id);
        copy.SupportingDocumentIds.Clear();
        copy.Signatories.Clear();
        Assert.Equal("Монтаж магистрали", source.WorkName);
        Assert.Contains(doc1.Id, source.Materials[0].DocumentIds);
        Assert.Equal(2, source.SupportingDocumentIds.Count);
        Assert.Single(source.Signatories);
    }

    [Fact]
    public void Copy_options_handle_partial_selection_and_material_document_dependency()
    {
        var (catalog, source, om, doc1, _, scheme, protocol, _, _) = BuildRichAct(ActStatus.Signed);
        // Отключили материалы, но оставили MaterialDocuments = true -> нормализация исключает висячие документы материалов.
        var withoutMaterials = new ActCopyOptions(
            BasicRequisites: false,
            Dates: true,
            VolumesAndUnits: false,
            Materials: false,
            MaterialDocuments: true,
            DesignDocuments: false,
            Normatives: false,
            Schemes: true,
            Protocols: false,
            Signatories: false,
            AdditionalInfo: false);

        var copy1 = source.Copy(withoutMaterials, catalog);
        Assert.Equal(string.Empty, copy1.WorkName);
        Assert.Null(copy1.Quantity);
        Assert.Equal(source.ActDate, copy1.ActDate);
        Assert.Empty(copy1.Materials);
        Assert.Empty(copy1.DesignRefs);
        Assert.Empty(copy1.NormativeRefs);
        Assert.Empty(copy1.Signatories);
        Assert.Equal([scheme.Id], copy1.SupportingDocumentIds);

        // Включили материалы без документов материалов + только протоколы.
        var materialsNoDocs = new ActCopyOptions(
            BasicRequisites: true,
            Dates: false,
            VolumesAndUnits: true,
            Materials: true,
            MaterialDocuments: false,
            DesignDocuments: false,
            Normatives: false,
            Schemes: false,
            Protocols: true,
            Signatories: false,
            AdditionalInfo: false);

        var copy2 = source.Copy(materialsNoDocs, catalog);
        Assert.Null(copy2.StartDate);
        Assert.Null(copy2.EndDate);
        Assert.Null(copy2.ActDate);
        Assert.Single(copy2.Materials);
        Assert.Equal(om.Id, copy2.Materials[0].ObjectMaterialId);
        Assert.Empty(copy2.Materials[0].DocumentIds);
        Assert.Equal([protocol.Id], copy2.SupportingDocumentIds);
        Assert.Contains(doc1.Id, source.Materials[0].DocumentIds);
    }

    [Fact]
    public void ActGridEditor_CopyActs_preserves_order_and_is_single_grouped_undo_step()
    {
        var (catalog, source1, _, _, _, _, _, _, _) = BuildRichAct(ActStatus.Signed);
        var source2 = source1.CloneSnapshot();
        var act2 = new Act
        {
            ObjectId = source1.ObjectId,
            NumberBase = 20,
            WorkName = "Второй акт",
            Status = ActStatus.Ready,
            StartDate = new(2026, 9, 10),
            EndDate = new(2026, 9, 11),
            ActDate = new(2026, 9, 12),
        };
        var context = ActRowContext.For(catalog);
        var editor = new ActGridEditor();
        var row1 = new ActRow(source1, context);
        var row2 = new ActRow(act2, context);
        editor.Load([row1, row2]);

        var copies = editor.CopyActs([row2, row1], ActCopyOptions.Full, catalog);
        Assert.Equal(2, copies.Count);
        Assert.Equal(4, editor.Rows.Count);
        Assert.Equal(source1.WorkName, copies[0].WorkName);
        Assert.Equal(act2.WorkName, copies[1].WorkName);
        Assert.All(copies, c =>
        {
            Assert.Equal(string.Empty, c.FinalNumber);
            Assert.Equal("Черновик", c.Status);
            Assert.False(c.IsSelected);
        });

        Assert.True(editor.Undo());
        Assert.Equal(2, editor.Rows.Count);
        Assert.True(editor.Redo());
        Assert.Equal(4, editor.Rows.Count);
    }

    [Fact]
    public void Lifecycle_transitions_enforce_all_allowed_and_disallowed_paths_and_signed_correction()
    {
        var act = new Act { NumberBase = 5, WorkName = "Монтаж", Status = ActStatus.Draft };
        bool hasFinalRelease = false;
        IReadOnlyList<CommandDiagnostic> readiness = [];

        // Draft -> Signed без официального выпуска запрещён.
        var signBlocked = ActLifecycleRules.TransitionStatus(act, ActStatus.Signed, "5", _ => hasFinalRelease, _ => readiness);
        Assert.Equal(CommandStatus.Blocked, signBlocked.Status);
        Assert.Contains(signBlocked.Errors, e => e.Code == "lifecycle.sign.requires_final_release");
        Assert.Equal(ActStatus.Draft, act.Status);

        // Draft -> Ready допускается.
        var ready = ActLifecycleRules.TransitionStatus(act, ActStatus.Ready, "5", _ => hasFinalRelease, _ => readiness);
        Assert.True(ready.IsSuccess);
        Assert.Equal(ActStatus.Ready, act.Status);

        // Ready -> Signed после официального выпуска разрешён.
        hasFinalRelease = true;
        act.Lifecycle.CurrentRelease = new ActReleaseRecord(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, "5", "HASH", "generated/acts/5", 1);
        var signed = ActLifecycleRules.TransitionStatus(act, ActStatus.Signed, "5", _ => hasFinalRelease, _ => readiness);
        Assert.True(signed.IsSuccess);
        Assert.Equal(ActStatus.Signed, act.Status);
        Assert.NotNull(act.Lifecycle.CurrentSigning);
        var originalSigningId = act.Lifecycle.CurrentSigning!.SigningId;

        // Signed -> Ready напрямую запрещён.
        var directReady = ActLifecycleRules.TransitionStatus(act, ActStatus.Ready, "5", _ => hasFinalRelease, _ => readiness);
        Assert.Equal(CommandStatus.Blocked, directReady.Status);
        Assert.Equal(ActStatus.Signed, act.Status);

        // Первая попытка редактирования подписанного акта требует подтверждения.
        var needConfirm = ActLifecycleRules.BeginSignedCorrection(act, "5");
        Assert.Equal(CommandStatus.ConfirmationRequired, needConfirm.Status);
        Assert.Equal(ActStatus.Signed, act.Status);

        // После подтверждения создаётся редакция 2 (Черновик), а прежнее подписание сохраняется в истории.
        var confirmed = ActLifecycleRules.BeginSignedCorrection(act, "5", needConfirm.Confirmation!.Fingerprint, "Уточнение объёма");
        Assert.True(confirmed.IsSuccess);
        Assert.Equal(ActStatus.Draft, act.Status);
        Assert.Equal(2, act.Lifecycle.RevisionNumber);
        Assert.Null(act.Lifecycle.CurrentSigning);
        Assert.NotNull(act.Lifecycle.ActiveCorrection);
        Assert.Contains(act.Lifecycle.SignedHistory, s => s.SigningId == originalSigningId);
        // Повторного подтверждения для той же рабочей редакции не требуется.
        Assert.False(ActLifecycleRules.RequiresSignedEditConfirmation(act));

        // Отмена и запрещённые переходы из Cancelled.
        var cancelled = ActLifecycleRules.TransitionStatus(act, ActStatus.Cancelled, "5", _ => hasFinalRelease, _ => readiness);
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(ActStatus.Cancelled, act.Status);
        Assert.Equal(CommandStatus.Blocked, ActLifecycleRules.TransitionStatus(act, ActStatus.Ready, "5", _ => hasFinalRelease, _ => readiness).Status);
        Assert.Equal(CommandStatus.Blocked, ActLifecycleRules.TransitionStatus(act, ActStatus.Signed, "5", _ => hasFinalRelease, _ => readiness).Status);

        // Повторное открытие Cancelled -> Draft требует подтверждения, сохраняет историю и не подписывает автоматически.
        var reopenPrompt = ActLifecycleRules.TransitionStatus(act, ActStatus.Draft, "5", _ => hasFinalRelease, _ => readiness);
        Assert.Equal(CommandStatus.ConfirmationRequired, reopenPrompt.Status);
        var reopened = ActLifecycleRules.TransitionStatus(act, ActStatus.Draft, "5", _ => hasFinalRelease, _ => readiness, reopenPrompt.Confirmation!.Fingerprint);
        Assert.True(reopened.IsSuccess);
        Assert.Equal(ActStatus.Draft, act.Status);
        Assert.Null(act.Lifecycle.CurrentSigning);
        Assert.NotNull(act.Lifecycle.Cancellations.Last().ReopenedAt);
    }

    [Fact]
    public void Number_policy_normalizes_case_and_whitespace_but_distinguishes_alphanumeric_variants()
    {
        var mask = new[] { "", ActNumberFields.Number, "-", ActNumberFields.Suffix };
        var a = new Act { NumberBase = 12, NumberSuffix = "вк" };
        var b = new Act { NumberBase = 12, NumberSuffix = " ВК " };
        var c = new Act { NumberBase = 12, NumberSuffix = "ОВ" };
        var empty = new Act { NumberBase = null, NumberSuffix = "" };
        var maskedEmpty = new Act { NumberBase = null, NumberSuffix = "", Level1 = "Секция 1" };

        Assert.Equal(ActNumbering.ComparisonKey(a, mask), ActNumbering.ComparisonKey(b, mask));
        Assert.NotEqual(ActNumbering.ComparisonKey(a, mask), ActNumbering.ComparisonKey(c, mask));
        Assert.Null(ActNumbering.ComparisonKey(empty, mask));
        Assert.Equal(string.Empty, ActNumbering.FinalNumber(maskedEmpty, ["К(", ActNumberFields.Level1, ")-", ActNumberFields.Number]));
        Assert.Null(ActNumbering.ComparisonKey(maskedEmpty, ["К(", ActNumberFields.Level1, ")-", ActNumberFields.Number]));
    }

    private static (ObjectCatalog Catalog, Act Source, ObjectMaterial Om, MaterialDocument Doc1, MaterialDocument Doc2,
        SupportingDocument Scheme, SupportingDocument Protocol, DesignDocument Design, PersonAssignment Assignment)
        BuildRichAct(ActStatus status)
    {
        var site = new ObjectSite
        {
            Name = "Синтетический объект",
            Settings = ObjectSettings.Default with { NumberMask = ["К(", ActNumberFields.Level1, ")-", ActNumberFields.Number, "-", ActNumberFields.Suffix] },
        };
        var org = new Organization { Name = "ООО «Синтетика»" };
        var person = new Person { FullName = "Тестов Тест Тестович" };
        var assignment = new PersonAssignment { PersonId = person.Id, OrganizationId = org.Id, ObjectId = site.Id, Position = "Инженер" };
        var card = new Material { Name = "Труба" };
        var doc1 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "П-1" };
        var doc2 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Сертификат", Number = "С-2" };
        var om = new ObjectMaterial { ObjectId = site.Id, MaterialId = card.Id, DisplayName = "Труба ПНД", Documents = { doc1, doc2 } };
        var scheme = new SupportingDocument { ObjectId = site.Id, Kind = SupportingDocumentKind.ExecutiveScheme, Number = "ИС-1", Title = "Схема" };
        var protocol = new SupportingDocument { ObjectId = site.Id, Kind = SupportingDocumentKind.TestReport, Number = "ПТ-1", Title = "Протокол" };
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1", Section = "ВК", Revision = "1" };
        var norm = new NormativeDocument { Designation = "СП 73", Title = "Внутренние сети" };
        var catalog = new ObjectCatalog(site, [org], [person], [assignment], [card], [om], [scheme, protocol], [design], [norm]);

        var created = new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero);
        var act = new Act
        {
            ObjectId = site.Id,
            LegacyId = 77,
            NumberBase = 15,
            NumberSuffix = "ВК",
            WorkName = "Монтаж магистрали",
            Level1 = "С1",
            Quantity = 42.5m,
            Unit = "м",
            StartDate = new(2026, 9, 1),
            EndDate = new(2026, 9, 2),
            ActDate = new(2026, 9, 3),
            Copies = "3",
            AdditionalInfo = "Доп",
            ManualAppendices = "Фото",
            Note = "Примечание",
            Status = status,
            MarkedForGeneration = true,
            CreatedAt = created,
            UpdatedAt = created,
            Lifecycle = new ActLifecycleState
            {
                RevisionNumber = 3,
                CurrentRelease = new ActReleaseRecord(Guid.NewGuid(), Guid.NewGuid(), created, "К(С1)-15-ВК", "H1", "generated/acts/15", 3),
                CurrentSigning = status == ActStatus.Signed ? new ActSigningRecord(Guid.NewGuid(), created, 3, Guid.NewGuid(), Guid.NewGuid(), "К(С1)-15-ВК") : null,
            },
        };
        act.Lifecycle.ReleaseHistory.Add(act.Lifecycle.CurrentRelease!);
        if (act.Lifecycle.CurrentSigning is not null) act.Lifecycle.SignedHistory.Add(act.Lifecycle.CurrentSigning);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.AddMaterial(om.Id, [doc1.Id, doc2.Id]);
        act.AddDesign(design.Id, true, true);
        act.NormativeRefs.Add(new ActNormativeRef(norm.Id, norm.DisplayText));
        act.SupportingDocumentIds.AddRange([scheme.Id, protocol.Id]);
        return (catalog, act, om, doc1, doc2, scheme, protocol, design, assignment);
    }
}
