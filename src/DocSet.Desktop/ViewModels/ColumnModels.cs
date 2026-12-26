using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Desktop.Mvvm;

namespace DocSet.Desktop.ViewModels;

/// <summary>Содержимое заголовка колонки: название, фильтр, номер уровня сортировки.</summary>
public sealed class ColumnHeaderModel : ObservableBase
{
    private string _sortBadge = string.Empty;

    public ColumnHeaderModel(GridColumn column, ColumnFilter filter, ValueFilter values, Action refreshValues, Action<bool> sort)
    {
        Column = column;
        Filter = filter;
        Values = values;
        values.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ColumnFilter.IsActive)) OnPropertyChanged(nameof(IsFilterActive)); };
        filter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ColumnFilter.IsActive))
            {
                OnPropertyChanged(nameof(IsFilterActive));
            }
        };
        ClearFilterCommand = new RelayCommand(() => { filter.Clear(); values.Clear(); });
        RefreshValuesCommand = new RelayCommand(refreshValues);
        SelectAllValuesCommand = new RelayCommand(() => values.SetAll(true));
        DeselectAllValuesCommand = new RelayCommand(() => values.SetAll(false));
        SortAscendingCommand = new RelayCommand(() => sort(false));
        SortDescendingCommand = new RelayCommand(() => sort(true));
    }

    public GridColumn Column { get; }

    public string Key => Column.Key;

    public string Title => Column.Header;

    public ColumnFilter Filter { get; }

    public ValueFilter Values { get; }

    public bool IsFilterActive => Filter.IsActive || Values.IsActive;

    public RelayCommand RefreshValuesCommand { get; }

    public RelayCommand SelectAllValuesCommand { get; }

    public RelayCommand DeselectAllValuesCommand { get; }

    /// <summary>Номер уровня при сортировке по нескольким колонкам (Shift+щелчок).</summary>
    public string SortBadge
    {
        get => _sortBadge;
        set => SetField(ref _sortBadge, value);
    }

    public RelayCommand ClearFilterCommand { get; }

    public RelayCommand SortAscendingCommand { get; }

    public RelayCommand SortDescendingCommand { get; }

    public override string ToString() => Title;
}

/// <summary>Пункт меню «Колонки»: видимость колонки.</summary>
public sealed class ColumnOptionViewModel(string key, string title) : ObservableBase
{
    private bool _isVisible = true;

    public string Key { get; } = key;

    public string Title { get; } = title;

    public bool IsVisible
    {
        get => _isVisible;
        set => SetField(ref _isVisible, value);
    }
}
