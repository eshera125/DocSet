using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Commands;

/// <summary>
/// Единая политика проверки уникальности номера акта в пределах строительства (D.3):
/// - пустые номера допускаются в черновиках и не конфликтуют между собой;
/// - проверяемый акт исключается по стабильному ActId;
/// - проверяются совпадения в текущей БД, других локальных и внешних БД того же ConstructionSiteId,
///   а также с отменёнными и исторически выпущенными актами других ActId;
/// - при недоступности связанной БД строительства проверка помечается как неполная.
/// </summary>
public static class ActNumberPolicy
{
    public const string DuplicateLocalCode = "act.number.duplicate_local";
    public const string DuplicateConstructionCode = "act.number.duplicate_construction";
    public const string CancelledConflictCode = "act.number.cancelled_conflict";
    public const string HistoricalConflictCode = "act.number.historical_conflict";
    public const string VerificationIncompleteCode = "act.number.verification_incomplete";

    public static IReadOnlyList<CommandDiagnostic> CheckAct(
        Act act,
        ObjectCatalog catalog,
        IReadOnlyList<Act> localWorkingActs,
        IReadOnlyList<ActInputVersion> localHistoricalInputs,
        ConstructionNumberSnapshot? constructionSnapshot,
        bool strictVerification)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(catalog);
        var mask = catalog.Site.Settings.NumberMask;
        var key = ActNumbering.ComparisonKey(act, mask);
        return key is null ? [] : CheckCandidates(act, catalog, key, localWorkingActs, localHistoricalInputs,
            constructionSnapshot, constructionSnapshot?.Entries ?? [], strictVerification);
    }

    internal static IEnumerable<(Act Act, ActNumberKey Key, IReadOnlyList<CommandDiagnostic> Issues)> CheckWorkingSet(
        ObjectCatalog catalog,
        IReadOnlyList<Act> workingActs,
        IReadOnlyList<ActInputVersion> historicalInputs,
        ConstructionNumberSnapshot? constructionSnapshot)
    {
        var mask = catalog.Site.Settings.NumberMask;
        var working = workingActs.Select(act => (Act: act, Key: ActNumbering.ComparisonKey(act, mask))).ToArray();
        var local = working.Where(item => item.Key is not null).ToLookup(item => item.Key!, item => item.Act);
        var historical = historicalInputs.ToLookup(input =>
            ActNumbering.ComparisonKey(input.Act, input.Catalog.Site.Settings.NumberMask));
        var otherObjects = (constructionSnapshot?.Entries ?? [])
            .Where(entry => entry.ObjectId != catalog.Site.Id)
            .ToLookup(entry => new ActNumberKey(entry.ActType, entry.NormalizedNumber));

        foreach (var (act, key) in working)
        {
            if (key is null) continue;
            var issues = CheckCandidates(act, catalog, key, local[key], historical[key],
                constructionSnapshot, otherObjects[key], strictVerification: false);
            if (issues.Count > 0) yield return (act, key, issues);
        }
    }

    private static IReadOnlyList<CommandDiagnostic> CheckCandidates(
        Act act,
        ObjectCatalog catalog,
        ActNumberKey key,
        IEnumerable<Act> localWorkingActs,
        IEnumerable<ActInputVersion> localHistoricalInputs,
        ConstructionNumberSnapshot? constructionSnapshot,
        IEnumerable<ConstructionActNumber> constructionEntries,
        bool strictVerification)
    {
        var diagnostics = new List<CommandDiagnostic>();
        var mask = catalog.Site.Settings.NumberMask;
        string Display() => ActNumbering.FinalNumber(act, mask);

        // 1. Конфликты в текущей рабочей базе (актуальные рабочие акты).
        foreach (var other in localWorkingActs)
        {
            if (other.Id == act.Id) continue;
            var otherKey = ActNumbering.ComparisonKey(other, mask);
            if (otherKey != key) continue;

            string code = other.Status == ActStatus.Cancelled ? CancelledConflictCode : DuplicateLocalCode;
            string message = other.Status == ActStatus.Cancelled
                ? $"Номер акта «{Display()}» совпадает с отменённым актом этой рабочей базы (исторические номера не освобождаются автоматически)."
                : $"Номер акта «{Display()}» уже используется другим актом в текущей рабочей базе.";
            diagnostics.Add(new CommandDiagnostic(code, DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.NumberBase), message));
            break;
        }

        // 2. Конфликты с исторически выпущенными номерами других актов в текущей базе.
        foreach (var input in localHistoricalInputs)
        {
            if (input.Act.Id == act.Id) continue;
            var historicalMask = input.Catalog.Site.Settings.NumberMask;
            var historicalKey = ActNumbering.ComparisonKey(input.Act, historicalMask);
            if (historicalKey != key) continue;

            diagnostics.Add(new CommandDiagnostic(
                HistoricalConflictCode,
                DiagnosticSeverity.Error,
                "Act",
                act.Id,
                nameof(Act.NumberBase),
                $"Номер акта «{Display()}» уже закреплён за историческим выпуском другого акта в текущей базе."));
            break;
        }

        // 3. Конфликты в других рабочих базах того же строительства (локальных и внешних), в том числе при совпадающем ActId.
        if (constructionSnapshot is { ConstructionSiteId: not null })
        {
            var crossConflict = constructionEntries.FirstOrDefault(entry =>
                entry.ObjectId != catalog.Site.Id &&
                string.Equals(entry.ActType, key.ActType, StringComparison.Ordinal) &&
                string.Equals(entry.NormalizedNumber, key.NormalizedNumber, StringComparison.Ordinal));
            if (crossConflict is not null)
            {
                string code = crossConflict.IsHistorical
                    ? HistoricalConflictCode
                    : crossConflict.Status == ActStatus.Cancelled
                        ? CancelledConflictCode
                        : DuplicateConstructionCode;
                string kind = crossConflict.IsHistorical
                    ? "историческим выпуском"
                    : crossConflict.Status == ActStatus.Cancelled
                        ? "отменённым актом"
                        : "актом";
                diagnostics.Add(new CommandDiagnostic(
                    code,
                    DiagnosticSeverity.Error,
                    "Act",
                    act.Id,
                    nameof(Act.NumberBase),
                    $"Номер акта «{Display()}» уже занят {kind} в базе «{crossConflict.ObjectName}» этого строительства."));
            }

            // 4. Недоступные базы строительства.
            if (!constructionSnapshot.IsComplete)
            {
                string names = string.Join(", ", constructionSnapshot.Unreachable.Select(u => $"{u.DisplayName} ({u.Reason})"));
                diagnostics.Add(new CommandDiagnostic(
                    VerificationIncompleteCode,
                    strictVerification ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    "Act",
                    act.Id,
                    nameof(Act.NumberBase),
                    $"Не удалось подтвердить уникальность номера «{Display()}» по всему строительству — недоступны рабочие базы: {names}."));
            }
        }

        return diagnostics;
    }

    /// <summary>Извлечь канонические записи номеров актов одной базы (рабочие + исторические).</summary>
    public static IReadOnlyList<ConstructionActNumber> ExtractNumbers(
        Guid objectId,
        string objectName,
        IReadOnlyList<string> mask,
        IEnumerable<Act> acts,
        IEnumerable<ActInputVersion> historicalInputs)
    {
        var list = new List<ConstructionActNumber>();
        foreach (var act in acts)
        {
            var key = ActNumbering.ComparisonKey(act, mask);
            if (key is null) continue;
            list.Add(new ConstructionActNumber(
                objectId, objectName, act.Id, key.ActType, ActNumbering.FinalNumber(act, mask), key.NormalizedNumber, act.Status, IsHistorical: false));
        }

        var seenHistorical = new HashSet<(Guid ActId, string Type, string Number)>();
        foreach (var input in historicalInputs)
        {
            var historicalMask = input.Catalog.Site.Settings.NumberMask;
            var key = ActNumbering.ComparisonKey(input.Act, historicalMask);
            if (key is null) continue;
            if (!seenHistorical.Add((input.Act.Id, key.ActType, key.NormalizedNumber))) continue;
            list.Add(new ConstructionActNumber(
                objectId, objectName, input.Act.Id, key.ActType, ActNumbering.FinalNumber(input.Act, historicalMask), key.NormalizedNumber,
                input.Act.Status, IsHistorical: true, InputVersionId: input.Id));
        }

        return list;
    }
}
