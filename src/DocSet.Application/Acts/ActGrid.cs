using System.Globalization;
using DocSet.Application.Grid;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Acts;

/// <summary>
/// Таблица актов поверх общего ядра таблиц (<see cref="GridEditor{TRow}"/>): новая строка получает следующий номер,
/// безопасное копирование с настраиваемым составом (D.2) и массовые операции с защитой подписанных актов (D.5).
/// </summary>
public sealed class ActGridEditor(int undoCapacity = 200)
    : GridEditor<ActRow>(ActColumns.Set, () => new ActRow(), undoCapacity)
{
    protected override ActRow PreviewRow(ActRow row) => row.CopyForPreview();

    protected override string? BulkProtection(ActRow row, string key) => key switch
    {
        ColumnKeys.Status => "Измените статус прикладной командой.",
        ColumnKeys.IsSelected => "Измените отметку строки флажком.",
        _ when row.Act.Status is ActStatus.Signed or ActStatus.Cancelled =>
            "Редакция акта защищена. Сначала откройте рабочую редакцию.",
        _ => base.BulkProtection(row, key),
    };

    protected override string? FlagProtection(ActRow row, string key) =>
        key == ColumnKeys.IsSelected ? null : BulkProtection(row, key);

    protected override bool CanApplyLive(ActRow row, string key, string text) =>
        key == ColumnKeys.IsSelected || row.EditGuard is null || row.EditGuard(row, key, text);

    public int SetStatus(IReadOnlyCollection<ActRow> rows, string status) => SetChoice(rows, ColumnKeys.Status, status);

    /// <summary>Копировать выделенные акты с выбранным составом (D.2) как единую групповую операцию Undo.</summary>
    public IReadOnlyList<ActRow> CopyActs(IReadOnlyCollection<ActRow> rows, ActCopyOptions options, ObjectCatalog? catalog = null)
    {
        var ordered = OrderSourceRows(rows, out int insertAt);
        if (ordered.Length == 0)
            return [];

        var copiedActs = ordered.Select(r => r.Act.Copy(options, catalog)).ToArray();
        return InsertCopiedActsCore(ordered, copiedActs, insertAt, ordered[0].Context);
    }

    /// <summary>
    /// Применить уже созданные прикладной командой копии актов к таблице без повторной генерации идентификаторов (D-08).
    /// </summary>
    public IReadOnlyList<ActRow> InsertCopiedActs(
        IReadOnlyCollection<ActRow> sourceRows,
        IReadOnlyList<Act> copiedActs,
        ActRowContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(copiedActs);
        if (copiedActs.Count == 0)
            return [];

        var ordered = OrderSourceRows(sourceRows, out int insertAt);
        if (ordered.Length == 0)
            insertAt = Rows.Count;

        return InsertCopiedActsCore(ordered, copiedActs, insertAt, context ?? (ordered.Length > 0 ? ordered[0].Context : ActRowContext.Default));
    }

    /// <summary>Упорядочить выбранные строки по положению в таблице (единый порядок для команды копирования и вставки).</summary>
    public IReadOnlyList<ActRow> OrderRows(IReadOnlyCollection<ActRow> rows) => OrderSourceRows(rows, out _);

    private ActRow[] OrderSourceRows(IReadOnlyCollection<ActRow> rows, out int insertAt)
    {
        insertAt = Rows.Count;
        if (rows.Count == 0)
            return [];

        var index = new Dictionary<ActRow, int>(Rows.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < Rows.Count; i++) index[Rows[i]] = i;

        var ordered = rows.Where(index.ContainsKey).OrderBy(r => index[r]).ToArray();
        if (ordered.Length > 0)
            insertAt = index[ordered[^1]] + 1;
        return ordered;
    }

    private IReadOnlyList<ActRow> InsertCopiedActsCore(ActRow[] ordered, IReadOnlyList<Act> copiedActs, int insertAt, ActRowContext defaultContext)
    {
        var clones = copiedActs.Select((act, i) =>
        {
            var ctx = i < ordered.Length ? ordered[i].Context : defaultContext;
            return new ActRow(act, ctx)
            {
                IsDirty = true,
                EditSink = this,
            };
        }).ToArray();

        var entries = clones.Select((c, i) => (Index: insertAt + i, Row: c)).ToArray();
        var action = new DelegateAction(
            clones.Length == 1 ? "Копирование акта" : $"Копирование {clones.Length} актов",
            () => Rows.RemoveItems(clones),
            () => Rows.InsertAt(entries));
        action.Redo();
        History.Push(action);
        return clones;
    }

    public int AddSupportingDocuments(IEnumerable<ActRow> rows, IReadOnlyList<Guid> documentIds, Action? onChanged = null)
    {
        var selected = rows.Distinct().ToArray();
        if (selected.Any(row => row.Act.Status is ActStatus.Signed or ActStatus.Cancelled))
            throw new InvalidOperationException("Выбрана защищённая редакция. Связи актов сохранены без изменений.");
        if (selected.Any(row => row.EditGuard is not null && !row.EditGuard(row, ColumnKeys.DesignDoc, null)))
            throw new InvalidOperationException("Редактирование связей выбранных актов отклонено.");
        var changes = selected.Select(row => (Row: row,
            Added: documentIds.Distinct().Except(row.Act.SupportingDocumentIds).ToArray())).Where(x => x.Added.Length > 0).ToArray();
        if (changes.Length == 0) return 0;
        void Apply(bool forward)
        {
            if (changes.Any(c => c.Row.Act.Status is ActStatus.Signed or ActStatus.Cancelled))
                throw new InvalidOperationException("Редакция акта защищена от отмены и повтора.");
            foreach (var (row, added) in changes)
            {
                var links = row.Act.SupportingDocumentIds;
                if (forward) links.AddRange(added.Except(links)); else links.RemoveAll(added.Contains);
                row.MarkDirty();
                row.Refresh();
            }
            onChanged?.Invoke();
        }
        var action = new DelegateAction("Связать схемы с актами", () => Apply(false), () => Apply(true));
        action.Redo();
        History.Push(action);
        return changes.Sum(change => change.Added.Length);
    }

    public int ApplyParameters(IEnumerable<ActRow> rows, string? copies, string? suffix, string? nextWorks, Action? onChanged = null)
    {
        var selected = rows.Distinct().ToArray();
        if (selected.Any(row => row.Act.Status is ActStatus.Signed or ActStatus.Cancelled))
            throw new InvalidOperationException("Выбрана защищённая редакция. Параметры актов сохранены без изменений.");
        if (ValidateBulk is { } validate)
        {
            var previews = new Dictionary<ActRow, ActRow>(ReferenceEqualityComparer.Instance);
            foreach (var row in selected)
            {
                var preview = PreviewRow(row);
                preview.Act.Copies = copies ?? row.Act.Copies;
                preview.Act.NumberSuffix = suffix ?? row.Act.NumberSuffix;
                preview.Act.NextWorks = nextWorks ?? row.Act.NextWorks;
                previews.Add(row, preview);
            }
            var errors = validate(previews).Take(3).ToArray();
            if (errors.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
        var targets = new List<(ActRow Row, (string Copies, string Suffix, string NextWorks) Before, (string Copies, string Suffix, string NextWorks) After)>();
        foreach (var row in selected)
        {
            var act = row.Act;
            var before = (act.Copies, act.NumberSuffix, act.NextWorks);
            var after = (copies ?? before.Copies, suffix ?? before.NumberSuffix, nextWorks ?? before.NextWorks);
            if (before == after) continue;
            if (row.EditGuard is not null && !row.EditGuard(row, ColumnKeys.Suffix, null))
                throw new InvalidOperationException("Редактирование параметров акта отклонено.");
            targets.Add((row, before, after));
        }
        if (targets.Count == 0) return 0;

        void ReplayParameters(bool forward)
        {
            if (targets.Any(t => t.Row.Act.Status is ActStatus.Signed or ActStatus.Cancelled))
                throw new InvalidOperationException("Редакция акта защищена от отмены и повтора.");
            if (ValidateBulk is { } validateReplay)
            {
                var previews = new Dictionary<ActRow, ActRow>(ReferenceEqualityComparer.Instance);
                foreach (var (row, before, after) in targets)
                {
                    var preview = PreviewRow(row);
                    var values = forward ? after : before;
                    (preview.Act.Copies, preview.Act.NumberSuffix, preview.Act.NextWorks) = values;
                    previews.Add(row, preview);
                }
                var errors = validateReplay(previews).Take(3).ToArray();
                if (errors.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
            }
            foreach (var (row, before, after) in targets)
            {
                var values = forward ? after : before;
                (row.Act.Copies, row.Act.NumberSuffix, row.Act.NextWorks) = values;
                row.MarkDirty();
                row.Refresh();
            }
            onChanged?.Invoke();
        }

        var action = new DelegateAction("Параметры выделенных актов", () => ReplayParameters(false), () => ReplayParameters(true));
        action.Redo();
        History.Push(action);
        return targets.Count;
    }

    protected override void InitializeAddedRow(ActRow row)
    {
        int nextNumber = 1;
        foreach (var r in Rows)
        {
            if (r.Number is { } n && n >= nextNumber)
            {
                nextNumber = n + 1;
            }
        }

        row.NumberText = nextNumber.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>Фильтры колонок таблицы актов.</summary>
public sealed class ActFilterSet() : GridFilterSet(ActColumns.Set);

/// <summary>Сортировка таблицы актов (типизированный компаратор — для LINQ по строкам актов).</summary>
public sealed class ActRowComparer(IReadOnlyList<ColumnSort> keys) : GridRowComparer(ActColumns.Set, keys), IComparer<ActRow>
{
    public int Compare(ActRow? x, ActRow? y) => base.Compare(x, y);
}
