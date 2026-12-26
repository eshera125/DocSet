using DocSet.Application.Common;

namespace DocSet.Application.Grid;

/// <summary>Фильтр одной колонки. Изменение условий сразу поднимает Changed (применение — с задержкой в UI).</summary>
public abstract class ColumnFilter : ObservableBase
{
    protected ColumnFilter(GridColumn column)
    {
        Column = column;
    }

    public GridColumn Column { get; }

    public string ColumnKey => Column.Key;

    public abstract bool IsActive { get; }

    public event EventHandler? Changed;

    public abstract bool Matches(IGridRow row);

    public abstract void Clear();

    protected void RaiseChanged()
    {
        OnPropertyChanged(nameof(IsActive));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Текст: «содержит» или «точно равно» (без учёта регистра).</summary>
public sealed class TextFilter(GridColumn column) : ColumnFilter(column)
{
    private string _text = string.Empty;
    private bool _exact;

    public string Text
    {
        get => _text;
        set
        {
            if (SetField(ref _text, value ?? string.Empty))
            {
                RaiseChanged();
            }
        }
    }

    public bool Exact
    {
        get => _exact;
        set
        {
            if (SetField(ref _exact, value) && _text.Length > 0)
            {
                RaiseChanged();
            }
        }
    }

    public override bool IsActive => _text.Length > 0;

    public override bool Matches(IGridRow row)
    {
        string value = row.GetCellText(ColumnKey);
        return _exact
            ? string.Equals(value.Trim(), _text.Trim(), StringComparison.OrdinalIgnoreCase)
            : value.Contains(_text, StringComparison.OrdinalIgnoreCase);
    }

    public override void Clear()
    {
        _exact = false;
        OnPropertyChanged(nameof(Exact));
        Text = string.Empty;
    }
}

/// <summary>Число: от/до включительно. «от = до» даёт точное значение.</summary>
public sealed class NumberFilter : ColumnFilter
{
    private string _minText = string.Empty;
    private string _maxText = string.Empty;
    private decimal? _min;
    private decimal? _max;
    private string? _error;

    public NumberFilter(GridColumn column)
        : base(column)
    {
        if (column.Kind is not (CellKind.Integer or CellKind.Number))
        {
            throw new ArgumentException($"Колонка {column.Key} не числовая");
        }
    }

    private decimal? Value(IGridRow row) => row.GetNumber(ColumnKey);

    public string MinText
    {
        get => _minText;
        set
        {
            if (SetField(ref _minText, value ?? string.Empty))
            {
                Reparse();
            }
        }
    }

    public string MaxText
    {
        get => _maxText;
        set
        {
            if (SetField(ref _maxText, value ?? string.Empty))
            {
                Reparse();
            }
        }
    }

    public string? Error
    {
        get => _error;
        private set => SetField(ref _error, value);
    }

    public override bool IsActive => _min.HasValue || _max.HasValue;

    public override bool Matches(IGridRow row)
    {
        var v = Value(row);
        if (v is null)
        {
            return false;
        }

        return (_min is null || v >= _min) && (_max is null || v <= _max);
    }

    public override void Clear()
    {
        _minText = string.Empty;
        _maxText = string.Empty;
        OnPropertyChanged(nameof(MinText));
        OnPropertyChanged(nameof(MaxText));
        Reparse();
    }

    private void Reparse()
    {
        bool okMin = CellValueParsers.TryParseDecimal(_minText, out var min, out var e1);
        bool okMax = CellValueParsers.TryParseDecimal(_maxText, out var max, out var e2);
        _min = okMin ? min : null;
        _max = okMax ? max : null;
        Error = e1 ?? e2;
        RaiseChanged();
    }
}

/// <summary>Дата: с/по включительно.</summary>
public sealed class DateFilter : ColumnFilter
{
    private string _fromText = string.Empty;
    private string _toText = string.Empty;
    private DateTime? _from;
    private DateTime? _to;
    private string? _error;

    public DateFilter(GridColumn column)
        : base(column)
    {
        if (column.Kind != CellKind.Date)
        {
            throw new ArgumentException($"Колонка {column.Key} не дата");
        }
    }

    private DateTime? Value(IGridRow row) => row.GetDate(ColumnKey);

    public string FromText
    {
        get => _fromText;
        set
        {
            if (SetField(ref _fromText, value ?? string.Empty))
            {
                Reparse();
            }
        }
    }

    public string ToText
    {
        get => _toText;
        set
        {
            if (SetField(ref _toText, value ?? string.Empty))
            {
                Reparse();
            }
        }
    }

    public string? Error
    {
        get => _error;
        private set => SetField(ref _error, value);
    }

    public override bool IsActive => _from.HasValue || _to.HasValue;

    public override bool Matches(IGridRow row)
    {
        var v = Value(row);
        if (v is null)
        {
            return false;
        }

        return (_from is null || v >= _from) && (_to is null || v <= _to);
    }

    public override void Clear()
    {
        _fromText = string.Empty;
        _toText = string.Empty;
        OnPropertyChanged(nameof(FromText));
        OnPropertyChanged(nameof(ToText));
        Reparse();
    }

    private void Reparse()
    {
        bool okFrom = CellValueParsers.TryParseDate(_fromText, out var from, out var e1);
        bool okTo = CellValueParsers.TryParseDate(_toText, out var to, out var e2);
        _from = okFrom ? from : null;
        _to = okTo ? to : null;
        Error = e1 ?? e2;
        RaiseChanged();
    }
}

public sealed class ChoiceFilterItem : ObservableBase
{
    private readonly Action _onChanged;
    private bool _isChecked = true;

    public ChoiceFilterItem(string value, Action onChanged)
    {
        Value = value;
        _onChanged = onChanged;
    }

    public string Value { get; }

    public string Display => Value.Length == 0 ? "(пусто)" : Value;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
            {
                _onChanged();
            }
        }
    }

    /// <summary>Изменить отметку без уведомления фильтра — вызывающий поднимет одно общее событие.</summary>
    internal void SetSilently(bool value) => SetField(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>Список значений: отмеченные значения проходят фильтр.</summary>
public sealed class ChoiceFilter : ColumnFilter
{
    private HashSet<string> _allowed;

    public ChoiceFilter(GridColumn column)
        : base(column)
    {
        var values = (column.Choices ?? Array.Empty<string>()).Append(string.Empty).ToArray();
        Items = values.Select(v => new ChoiceFilterItem(v, OnItemChanged)).ToArray();
        _allowed = new HashSet<string>(values, StringComparer.Ordinal);
    }

    public IReadOnlyList<ChoiceFilterItem> Items { get; }

    public override bool IsActive => Items.Any(i => !i.IsChecked);

    public override bool Matches(IGridRow row)
    {
        // Вызывается только для активного фильтра: проходят только отмеченные значения.
        return _allowed.Contains(row.GetCellText(ColumnKey));
    }

    /// <summary>Оставить только одно значение (быстрый фильтр «точно равно»).</summary>
    public void Only(string value)
    {
        foreach (var item in Items)
        {
            item.SetSilently(string.Equals(item.Value, value, StringComparison.Ordinal));
        }

        OnItemChanged();
    }

    public override void Clear()
    {
        foreach (var item in Items)
        {
            item.SetSilently(true);
        }

        OnItemChanged();
    }

    private void OnItemChanged()
    {
        _allowed = new HashSet<string>(Items.Where(i => i.IsChecked).Select(i => i.Value), StringComparer.Ordinal);
        RaiseChanged();
    }
}

/// <summary>Выбор отображаемых значений колонки, включая пустые.</summary>
public sealed class ValueFilter(GridColumn column) : ColumnFilter(column)
{
    private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
    private IReadOnlyList<ChoiceFilterItem> _items = [];
    public IReadOnlyList<ChoiceFilterItem> Items => _items;
    public override bool IsActive => _excluded.Count > 0;
    public override bool Matches(IGridRow row) => !_excluded.Contains(row.GetCellText(ColumnKey));

    public void RefreshValues(IEnumerable<IGridRow> rows)
    {
        _items = rows.Select(r => r.GetCellText(ColumnKey)).Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.CurrentCultureIgnoreCase)
            .Select(v =>
            {
                var item = new ChoiceFilterItem(v, () => ChangedItem(v));
                item.SetSilently(!_excluded.Contains(v));
                return item;
            }).ToArray();
        OnPropertyChanged(nameof(Items));
    }

    private void ChangedItem(string value)
    {
        if (_items.First(i => i.Value == value).IsChecked) _excluded.Remove(value);
        else _excluded.Add(value);
        RaiseChanged();
    }

    public void SetAll(bool selected)
    {
        foreach (var item in _items)
        {
            item.SetSilently(selected);
            if (selected) _excluded.Remove(item.Value);
            else _excluded.Add(item.Value);
        }
        RaiseChanged();
    }

    public override void Clear()
    {
        _excluded.Clear();
        foreach (var item in _items) item.SetSilently(true);
        RaiseChanged();
    }
}

/// <summary>Флажок: все / отмеченные / неотмеченные.</summary>
public sealed class BoolFilter(GridColumn column) : ColumnFilter(column)
{
    private int _modeIndex;

    public static IReadOnlyList<string> Modes { get; } = ["Все", "Отмеченные", "Неотмеченные"];

    public int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (SetField(ref _modeIndex, Math.Clamp(value, 0, 2)))
            {
                RaiseChanged();
            }
        }
    }

    public override bool IsActive => _modeIndex != 0;

    public override bool Matches(IGridRow row) => _modeIndex switch
    {
        1 => row.GetFlag(ColumnKey),
        2 => !row.GetFlag(ColumnKey),
        _ => true,
    };

    public override void Clear() => ModeIndex = 0;
}

/// <summary>Набор фильтров всех колонок плюс быстрый поиск по тексту.</summary>
public class GridFilterSet
{
    private readonly IReadOnlyList<string> _quickSearchKeys;
    private bool _suppress;
    private string _quickSearch = string.Empty;

    public GridFilterSet(GridColumnSet columns)
    {
        _quickSearchKeys = columns.QuickSearchKeys;
        var map = new Dictionary<string, ColumnFilter>(StringComparer.Ordinal);
        foreach (var column in columns.All)
        {
            ColumnFilter filter = column.Kind switch
            {
                CellKind.Bool => new BoolFilter(column),
                CellKind.Integer or CellKind.Number => new NumberFilter(column),
                CellKind.Date => new DateFilter(column),
                CellKind.Choice => new ChoiceFilter(column),
                _ => new TextFilter(column),
            };
            filter.Changed += (_, _) => RaiseChanged();
            map[column.Key] = filter;
        }

        ByColumn = map;
        var values = columns.All.ToDictionary(c => c.Key, c => new ValueFilter(c), StringComparer.Ordinal);
        foreach (var filter in values.Values) filter.Changed += (_, _) => RaiseChanged();
        ValuesByColumn = values;
    }

    public IReadOnlyDictionary<string, ColumnFilter> ByColumn { get; }

    public IReadOnlyDictionary<string, ValueFilter> ValuesByColumn { get; }

    public event EventHandler? Changed;

    public string QuickSearch
    {
        get => _quickSearch;
        set
        {
            value ??= string.Empty;
            if (!string.Equals(_quickSearch, value, StringComparison.Ordinal))
            {
                _quickSearch = value;
                RaiseChanged();
            }
        }
    }

    public bool IsAnyActive => _quickSearch.Trim().Length > 0 || ByColumn.Values.Any(f => f.IsActive) || ValuesByColumn.Values.Any(f => f.IsActive);

    public int ActiveCount => ByColumn.Keys.Count(k => ByColumn[k].IsActive || ValuesByColumn[k].IsActive) + (_quickSearch.Trim().Length > 0 ? 1 : 0);

    /// <summary>Предикат для представления; null — фильтров нет.</summary>
    public Predicate<IGridRow>? BuildPredicate()
    {
        var active = ByColumn.Values.Concat<ColumnFilter>(ValuesByColumn.Values).Where(f => f.IsActive).ToArray();
        string q = _quickSearch.Trim();
        if (active.Length == 0 && q.Length == 0)
        {
            return null;
        }

        return row =>
        {
            foreach (var f in active)
            {
                if (!f.Matches(row))
                {
                    return false;
                }
            }

            return q.Length == 0 || QuickMatch(row, q);
        };
    }

    public void ClearAll()
    {
        _suppress = true;
        try
        {
            foreach (var f in ByColumn.Values)
            {
                f.Clear();
            }

            foreach (var f in ValuesByColumn.Values) f.Clear();
            _quickSearch = string.Empty;
        }
        finally
        {
            _suppress = false;
        }

        RaiseChanged();
    }

    private bool QuickMatch(IGridRow row, string q)
    {
        foreach (var key in _quickSearchKeys)
        {
            if (row.GetCellText(key).Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void RaiseChanged()
    {
        if (!_suppress)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
