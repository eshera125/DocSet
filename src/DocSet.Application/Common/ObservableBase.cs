using System.ComponentModel;
using System.Runtime.CompilerServices;
using DocSet.Application.Grid;

namespace DocSet.Application.Common;

/// <summary>Минимальная реализация INotifyPropertyChanged без сторонних библиотек.</summary>
public abstract class ObservableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (PropertyChanged is { } changed)
            CellReplay.Notify(() => changed(this, new PropertyChangedEventArgs(propertyName)));
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
