using System.Collections.ObjectModel;
using DocSet.Application.Common;

namespace DocSet.Desktop.ViewModels;

public sealed class BatchActChoice(Guid id, string title, bool visibleInTable, bool included) : ObservableBase
{
    private bool _included = included;
    public Guid Id { get; } = id;
    public string Title { get; } = title;
    public bool VisibleInTable { get; } = visibleInTable;
    public bool Included { get => _included; set => SetField(ref _included, value); }
}

public sealed class BatchActSelection(IEnumerable<BatchActChoice> initial)
{
    public ObservableCollection<BatchActChoice> Rows { get; } = new(initial);
    public Guid[] SelectedIds() => Rows.Where(row => row.Included).Select(row => row.Id).ToArray();

    public void Move(BatchActChoice row, int direction)
    {
        int from = Rows.IndexOf(row);
        if (from < 0) return;
        int target = from + direction;
        while (target >= 0 && target < Rows.Count && !Rows[target].Included) target += direction;
        if (target >= 0 && target < Rows.Count) Rows.Move(from, target);
    }
}
