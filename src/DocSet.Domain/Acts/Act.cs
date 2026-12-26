using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Domain.Acts;

public enum ActStatus
{
    Draft,
    Ready,
    Signed,
    Cancelled,
}

public static class ActStatuses
{
    public static IReadOnlyList<string> Titles { get; } = ["Черновик", "Готов", "Подписан", "Отменён"];

    public static string Title(ActStatus status) => Titles[(int)status];

    public static bool TryParse(string text, out ActStatus status)
    {
        int i = Titles.ToList().FindIndex(t => string.Equals(t, text.Trim(), StringComparison.OrdinalIgnoreCase));
        status = i < 0 ? ActStatus.Draft : (ActStatus)i;
        return i >= 0;
    }
}

/// <summary>Вид акта (код типа legacy). В этом срезе генерируется только АОСР.</summary>
public static class ActTypes
{
    public const string Aosr = "АОСР";

    public static IReadOnlyList<string> All { get; } = [Aosr, "АООК", "АОУСИТО", "АОГРОКС", "АРООКС"];
}

/// <summary>
/// Материал в акте (уровень 3): материал объекта, документы, выбранные именно для этого акта, и необязательное название
/// только для этого акта. Документы печатаются в порядке «общие карточки, затем объектные». Снятие документа с акта
/// не меняет библиотеку, объект и другие акты; документ, добавленный позже, в уже созданные акты сам не попадает.
/// </summary>
public sealed class ActMaterial
{
    /// <summary>Материал объекта (<see cref="Library.ObjectMaterial"/>).</summary>
    public Guid ObjectMaterialId { get; init; }

    /// <summary>Документы (общие и объектные), включённые в этот акт.</summary>
    public HashSet<Guid> DocumentIds { get; init; } = [];

    /// <summary>ActDisplayNameOverride — название только для этого акта (обычно пусто).</summary>
    public string DisplayNameOverride { get; set; } = string.Empty;

    public bool Includes(Guid documentId) => DocumentIds.Contains(documentId);

    public ActMaterial Copy() => new() { ObjectMaterialId = ObjectMaterialId, DocumentIds = [.. DocumentIds], DisplayNameOverride = DisplayNameOverride };
}

/// <summary>
/// Запись РД в акте и её назначение: п. 2 (по какой документации выполнены работы) и/или п. 6 (требованиям какой
/// документации соответствуют). Сама запись РД одна в справочнике объекта и не дублируется. В legacy — всегда оба пункта.
/// </summary>
public sealed record ActDesignRef(Guid DesignDocumentId, bool InPoint2 = true, bool InPoint6 = true);

/// <summary>Ссылка на НТД: из справочника или свободный текст. В акт печатается <see cref="Text"/>.</summary>
public sealed record ActNormativeRef(Guid? NormativeDocumentId, string Text);

/// <summary>
/// Акт (строка «Базы актов»). Номер и полное наименование работ вычисляются (<see cref="ActNumbering"/>,
/// <see cref="ActWorkTitle"/>), тексты пунктов — проекция (<see cref="Aosr.AosrProjection"/>), они не хранятся.
/// Связи хранятся связями (по Id), а не текстом «[id]_…».
/// Обязательной сущности работы (Work/WorkEvent) нет: даты, объём и единица — в самом акте.
/// </summary>
public sealed class Act
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    /// <summary>id строки в legacy-книге (для сверки с Golden Case); у новых актов — null.</summary>
    public int? LegacyId { get; set; }

    public int SortOrder { get; set; }

    public string ActType { get; set; } = ActTypes.Aosr;

    /// <summary>«Номер акта» — числовая часть номера.</summary>
    public int? NumberBase { get; set; }

    /// <summary>«Суффикс акта»: «КАН», «ОВ».</summary>
    public string NumberSuffix { get; set; } = string.Empty;

    /// <summary>Наименование работ без уровней и осей (они добавляются в автоназвании).</summary>
    public string WorkName { get; set; } = string.Empty;

    /// <summary>Уровень 1 — помещение/участок/секция.</summary>
    public string Level1 { get; set; } = string.Empty;

    public string Level2 { get; set; } = string.Empty;

    public string Level3 { get; set; } = string.Empty;

    /// <summary>«Отм.» — отметка/этажи.</summary>
    public string Elevation { get; set; } = string.Empty;

    /// <summary>«В осях».</summary>
    public string Axes { get; set; } = string.Empty;

    public decimal? Quantity { get; set; }

    public string Unit { get; set; } = string.Empty;

    public string ProductionConditions { get; set; } = string.Empty;

    /// <summary>п. 7 — разрешается производство последующих работ.</summary>
    public string NextWorks { get; set; } = string.Empty;

    public DateOnly? StartDate { get; set; }

    public DateOnly? EndDate { get; set; }

    public DateOnly? ActDate { get; set; }

    /// <summary>Количество экземпляров (как вводится).</summary>
    public string Copies { get; set; } = string.Empty;

    public string AdditionalInfo { get; set; } = string.Empty;

    /// <summary>«Приложения (вручную)» — добавляются после автоматических групп.</summary>
    public string ManualAppendices { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    public ActStatus Status { get; set; } = ActStatus.Draft;

    /// <summary>Отметка «сформировать» (legacy «Создать акт»).</summary>
    public bool MarkedForGeneration { get; set; }

    /// <summary>Подписанты по ролям: роль → назначение человека.</summary>
    public Dictionary<SignatoryRole, Guid> Signatories { get; init; } = [];

    public List<ActMaterial> Materials { get; init; } = [];

    /// <summary>Исполнительные схемы и протоколы в порядке акта.</summary>
    public List<Guid> SupportingDocumentIds { get; init; } = [];

    /// <summary>РД акта в порядке акта с назначением (п. 2 / п. 6).</summary>
    public List<ActDesignRef> DesignRefs { get; init; } = [];

    /// <summary>Записи РД акта в порядке акта (независимо от пункта).</summary>
    public IEnumerable<Guid> DesignDocumentIds => DesignRefs.Select(r => r.DesignDocumentId);

    public List<ActNormativeRef> NormativeRefs { get; init; } = [];

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Жизненный цикл акта: редакция, официальные выпуски, подписание, корректировки и отмены.</summary>
    public ActLifecycleState Lifecycle { get; set; } = new();

    /// <summary>
    /// Безопасное копирование акта в новый черновик (D.2): новый Id, пустой номер, статус Черновик,
    /// новые служебные даты, сброс отметок выпуска и истории подписания. Все предметные даты копируются по умолчанию.
    /// </summary>
    public Act Duplicate() => Copy(ActCopyOptions.Full);

    /// <summary>Безопасное копирование акта с выбранным составом разделов и защитой от висячих ссылок.</summary>
    public Act Copy(ActCopyOptions? options = null, ObjectCatalog? catalog = null, DateTimeOffset? now = null)
    {
        var effective = (options ?? ActCopyOptions.Full).Normalized();
        var timestamp = now ?? DateTimeOffset.UtcNow;
        var copy = new Act
        {
            ObjectId = ObjectId,
            LegacyId = null,
            SortOrder = SortOrder,
            ActType = effective.BasicRequisites ? ActType : ActTypes.Aosr,
            NumberBase = null,
            NumberSuffix = string.Empty,
            WorkName = effective.BasicRequisites ? WorkName : string.Empty,
            Level1 = effective.BasicRequisites ? Level1 : string.Empty,
            Level2 = effective.BasicRequisites ? Level2 : string.Empty,
            Level3 = effective.BasicRequisites ? Level3 : string.Empty,
            Elevation = effective.BasicRequisites ? Elevation : string.Empty,
            Axes = effective.BasicRequisites ? Axes : string.Empty,
            Quantity = effective.VolumesAndUnits ? Quantity : null,
            Unit = effective.VolumesAndUnits ? Unit : string.Empty,
            ProductionConditions = effective.BasicRequisites ? ProductionConditions : string.Empty,
            NextWorks = effective.BasicRequisites ? NextWorks : string.Empty,
            StartDate = effective.Dates ? StartDate : null,
            EndDate = effective.Dates ? EndDate : null,
            ActDate = effective.Dates ? ActDate : null,
            Copies = effective.BasicRequisites ? Copies : string.Empty,
            AdditionalInfo = effective.AdditionalInfo ? AdditionalInfo : string.Empty,
            ManualAppendices = effective.AdditionalInfo ? ManualAppendices : string.Empty,
            Note = effective.AdditionalInfo ? Note : string.Empty,
            Status = ActStatus.Draft,
            MarkedForGeneration = false,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
            Lifecycle = new ActLifecycleState(),
        };

        if (effective.Signatories)
        {
            foreach (var (role, assignmentId) in Signatories)
            {
                if (catalog is null || catalog.Assignment(assignmentId) is not null)
                    copy.Signatories[role] = assignmentId;
            }
        }

        if (effective.Materials)
        {
            foreach (var material in Materials)
            {
                if (catalog is not null)
                {
                    if (catalog.ObjectMaterial(material.ObjectMaterialId) is not { } om)
                        continue;
                    HashSet<Guid> docs = effective.MaterialDocuments
                        ? material.DocumentIds.Intersect(catalog.DocumentsOf(om).Select(d => d.Id)).ToHashSet()
                        : [];
                    copy.Materials.Add(new ActMaterial
                    {
                        ObjectMaterialId = material.ObjectMaterialId,
                        DocumentIds = docs,
                        DisplayNameOverride = material.DisplayNameOverride,
                    });
                }
                else
                {
                    copy.Materials.Add(new ActMaterial
                    {
                        ObjectMaterialId = material.ObjectMaterialId,
                        DocumentIds = effective.MaterialDocuments ? [.. material.DocumentIds] : [],
                        DisplayNameOverride = material.DisplayNameOverride,
                    });
                }
            }
        }

        if (effective.Schemes || effective.Protocols)
        {
            foreach (var docId in SupportingDocumentIds)
            {
                if (catalog is not null)
                {
                    if (catalog.SupportingDocument(docId) is not { } doc)
                        continue;
                    bool isProtocol = doc.Kind == SupportingDocumentKind.TestReport;
                    if ((isProtocol && effective.Protocols) || (!isProtocol && effective.Schemes))
                        copy.SupportingDocumentIds.Add(docId);
                }
                else if (effective.Schemes)
                {
                    copy.SupportingDocumentIds.Add(docId);
                }
            }
        }

        if (effective.DesignDocuments)
        {
            foreach (var reference in DesignRefs)
            {
                if (catalog is null || catalog.DesignDocument(reference.DesignDocumentId) is not null)
                    copy.DesignRefs.Add(reference);
            }
        }

        if (effective.Normatives)
        {
            copy.NormativeRefs.AddRange(NormativeRefs);
        }

        return copy;
    }

    /// <summary>Полный технический снимок экземпляра (с сохранением Id, номера, статуса и истории) для Undo/сравнения.</summary>
    public Act CloneSnapshot() => new()
    {
        Id = Id,
        ObjectId = ObjectId,
        LegacyId = LegacyId,
        SortOrder = SortOrder,
        ActType = ActType,
        NumberBase = NumberBase,
        NumberSuffix = NumberSuffix,
        WorkName = WorkName,
        Level1 = Level1,
        Level2 = Level2,
        Level3 = Level3,
        Elevation = Elevation,
        Axes = Axes,
        Quantity = Quantity,
        Unit = Unit,
        ProductionConditions = ProductionConditions,
        NextWorks = NextWorks,
        StartDate = StartDate,
        EndDate = EndDate,
        ActDate = ActDate,
        Copies = Copies,
        AdditionalInfo = AdditionalInfo,
        ManualAppendices = ManualAppendices,
        Note = Note,
        Status = Status,
        MarkedForGeneration = MarkedForGeneration,
        Signatories = new Dictionary<SignatoryRole, Guid>(Signatories),
        Materials = Materials.Select(m => m.Copy()).ToList(),
        SupportingDocumentIds = [.. SupportingDocumentIds],
        DesignRefs = [.. DesignRefs],
        NormativeRefs = [.. NormativeRefs],
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        Lifecycle = Lifecycle.Copy(),
    };

    /// <summary>Назначить или снять подписанта роли.</summary>
    public void SetSignatory(SignatoryRole role, Guid? assignmentId)
    {
        if (assignmentId is { } id)
        {
            Signatories[role] = id;
        }
        else
        {
            Signatories.Remove(role);
        }
    }

    /// <summary>
    /// Добавить материал. По умолчанию в акт выбираются все текущие документы материала (как в legacy);
    /// повторное добавление ничего не делает.
    /// </summary>
    public ActMaterial AddMaterial(Guid objectMaterialId, IEnumerable<Guid>? documentIds = null)
    {
        var existing = Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId);
        if (existing is not null)
        {
            return existing;
        }

        var item = new ActMaterial { ObjectMaterialId = objectMaterialId, DocumentIds = [.. documentIds ?? []] };
        Materials.Add(item);
        return item;
    }

    /// <summary>Включить/исключить документ материала именно в этом акте.</summary>
    public void SetMaterialDocumentIncluded(Guid objectMaterialId, Guid documentId, bool included)
    {
        var item = Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId)
                   ?? throw new InvalidOperationException("Материал не выбран в акте");
        if (included)
        {
            item.DocumentIds.Add(documentId);
        }
        else
        {
            item.DocumentIds.Remove(documentId);
        }
    }

    /// <summary>Добавить РД (по умолчанию в п. 2 и п. 6, как в legacy). Повторное добавление ничего не делает.</summary>
    public void AddDesign(Guid designDocumentId, bool inPoint2 = true, bool inPoint6 = true)
    {
        if (DesignRefs.All(r => r.DesignDocumentId != designDocumentId))
        {
            DesignRefs.Add(new ActDesignRef(designDocumentId, inPoint2, inPoint6));
        }
    }

    /// <summary>Изменить назначение РД в акте (п. 2 / п. 6) с сохранением позиции.</summary>
    public void SetDesignPurpose(Guid designDocumentId, bool? inPoint2 = null, bool? inPoint6 = null)
    {
        int i = DesignRefs.FindIndex(r => r.DesignDocumentId == designDocumentId);
        if (i < 0)
        {
            throw new InvalidOperationException("РД не выбрана в акте");
        }

        var r = DesignRefs[i];
        DesignRefs[i] = r with { InPoint2 = inPoint2 ?? r.InPoint2, InPoint6 = inPoint6 ?? r.InPoint6 };
    }

    /// <summary>Переместить элемент списка связей на <paramref name="delta"/> позиций (порядок влияет на текст акта).</summary>
    public static bool Move<T>(List<T> list, int index, int delta)
    {
        int target = index + delta;
        if (index < 0 || index >= list.Count || target < 0 || target >= list.Count)
        {
            return false;
        }

        (list[index], list[target]) = (list[target], list[index]);
        return true;
    }
}
