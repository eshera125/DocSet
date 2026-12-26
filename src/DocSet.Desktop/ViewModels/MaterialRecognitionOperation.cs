namespace DocSet.Desktop.ViewModels;

internal sealed class MaterialRecognitionOperation(string detail, CancellationTokenSource cancellation) : IDisposable
{
    internal string Detail { get; private set; } = detail;
    private BackgroundTaskState? _outcome;
    private bool _finished;
    internal BackgroundTaskState Outcome => _outcome ?? BackgroundTaskState.Failed;
    internal event Action? ProgressChanged;
    internal event Action? Finished;

    internal void Cancel()
    {
        if (!_finished) cancellation.Cancel();
    }

    internal void Report(string detail)
    {
        Detail = detail;
        ProgressChanged?.Invoke();
    }

    internal void Complete(BackgroundTaskState outcome, string detail)
    {
        _outcome = outcome;
        Detail = detail;
    }

    public void Dispose()
    {
        if (_finished) return;
        _finished = true;
        if (_outcome is null)
        {
            _outcome = cancellation.IsCancellationRequested ? BackgroundTaskState.Cancelled : BackgroundTaskState.Failed;
            Detail = cancellation.IsCancellationRequested ? "Обработка отменена." : "Не удалось завершить обработку.";
        }
        Finished?.Invoke();
        Finished = null;
        ProgressChanged = null;
    }
}
