namespace DocSet.Domain.Acts;

/// <summary>
/// Запись о сформированном документе: что, из какого шаблона и по каким данным получено.
/// InputHash одинаков для одинаковых данных и шаблона — основа будущего «перегенерировать изменённые».
/// </summary>
public sealed record GeneratedArtifact
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid ObjectId { get; init; }

    /// <summary>Акт-источник; null, если акт позже удалён (запись о файле остаётся).</summary>
    public Guid? ActId { get; init; }

    public string DocumentKind { get; init; } = ActTypes.Aosr;

    /// <summary>Путь относительно папки объекта.</summary>
    public string OutputPath { get; init; } = string.Empty;

    public DateTimeOffset GeneratedAt { get; init; }

    public string TemplateName { get; init; } = string.Empty;

    /// <summary>Версия шаблона — SHA-256 файла шаблона.</summary>
    public string TemplateVersion { get; init; } = string.Empty;

    /// <summary>SHA-256 нормализованных входных данных документа и версии шаблона.</summary>
    public string InputHash { get; init; } = string.Empty;

    /// <summary>SHA-256 файла результата (меняется от генерации к генерации из-за даты в метаданных).</summary>
    public string OutputHash { get; init; } = string.Empty;

    /// <summary>«OK» или «Предупреждения» (документ сформирован, но проверка нашла замечания — например, нет файла приложения).</summary>
    public string Status { get; init; } = StatusOk;

    public const string StatusOk = "OK";
    public const string StatusDraft = "Черновик (неполный комплект)";
    public const string StatusDraftPreview = "Черновик документа";
    public const string StatusHistoricalCopy = "Историческая копия";
    public const string StatusWarnings = "Предупреждения";

    /// <summary>Виды результатов в комплекте акта.</summary>
    public const string KindMaterialRegistry = "Реестр материалов";
    public const string KindSupportingRegistry = "Реестр схем и протоколов";
}
