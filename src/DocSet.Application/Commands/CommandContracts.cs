namespace DocSet.Application.Commands;

public enum CommandStatus
{
    Succeeded,
    Blocked,
    ConfirmationRequired,
    Conflict,
}

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

public enum ValidationLevel
{
    /// <summary>Уровень 1: целостность и сохранение рабочего состояния.</summary>
    Save,

    /// <summary>Уровень 2: техническая возможность чернового формирования документа.</summary>
    DraftGeneration,

    /// <summary>Уровень 3: полная готовность к официальному окончательному выпуску.</summary>
    FinalRelease,
}

/// <summary>Структурированное диагностическое сообщение прикладного слоя.</summary>
public sealed record CommandDiagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string EntityKind,
    Guid? EntityId,
    string? Field,
    string Message);

/// <summary>Запрос подтверждения пользователя, возвращаемый прикладным слоем без зависимости от UI.</summary>
public sealed record ConfirmationRequest(
    string Code,
    string Title,
    string Message,
    Guid? EntityId = null,
    string? Fingerprint = null);

/// <summary>
/// Описание выполненной логической операции для подготовки к универсальной истории Undo/Redo (Foundation E).
/// Фиксирует границы операции, затронутые сущности, признак обратимости и опциональные снимки до/после.
/// </summary>
public sealed record OperationRecord(
    Guid OperationId,
    string OperationKind,
    string Description,
    bool IsReversible,
    IReadOnlyList<Guid> AffectedActIds,
    string? BeforeSnapshotJson = null,
    string? AfterSnapshotJson = null);

/// <summary>Единый структурированный результат прикладной команды.</summary>
public sealed record CommandResult<T>(
    CommandStatus Status,
    T? Value,
    IReadOnlyList<CommandDiagnostic> Diagnostics,
    ConfirmationRequest? Confirmation = null,
    OperationRecord? Operation = null)
{
    public bool IsSuccess => Status == CommandStatus.Succeeded;

    public IReadOnlyList<CommandDiagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

    public IReadOnlyList<CommandDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();

    public static CommandResult<T> Success(T value, IReadOnlyList<CommandDiagnostic>? diagnostics = null, OperationRecord? operation = null)
        => new(CommandStatus.Succeeded, value, diagnostics ?? [], null, operation);

    public static CommandResult<T> Blocked(IReadOnlyList<CommandDiagnostic> diagnostics)
        => new(CommandStatus.Blocked, default, diagnostics);

    public static CommandResult<T> Blocked(string code, string message, string entityKind = "Act", Guid? entityId = null, string? field = null)
        => new(CommandStatus.Blocked, default, [new CommandDiagnostic(code, DiagnosticSeverity.Error, entityKind, entityId, field, message)]);

    public static CommandResult<T> NeedsConfirmation(ConfirmationRequest confirmation, IReadOnlyList<CommandDiagnostic>? diagnostics = null)
        => new(CommandStatus.ConfirmationRequired, default, diagnostics ?? [], confirmation);

    public static CommandResult<T> Conflict(string code, string message, string entityKind = "Act", Guid? entityId = null, string? field = null, IReadOnlyList<CommandDiagnostic>? extra = null)
        => new(CommandStatus.Conflict, default, [new CommandDiagnostic(code, DiagnosticSeverity.Error, entityKind, entityId, field, message), .. extra ?? []]);
}

/// <summary>Результат трёхуровневой проверки акта или рабочего набора.</summary>
public sealed record ValidationReport(
    ValidationLevel Level,
    Guid? ActId,
    IReadOnlyList<CommandDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);

    public IReadOnlyList<CommandDiagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

    public IReadOnlyList<CommandDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();

    public IReadOnlyList<CommandDiagnostic> Infos => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Info).ToArray();
}
