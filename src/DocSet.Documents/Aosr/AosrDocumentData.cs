namespace DocSet.Documents.Aosr;

/// <summary>Организация: наименование и реквизиты (как в шапке акта).</summary>
public sealed record OrganizationInfo(string Name, string Requisites);

/// <summary>Подписант. <see cref="OrganizationRequisites"/> — только если реквизиты включаются в строку представителя.</summary>
public sealed record SignatoryInfo(
    string Position,
    string Organization,
    string FullName,
    string AuthorityDocument,
    string? RegistryNumber,
    string? OrganizationRequisites);

/// <summary>
/// Нормализованные данные одного АОСР для генератора DOCX (Фаза 1B, POC).
/// Набор полей определён по фактическому шаблону АОСР.docx и эталону case-001 — это не окончательная доменная модель.
/// Генератор получает только этот объект: ни листов, ни ячеек Excel.
/// </summary>
public sealed record AosrDocumentData
{
    /// <summary>Итоговый номер акта, например «КАН(секции 3)-2».</summary>
    public required string ActNumber { get; init; }

    public required string ObjectName { get; init; }

    public required string ObjectAddress { get; init; }

    public required OrganizationInfo Customer { get; init; }

    public required OrganizationInfo GeneralContractor { get; init; }

    public required OrganizationInfo Designer { get; init; }

    /// <summary>п. 1 — наименование работ.</summary>
    public required string WorkName { get; init; }

    /// <summary>п. 2 — проектная/рабочая документация (уже собранная строка разделов РД).</summary>
    public string DesignDocumentation { get; init; } = string.Empty;

    /// <summary>п. 3 — материалы с документами о качестве.</summary>
    public string Materials { get; init; } = string.Empty;

    /// <summary>п. 4 — исполнительные схемы.</summary>
    public string ExecutiveSchemes { get; init; } = string.Empty;

    /// <summary>п. 4 — результаты экспертиз и испытаний.</summary>
    public string TestReports { get; init; } = string.Empty;

    public DateOnly? StartDate { get; init; }

    public DateOnly? EndDate { get; init; }

    public DateOnly? ActDate { get; init; }

    /// <summary>п. 6 — нормативные документы, как введены пользователем.</summary>
    public string NormativeDocuments { get; init; } = string.Empty;

    /// <summary>п. 6 — ссылки на разделы РД (добавляются после НТД).</summary>
    public string DesignDocumentReferences { get; init; } = string.Empty;

    /// <summary>п. 7 — разрешается производство последующих работ.</summary>
    public string NextWorks { get; init; } = string.Empty;

    public string AdditionalInfo { get; init; } = string.Empty;

    public string CopiesCount { get; init; } = string.Empty;

    /// <summary>Приложения — по одному на строку, без завершающей «;».</summary>
    public IReadOnlyList<string> Attachments { get; init; } = [];

    /// <summary>Подписанты по ролям. Отсутствующая роль — пустой блок или удалённый блок (см. <see cref="OmitBlocksWhenEmpty"/>).</summary>
    public IReadOnlyDictionary<SignatoryRole, SignatoryInfo> Signatories { get; init; } = new Dictionary<SignatoryRole, SignatoryInfo>();

    /// <summary>Роли, блоки которых удаляются из акта, если подписант не указан. «Иные 2 и 3» удаляются всегда (правило legacy).</summary>
    public IReadOnlySet<SignatoryRole> OmitBlocksWhenEmpty { get; init; } = new HashSet<SignatoryRole>();

    /// <summary>Под подписью — «Фамилия И.О.» вместо полного ФИО.</summary>
    public bool ShortenSignatureNames { get; init; } = true;
}
