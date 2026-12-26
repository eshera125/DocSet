using DocSet.Application.Commands;
using DocSet.Domain.Acts;

namespace DocSet.Application.Objects;

/// <summary>Запись о номере акта (рабочем или историческом) в пределах строительства.</summary>
public sealed record ConstructionActNumber(
    Guid ObjectId,
    string ObjectName,
    Guid ActId,
    string ActType,
    string DisplayNumber,
    string NormalizedNumber,
    ActStatus Status,
    bool IsHistorical,
    Guid? InputVersionId = null);

/// <summary>Недоступная рабочая база строительства, из-за которой уникальность номера не может считаться подтверждённой.</summary>
public sealed record UnreachableConstructionDatabase(
    Guid ObjectId,
    string DisplayName,
    string Reason);

/// <summary>Сверенный снимок номеров актов в пределах одного строительства.</summary>
public sealed record ConstructionNumberSnapshot(
    Guid? ConstructionSiteId,
    IReadOnlyList<ConstructionActNumber> Entries,
    IReadOnlyList<UnreachableConstructionDatabase> Unreachable)
{
    public static ConstructionNumberSnapshot Empty(Guid? siteId = null) => new(siteId, [], []);

    public bool IsComplete => Unreachable.Count == 0;
}

/// <summary>
/// Порт контроля уникальности номеров актов на уровне строительства (D.3).
/// Реализация в Infrastructure сверяет рабочие БД строительства по каталогу и удерживает межпроцессную блокировку
/// на время критических операций назначения номера и окончательного выпуска.
/// </summary>
public interface IConstructionNumberRegistry
{
    /// <summary>Получить актуальный сверенный снимок номеров строительства (без записи).</summary>
    ConstructionNumberSnapshot Inspect(ObjectLocation location);

    /// <summary>Выполнить проверку и фиксацию под согласованной блокировкой строительства.</summary>
    T ExecuteLocked<T>(ObjectLocation location, Func<ConstructionNumberSnapshot, T> action);

    /// <summary>Обновить сверяемый индекс после записи текущей рабочей базы.</summary>
    void Refresh(ObjectLocation location);

    /// <summary>Проверить существующие конфликты номеров указанной базы в её текущем строительстве (например, сразу после переноса).</summary>
    IReadOnlyList<CommandDiagnostic> InspectConflicts(ObjectLocation location) => [];
}
