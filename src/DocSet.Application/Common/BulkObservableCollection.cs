using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DocSet.Application.Common;

/// <summary>
/// ObservableCollection с пакетными операциями. Крупный пакет — одно уведомление Reset вместо
/// тысяч Add/Remove (каждое из которых заставляет представление и DataGrid пересчитываться).
/// Небольшой пакет — поштучные уведомления, чтобы DataGrid сохранял выделение и прокрутку.
/// </summary>
public class BulkObservableCollection<T> : ObservableCollection<T>
    where T : class
{
    /// <summary>До этого размера пакета уведомления идут поштучно.</summary>
    public const int ItemNotificationThreshold = 16;

    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    public void AddRange(IReadOnlyList<T> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        if (items.Count <= ItemNotificationThreshold)
        {
            foreach (var item in items)
            {
                Add(item);
            }

            return;
        }

        CheckReentrancy();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    /// <summary>
    /// Вставка по индексам. Записи должны быть упорядочены по возрастанию индекса; индекс — итоговая
    /// позиция элемента после вставки всех записей (так восстанавливается порядок при undo удаления).
    /// </summary>
    public void InsertAt(IReadOnlyList<(int Index, T Item)> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        if (entries.Count <= ItemNotificationThreshold)
        {
            foreach (var (index, item) in entries)
            {
                Insert(Math.Clamp(index, 0, Count), item);
            }

            return;
        }

        CheckReentrancy();
        foreach (var (index, item) in entries)
        {
            Items.Insert(Math.Clamp(index, 0, Items.Count), item);
        }

        RaiseReset();
    }

    public void RemoveItems(IReadOnlyCollection<T> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        if (items.Count <= ItemNotificationThreshold)
        {
            foreach (var item in items)
            {
                Remove(item);
            }

            return;
        }

        CheckReentrancy();
        var remove = new HashSet<T>(items, ReferenceEqualityComparer.Instance);
        var kept = new List<T>(Math.Max(0, Items.Count - remove.Count));
        foreach (var item in Items)
        {
            if (!remove.Contains(item))
            {
                kept.Add(item);
            }
        }

        Items.Clear();
        foreach (var item in kept)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
