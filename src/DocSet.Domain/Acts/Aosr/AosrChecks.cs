using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Domain.Acts.Aosr;

public enum IssueSeverity
{
    /// <summary>Корректный документ сформировать нельзя — генерация не выполняется.</summary>
    Error,

    /// <summary>Документ сформируется, но стоит проверить; пользователь может продолжить.</summary>
    Warning,
}

public sealed record AosrIssue(IssueSeverity Severity, string Message)
{
    public string Code { get; init; } = "act.check";
    public string EntityKind { get; init; } = "Act";
    public Guid? EntityId { get; init; }
    public string? Field { get; init; }

    public override string ToString() => (Severity == IssueSeverity.Error ? "Ошибка: " : "Предупреждение: ") + Message;
}

/// <summary>
/// Единые доменные проверки данных АОСР. При <paramref name="strictFinal"/> = true применяются строгие
/// критерии окончательного выпуска (уровень 3); при false — диагностика для предпросмотра/черновика (уровень 2).
/// Файлы, шаблоны и уникальность номера по строительству проверяются в Application поверх этих правил.
/// </summary>
public static class AosrChecks
{
    public static IReadOnlyList<AosrIssue> Check(Act act, ObjectCatalog catalog) => Check(act, catalog, strictFinal: false);

    public static IReadOnlyList<AosrIssue> Check(Act act, ObjectCatalog catalog, bool strictFinal)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(catalog);
        var issues = new List<AosrIssue>();
        void Add(IssueSeverity severity, string code, string message, string? field = null, string entityKind = "Act", Guid? entityId = null)
            => issues.Add(new AosrIssue(severity, message) { Code = code, Field = field, EntityKind = entityKind, EntityId = entityId ?? act.Id });
        void Error(string code, string m, string? field = null, string entityKind = "Act", Guid? entityId = null)
            => Add(IssueSeverity.Error, code, m, field, entityKind, entityId);
        void FinalOrWarn(string code, string m, string? field = null, string entityKind = "Act", Guid? entityId = null)
            => Add(strictFinal ? IssueSeverity.Error : IssueSeverity.Warning, code, m, field, entityKind, entityId);
        void Warn(string code, string m, string? field = null, string entityKind = "Act", Guid? entityId = null)
            => Add(IssueSeverity.Warning, code, m, field, entityKind, entityId);

        if (act.ActType != ActTypes.Aosr)
        {
            Error("act.type.unsupported", $"формируется только АОСР, а это «{act.ActType}»", nameof(Act.ActType));
        }

        if (act.ObjectId != Guid.Empty && catalog.Site.Id != Guid.Empty && act.ObjectId != catalog.Site.Id)
        {
            Error("act.object.mismatch", "акт принадлежит другому объекту", nameof(Act.ObjectId));
        }

        if (!ActNumbering.HasAssignedNumber(act, catalog.Site.Settings.NumberMask))
        {
            FinalOrWarn("act.number.missing", "нет номера акта", nameof(Act.NumberBase));
        }

        if (act.WorkName.Trim().Length == 0)
        {
            FinalOrWarn("act.work_name.missing", "нет наименования работ (п. 1)", nameof(Act.WorkName));
        }

        if (act.ActDate is null)
        {
            FinalOrWarn("act.date.missing", "нет даты акта", nameof(Act.ActDate));
        }

        if (act.StartDate is null || act.EndDate is null)
        {
            FinalOrWarn("act.work_dates.missing", "не указаны даты начала и/или окончания работ (п. 5)", nameof(Act.StartDate));
        }
        else if (act.EndDate < act.StartDate)
        {
            FinalOrWarn("act.dates.end_before_start", "дата окончания работ раньше даты начала", nameof(Act.EndDate));
        }

        if (act.ActDate is { } ad && act.EndDate is { } ed && ad < ed)
        {
            FinalOrWarn("act.dates.act_before_end", "дата акта раньше окончания работ", nameof(Act.ActDate));
        }

        if (catalog.Organization(catalog.Site.CustomerId) is null)
        {
            FinalOrWarn("org.customer.missing", "в карточке объекта не выбран застройщик / технический заказчик", nameof(ObjectSite.CustomerId), "ObjectSite", catalog.Site.Id);
        }

        if (catalog.Organization(catalog.Site.GeneralContractorId) is null)
        {
            FinalOrWarn("org.contractor.missing", "в карточке объекта не выбрано лицо, осуществляющее строительство", nameof(ObjectSite.GeneralContractorId), "ObjectSite", catalog.Site.Id);
        }

        foreach (var role in new[] { SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor })
        {
            if (!act.Signatories.TryGetValue(role, out var id) || catalog.Assignment(id) is null)
            {
                FinalOrWarn("signatory.missing", $"не выбран подписант «{SignatoryRoles.Title(role)}»", role.ToString());
            }
        }

        foreach (var (role, assignmentId) in act.Signatories)
        {
            if (catalog.Assignment(assignmentId) is not { } assignment)
            {
                FinalOrWarn("signatory.assignment_missing", $"назначение подписанта «{SignatoryRoles.Title(role)}» отсутствует в справочнике", role.ToString(), "PersonAssignment", assignmentId);
                continue;
            }

            if (act.ActDate is { } actDate && !assignment.IsValidOn(actDate))
            {
                FinalOrWarn("signatory.assignment_expired", $"назначение подписанта «{SignatoryRoles.Title(role)}» не действует на дату акта {actDate:dd.MM.yyyy}", role.ToString(), "PersonAssignment", assignmentId);
            }
        }

        if (!act.DesignRefs.Any(r => r.InPoint2 && catalog.DesignDocument(r.DesignDocumentId) is not null))
        {
            FinalOrWarn("design.point2_missing", "не выбрана РД для п. 2", nameof(Act.DesignRefs));
        }

        foreach (var reference in act.DesignRefs.Where(r => catalog.DesignDocument(r.DesignDocumentId) is null))
        {
            FinalOrWarn("design.missing_ref", "выбранная редакция РД отсутствует в справочнике объекта", nameof(Act.DesignRefs), "DesignDocument", reference.DesignDocumentId);
        }

        if (act.NormativeRefs.Count == 0 && !act.DesignRefs.Any(r => r.InPoint6 && catalog.DesignDocument(r.DesignDocumentId) is not null))
        {
            FinalOrWarn("normative.point6_missing", "п. 6 пуст: не выбраны ни НТД, ни РД", nameof(Act.NormativeRefs));
        }

        foreach (var item in act.Materials)
        {
            if (catalog.Resolve(item) is not { } resolved)
            {
                FinalOrWarn("material.missing_ref", "материал акта удалён с объекта — не печатается", nameof(Act.Materials), "ObjectMaterial", item.ObjectMaterialId);
                continue;
            }

            var (name, documents) = resolved;
            var availableIds = documents.Select(d => d.Id).ToHashSet();
            foreach (var missingDoc in item.DocumentIds.Where(docId => !availableIds.Contains(docId)))
            {
                FinalOrWarn("material.document_missing_ref", $"выбранный документ материала «{name}» отсутствует в составе объекта", nameof(Act.Materials), "MaterialDocument", missingDoc);
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                FinalOrWarn("material.name_missing", "у материала акта не указано наименование", nameof(Act.Materials), "ObjectMaterial", item.ObjectMaterialId);
            }

            if (documents.Count == 0)
            {
                FinalOrWarn("material.documents_missing", $"у материала «{name}» не выбрано ни одного документа о качестве", nameof(Act.Materials), "ObjectMaterial", item.ObjectMaterialId);
            }

            foreach (var d in documents.Where(d => d.Number.Trim().Length == 0))
            {
                Warn("material.document_number_missing", $"документ «{d.Kind}» материала «{name}» без номера (обычно «б/н»)", nameof(Act.Materials), "MaterialDocument", d.Id);
            }
        }

        foreach (var id in act.SupportingDocumentIds.Where(id => catalog.SupportingDocument(id) is null))
        {
            FinalOrWarn("supporting.missing_ref", "исполнительный документ акта удалён из библиотеки — не печатается", nameof(Act.SupportingDocumentIds), "SupportingDocument", id);
        }

        return issues;
    }
}
