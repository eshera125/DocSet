using System.Windows.Input;

namespace DocSet.Application.Common;

/// <summary>Команда для моделей Application (ICommand из System.ObjectModel, без WPF CommandManager).</summary>
public sealed class DelegateCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public DelegateCommand(Action execute)
        : this(_ => execute())
    {
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Элемент списка выбора: значение и подпись.</summary>
public sealed record PickItem<T>(T Value, string Text, string Hint = "")
{
    public override string ToString() => Text;
}

/// <summary>
/// Быстрый поиск по справочнику для пикеров редактора: подстрока без учёта регистра по любым словам запроса,
/// не больше <see cref="Limit"/> строк результата (справочник НТД — сотни записей).
/// </summary>
public sealed class SearchList<T> : ObservableBase
{
    private readonly Func<IEnumerable<PickItem<T>>> _source;
    private string _searchText = string.Empty;
    private PickItem<T>? _selected;

    public SearchList(Func<IEnumerable<PickItem<T>>> source, int limit = 60)
    {
        _source = source;
        Limit = limit;
        Refresh();
    }

    public int Limit { get; }

    public BulkObservableCollection<PickItem<T>> Results { get; } = new();

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public PickItem<T>? Selected
    {
        get => _selected;
        set => SetField(ref _selected, value);
    }

    public void Refresh()
    {
        string[] words = _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = _source()
            .Where(i => words.All(w => i.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase) || i.Hint.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .Take(Limit)
            .ToList();
        Results.ReplaceAll(found);
        Selected = found.Count > 0 ? found[0] : null;
    }
}
