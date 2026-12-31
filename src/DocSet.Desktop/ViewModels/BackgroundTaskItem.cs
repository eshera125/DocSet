using DocSet.Application.Common;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Mvvm;

namespace DocSet.Desktop.ViewModels;

public enum BackgroundTaskState
{
    Running,
    Completed,
    Warning,
    Cancelled,
    Failed,
}

/// <summary>Запись фоновой или длительной операции оболочки (распознавание, пакетный выпуск, резервная копия).</summary>
public sealed class BackgroundTaskItem : ObservableBase
{
    private Action? _cancel;
    private string _title;
    private string _detail;
    private BackgroundTaskState _state;
    private DateTimeOffset? _finishedAt;

    public BackgroundTaskItem(string category, string title, string detail, Action? cancel = null, bool isModal = false)
    {
        Id = Guid.NewGuid();
        Category = category;
        IsModal = isModal;
        _title = title;
        _detail = detail;
        _state = BackgroundTaskState.Running;
        _cancel = cancel;
        StartedAt = DateTimeOffset.Now;
        CancelCommand = new RelayCommand(() => _cancel?.Invoke(), () => CanCancel);
    }

    public Guid Id { get; }

    public string Category { get; }
    public bool IsModal { get; }
    public string ExecutionLabel => IsModal ? "В диалоге" : "В фоне";

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset? FinishedAt
    {
        get => _finishedAt;
        private set
        {
            if (SetField(ref _finishedAt, value))
            {
                OnPropertyChanged(nameof(TimeLabel));
                OnPropertyChanged(nameof(TooltipLabel));
            }
        }
    }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public string Detail
    {
        get => _detail;
        set => SetField(ref _detail, value);
    }

    public BackgroundTaskState State
    {
        get => _state;
        private set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(StateLabel));
                OnPropertyChanged(nameof(BadgeTone));
                CancelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsRunning => State == BackgroundTaskState.Running;

    public bool CanCancel => IsRunning && _cancel is not null;

    public string TimeLabel => (FinishedAt ?? StartedAt).ToLocalTime().ToString("HH:mm:ss");
    public string TooltipLabel => $"{TimeLabel} · {ExecutionLabel}";

    public string StateLabel => State switch
    {
        BackgroundTaskState.Running => "Выполняется",
        BackgroundTaskState.Completed => "Готово",
        BackgroundTaskState.Warning => "Внимание",
        BackgroundTaskState.Cancelled => "Отменено",
        BackgroundTaskState.Failed => "Ошибка",
        _ => "",
    };

    public StatusTone BadgeTone => State switch
    {
        BackgroundTaskState.Running => StatusTone.Info,
        BackgroundTaskState.Completed => StatusTone.Success,
        BackgroundTaskState.Warning => StatusTone.Warning,
        BackgroundTaskState.Cancelled => StatusTone.Neutral,
        BackgroundTaskState.Failed => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    public RelayCommand CancelCommand { get; }

    internal void Update(string detail, string? title = null)
    {
        if (title is not null) Title = title;
        Detail = detail;
    }

    internal void Finish(BackgroundTaskState state, string detail)
    {
        _cancel = null;
        Detail = detail;
        FinishedAt = DateTimeOffset.Now;
        State = state;
    }
}
