namespace DocSet.Application.Grid;

public sealed record GridBulkSummary(int Valid, int Invalid, int Skipped, int Protected, int Conflicts, int ChangedRows,
    int ChangedCells, IReadOnlyList<string> Messages)
{
    public bool CanApply => Invalid + Skipped + Protected + Conflicts == 0;
}

public partial class GridEditor<TRow>
{
    protected virtual TRow PreviewRow(TRow row) => (TRow)row.CloneRow();

    protected virtual string? BulkProtection(TRow row, string key) => row.ReadOnlyReason(key);

    protected virtual string? FlagProtection(TRow row, string key) => BulkProtection(row, key);

    protected virtual bool CanApplyLive(TRow row, string key, string text) => true;

    protected virtual bool IsLiveBulkRow(TRow row) => Rows.Contains(row);

    protected virtual string? ProjectionInvalidReason() => null;

    protected virtual BulkEditPlan? PlanCustomFlags(IReadOnlyList<(TRow Row, string Key, bool Value)> assignments, string description) => null;

    public Func<IReadOnlyDictionary<TRow, TRow>, IEnumerable<string>>? ValidateBulk { get; set; }

    public PasteResult PasteChecked(string? text, IReadOnlyList<TRow> viewRows, IReadOnlyList<string> keys,
        IReadOnlyList<GridCell> selection, bool allowAddRows = true)
    {
        if (string.IsNullOrEmpty(text)) return PasteResult.Nothing("Буфер обмена не содержит текста");
        if (selection.Count == 0) return PasteResult.Nothing("Выберите ячейку для вставки");
        var data = TsvParser.Parse(text);
        var plan = PastePlanner.Plan(data, selection, viewRows.Count, keys.Count, _ => true, allowAddRows);
        var newRows = Enumerable.Range(0, plan.RowsToAdd).Select(_ => NewRow()).ToArray();
        int omitted = Math.Max(0, data.Sum(line => line.Length) - plan.Assignments.Count);
        var assignments = plan.Assignments.Select(cell => (
            Row: cell.Row < viewRows.Count ? viewRows[cell.Row] : newRows[cell.Row - viewRows.Count],
            Key: keys[cell.Column], cell.Text));
        var edit = PlanCells(assignments, "Вставка", newRows, omitted);
        bool applied = edit.Apply();
        var summary = edit.Summary;
        return new PasteResult(plan.SourceRows, plan.SourceColumns, applied ? summary.Valid : 0,
            applied ? summary.ChangedCells : 0, applied ? newRows.Length : 0,
            summary.Skipped + summary.Protected, summary.Invalid + summary.Conflicts,
            plan.TruncatedColumns, plan.TruncatedRows, plan.IsFill, summary.Messages) { Validation = summary };
    }

    public sealed class BulkEditPlan
    {
        private readonly Func<(bool Applied, GridBulkSummary? Updated)> _apply;
        private bool _consumed;

        internal BulkEditPlan(GridBulkSummary summary, Func<(bool Applied, GridBulkSummary? Updated)> apply)
        {
            Summary = summary;
            _apply = apply;
        }

        public GridBulkSummary Summary { get; private set; }

        public bool Apply()
        {
            if (_consumed || !Summary.CanApply) return false;
            var (applied, updated) = _apply();
            if (updated is not null) Summary = updated;
            if (!applied) return false;
            _consumed = true;
            return true;
        }
    }

    public BulkEditPlan PlanCells(IEnumerable<(TRow Row, string Key, string Text)> assignments, string description)
        => PlanCells(assignments, description, [], 0, allowFlags: false);

    public BulkEditPlan PlanFlags(IReadOnlyList<(TRow Row, string Key, bool Value)> assignments, string description)
        => PlanCustomFlags(assignments, description)
           ?? PlanCells(assignments.Select(a => (a.Row, a.Key, CellValueParsers.FormatBool(a.Value))), description, [], 0, allowFlags: true);

    private BulkEditPlan PlanCells(IEnumerable<(TRow Row, string Key, string Text)> assignments, string description,
        IReadOnlyList<TRow> newRows, int omitted, bool allowFlags = false)
    {
        if (ProjectionInvalidReason() is { } staleReason)
        {
            var staleSummary = new GridBulkSummary(0, 0, 0, 0, 1, 0, 0, [staleReason]);
            return new(staleSummary, () => (false, staleSummary));
        }

        var messages = new List<string>();
        if (omitted > 0) AddMessage(messages, $"За пределами диапазона: {omitted:N0} ячеек.");
        int skipped = omitted, invalid = 0, protectedCells = 0, valid = 0, conflicts = 0;
        var previews = new Dictionary<TRow, TRow>(ReferenceEqualityComparer.Instance);
        var attemptedKeys = new HashSet<(TRow Row, string Key)>(new RowKeyComparer());
        var changes = new List<CellChange>();
        var accepted = new List<(TRow Row, TRow Preview, string Key, string Text)>();
        foreach (var (row, key, text) in assignments)
        {
            attemptedKeys.Add((row, key));
            var col = Columns.Get(key);
            bool allowedColumn = allowFlags && col is { IsEditable: true, Kind: CellKind.Bool }
                ? true
                : CanPasteColumn(key);
            if (!allowedColumn)
            {
                skipped++;
                AddMessage(messages, $"«{col.Header}»: поле недоступно для массовой записи.");
                continue;
            }
            string? protection = allowFlags ? FlagProtection(row, key) : BulkProtection(row, key);
            if (protection is not null)
            {
                protectedCells++;
                AddMessage(messages, $"«{col.Header}»: {protection}");
                continue;
            }

            if (!previews.TryGetValue(row, out var preview))
                previews.Add(row, preview = PreviewRow(row));
            var before = preview.CaptureCell(key);
            string? error;
            if (IsAmbiguousNumber(col.Kind, text))
            {
                error = "Укажите десятичную запятую или отделите разряды пробелом.";
            }
            else if (preview.TrySetCellText(key, text, out error))
            {
                error = preview.GetInputError(key);
            }
            if (error is not null)
            {
                if (preview.CaptureCell(key) != before)
                    preview.RestoreCell(key, before);
                invalid++;
                AddMessage(messages, $"«{col.Header}»: {error}");
                continue;
            }
            accepted.Add((row, preview, key, text));
            var after = preview.CaptureCell(key);
            if (before != after)
                changes.Add(new(row, key, before, after));
        }

        foreach (var (_, preview, key, _) in accepted)
        {
            if (preview.GetCellError(key) is { } error && !string.IsNullOrWhiteSpace(preview.GetCellText(key)))
            {
                invalid++;
                AddMessage(messages, $"«{Columns.Get(key).Header}»: {error}");
            }
            else valid++;
        }
        foreach (var (row, preview) in previews)
        {
            foreach (var col in Columns.All)
            {
                if (attemptedKeys.Contains((row, col.Key))) continue;
                if (preview.GetCellError(col.Key) is { } depError &&
                    row.GetCellError(col.Key) != depError &&
                    !string.IsNullOrWhiteSpace(preview.GetCellText(col.Key)))
                {
                    invalid++;
                    AddMessage(messages, $"«{col.Header}»: {depError}");
                }
            }
        }
        if (invalid + skipped + protectedCells == 0 && ValidateBulk is { } validate)
        {
            foreach (string error in validate(previews))
            {
                conflicts++;
                AddMessage(messages, error);
            }
        }

        int changedRows = changes.Select(change => change.Row).Distinct(ReferenceEqualityComparer.Instance).Count();
        var summary = new GridBulkSummary(valid, invalid, skipped, protectedCells, conflicts,
            changedRows, changes.Count, messages);
        var expected = accepted.Select(cell => (cell.Row, cell.Key, State: cell.Row.CaptureCell(cell.Key))).Distinct().ToArray();
        var liveChecks = accepted.Where(cell => cell.Row.CaptureCell(cell.Key) != cell.Preview.CaptureCell(cell.Key)).ToArray();
        var newRowSet = new HashSet<TRow>(newRows, ReferenceEqualityComparer.Instance);
        return new(summary, () =>
        {
            if (ProjectionInvalidReason() is { } staleNow)
            {
                var updatedMsgs = new List<string>(summary.Messages);
                AddMessage(updatedMsgs, staleNow);
                return (false, summary with { Conflicts = summary.Conflicts + 1, Messages = updatedMsgs });
            }
            if (changes.Count == 0 && newRows.Count == 0) return (true, null);
            if (expected.Any(cell => (!newRowSet.Contains(cell.Row) && !IsLiveBulkRow(cell.Row)) ||
                                     (allowFlags ? FlagProtection(cell.Row, cell.Key) : BulkProtection(cell.Row, cell.Key)) is not null ||
                                     cell.Row.CaptureCell(cell.Key) != cell.State))
                return (false, null);
            if (ValidateBulk?.Invoke(previews).Any() == true) return (false, null);
            foreach (var check in liveChecks)
            {
                if (!newRowSet.Contains(check.Row) && !CanApplyLive(check.Row, check.Key, check.Text))
                {
                    var updatedMsgs = new List<string>(summary.Messages);
                    AddMessage(updatedMsgs, $"«{Columns.Get(check.Key).Header}»: применение отклонено защитой строки.");
                    return (false, summary with { Protected = summary.Protected + 1, Messages = updatedMsgs });
                }
            }

            var edits = new CellChangesAction(this, description, changes);
            var parts = new List<IUndoableAction> { edits };
            if (newRows.Count > 0)
            {
                foreach (var row in newRows) row.EditSink = this;
                var inserted = newRows.Select((row, index) => (Rows.Count + index, row)).ToArray();
                parts.Add(new RowsInsertedAction(this, "Добавление строк", inserted));
            }
            var action = new CompositeAction($"{description}: {changedRows:N0} строк, {changes.Count:N0} ячеек", parts);
            try
            {
                action.Redo();
            }
            catch (InvalidOperationException ex)
            {
                foreach (var row in newRows) row.EditSink = null;
                var updatedMsgs = new List<string>(summary.Messages);
                AddMessage(updatedMsgs, ex.Message);
                return (false, summary with { Invalid = summary.Invalid + 1, Messages = updatedMsgs });
            }
            History.Push(new DelegateAction(action.Description,
                () => ReplayBulk(action, changes, newRows, false, allowFlags),
                () => ReplayBulk(action, changes, newRows, true, allowFlags)));
            return (true, null);
        });
    }

    private void ReplayBulk(IUndoableAction action, IReadOnlyList<CellChange> changes,
        IReadOnlyList<TRow> newRows, bool forward, bool allowFlags = false)
    {
        var newRowSet = new HashSet<TRow>(newRows, ReferenceEqualityComparer.Instance);
        if (changes.Any(change => (!newRowSet.Contains(change.Row) && !IsLiveBulkRow(change.Row)) ||
                                  (allowFlags ? FlagProtection(change.Row, change.ColumnKey) : BulkProtection(change.Row, change.ColumnKey)) is not null))
            throw new InvalidOperationException("Редактируемость ячеек изменилась.");

        if (!forward && newRows.Count > 0 && ValidateBulk is { } validateUndoWithRemovals &&
            action is CompositeAction { Parts.Count: 2 } composite)
        {
            CellReplay.Run(() =>
            {
                var insertion = composite.Parts[1];
                CellReplay.ApplyPart(insertion.Undo, insertion.Redo);
                var previews = BuildReplayPreviews(changes, newRowSet, forward: false);
                var errors = validateUndoWithRemovals(previews).Take(3).ToArray();
                if (errors.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
                composite.Parts[0].Undo();
            });
            return;
        }

        if (ValidateBulk is { } validate)
        {
            var previews = BuildReplayPreviews(changes, forward ? null : newRowSet, forward);
            if (forward)
            {
                foreach (var added in newRows)
                    if (!previews.ContainsKey(added))
                        previews.Add(added, PreviewRow(added));
            }
            var errors = validate(previews).Take(3).ToArray();
            if (errors.Length > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
        if (forward) action.Redo();
        else action.Undo();
    }

    private Dictionary<TRow, TRow> BuildReplayPreviews(IReadOnlyList<CellChange> changes, HashSet<TRow>? removed, bool forward)
    {
        var previews = new Dictionary<TRow, TRow>(ReferenceEqualityComparer.Instance);
        foreach (var change in forward ? changes : changes.Reverse())
        {
            if (removed?.Contains(change.Row) == true) continue;
            if (!previews.TryGetValue(change.Row, out var preview))
                previews.Add(change.Row, preview = PreviewRow(change.Row));
            preview.RestoreCell(change.ColumnKey, forward ? change.After : change.Before);
        }
        return previews;
    }

    private sealed class RowKeyComparer : IEqualityComparer<(TRow Row, string Key)>
    {
        public bool Equals((TRow Row, string Key) x, (TRow Row, string Key) y) =>
            ReferenceEquals(x.Row, y.Row) && string.Equals(x.Key, y.Key, StringComparison.Ordinal);

        public int GetHashCode((TRow Row, string Key) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Row), StringComparer.Ordinal.GetHashCode(obj.Key));
    }

    private static bool IsAmbiguousNumber(CellKind kind, string value)
    {
        if (kind is not (CellKind.Integer or CellKind.Number)) return false;
        var text = value.Trim().TrimStart('+', '-');
        int dot = text.IndexOf('.');
        return dot is >= 1 and <= 3 && text.Length == dot + 4 && text[0] != '0' &&
               text.Where((_, i) => i != dot).All(char.IsAsciiDigit);
    }
}
