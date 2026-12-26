using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Pdf;

namespace DocSet.Desktop.Views;

public partial class BatchReleaseWindow : Window
{
    private readonly ObjectSession _session;
    private readonly BatchGenerationService _service;
    private readonly BatchActSelection _selection;
    private readonly ShellViewModel? _shell;
    private readonly ICollectionView _orderedActs;
    private readonly ObservableCollection<SectionChoice> _sections;
    private readonly HashSet<PdfAttachmentSelection> _excluded = [];
    private BatchPlan? _plan;
    private BatchResult? _result;
    private CancellationTokenSource? _busy;
    private int _includedActCount;
    private bool _historyLoaded;
    private bool _initialized;

    internal BatchReleaseWindow(ObjectSession session, BatchActSelection selection, ShellViewModel? shell = null)
    {
        InitializeComponent();
        _session = session;
        _selection = selection;
        _shell = shell;
        _service = new(session.Generation, session.Files, session.Location, LocalPdfBatchEngine.CreateDeferredFromEnvironment());
        _orderedActs = CollectionViewSource.GetDefaultView(selection.Rows);
        _orderedActs.Filter = value => value is BatchActChoice row && (VisibleOnly.IsChecked != true || row.VisibleInTable) &&
            row.Title.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        ActList.ItemsSource = _orderedActs;
        _sections = new(BatchPdfSections.All.Select(section => new SectionChoice(section)));
        SectionList.ItemsSource = _sections;
        _includedActCount = selection.Rows.Count(row => row.Included);

        if (UiSettings.Current.LastBatchOutputFolder is { Length: > 0 } savedFolder && Directory.Exists(savedFolder))
            Destination.Text = savedFolder;

        UpdateSelectionSummary();
        UpdateModeDescription();
        _initialized = true;
        foreach (var row in selection.Rows)
        {
            row.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(BatchActChoice.Included)) return;
                _includedActCount += row.Included ? 1 : -1;
                UpdateSelectionSummary();
                InvalidateReview();
            };
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Dialogs.FitToWorkArea(this);
        Closing += (_, e) =>
        {
            if (_busy is null) return;
            e.Cancel = true;
            _busy.Cancel();
        };
    }

    private void UpdateSelectionSummary()
    {
        SelectionSummary.Text = $"Выбрано {_includedActCount} из {_selection.Rows.Count}";
        ReviewNext.IsEnabled = _includedActCount > 0 && HasFormats(OutputOptions());
    }

    private void OnFilter(object sender, RoutedEventArgs e) => _orderedActs?.Refresh();
    private void OnSelectVisible(object sender, RoutedEventArgs e) { foreach (var row in _orderedActs.OfType<BatchActChoice>()) row.Included = true; }
    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        VisibleOnly.IsChecked = false;
        Search.Clear();
        _orderedActs.Refresh();
        foreach (var row in _selection.Rows) row.Included = true;
    }
    private void OnClear(object sender, RoutedEventArgs e) { foreach (var row in _selection.Rows) row.Included = false; }
    private void OnUp(object sender, RoutedEventArgs e) => MoveAct(-1);
    private void OnDown(object sender, RoutedEventArgs e) => MoveAct(1);
    private void MoveAct(int direction)
    {
        if (ActList.SelectedItem is not BatchActChoice { Included: true } row) return;
        _selection.Move(row, direction);
        ActList.SelectedItem = row;
        ActList.ScrollIntoView(row);
        InvalidateReview();
    }

    private void OnSectionUp(object sender, RoutedEventArgs e) => MoveSection(-1);
    private void OnSectionDown(object sender, RoutedEventArgs e) => MoveSection(1);
    private void MoveSection(int direction)
    {
        int index = SectionList.SelectedIndex;
        if (index < 0 || index + direction < 0 || index + direction >= _sections.Count) return;
        _sections.Move(index, index + direction);
        InvalidateReview();
    }

    private void OnOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!_initialized) return;
        UpdateSelectionSummary();
        if (_plan is not null) InvalidateReview();
    }

    private void OnDestinationChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initialized) return;
        if (_plan is not null) UpdatePublication();
        else Generate.IsEnabled = false;
    }

    private void OnPdfFileChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: AttachmentChoice choice } box) return;
        if (box.IsChecked == true) _excluded.Remove(choice.Key); else _excluded.Add(choice.Key);
        InvalidateReview();
    }

    private void InvalidateReview()
    {
        if (_plan is null) return;
        _plan = null;
        Generate.IsEnabled = false;
        Recheck.Visibility = Visibility.Visible;
        StatusText.Text = "Состав или параметры изменились. Обновите проверку.";
    }

    private void OnBackToActs(object sender, RoutedEventArgs e) => Steps.SelectedItem = PickStep;

    private void OnStepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || !ReferenceEquals(e.OriginalSource, Steps)) return;
        if (ReferenceEquals(Steps.SelectedItem, HistoryStep) && !_historyLoaded && _busy is null)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (ReferenceEquals(Steps.SelectedItem, HistoryStep) && !_historyLoaded && _busy is null)
                    await LoadHistoryAsync();
            });
        }
    }

    private async void OnReview(object sender, RoutedEventArgs e)
    {
        if (_includedActCount == 0) return;
        if (!HasFormats(OutputOptions()))
        {
            StatusText.Text = "Выберите хотя бы один формат или копии приложений.";
            return;
        }
        ReviewStep.IsEnabled = true;
        Steps.SelectedItem = ReviewStep;
        await CheckAsync();
    }

    private async void OnCheck(object sender, RoutedEventArgs e) => await CheckAsync();

    private async Task CheckAsync()
    {
        var ids = _selection.SelectedIds();
        if (ids.Length == 0) { StatusText.Text = "Выберите хотя бы один акт"; return; }
        bool design = Design.IsChecked == true;
        var options = OutputOptions();
        if (!HasFormats(options)) { StatusText.Text = "Выберите хотя бы один формат или копии приложений."; return; }
        Guid? selectedId = (Checks.SelectedItem as ReviewRow)?.Plan.ActId;
        await RunAsync("Проверяю реквизиты, шаблоны и файлы", async token =>
        {
            _plan = await Task.Run(() => _service.Prepare(_session.Generation.PlanBatch(ids, design, token), options, token), token);
            var rows = _plan.Acts.Select(a => new ReviewRow(a, $"{a.Title} · {a.WorkTitle}",
                a.IsReady ? "Готов" : a.CanDraft ? "Черновик" : "Ошибка")).ToArray();
            Checks.ItemsSource = rows;
            Checks.SelectedItem = rows.FirstOrDefault(row => row.Plan.ActId == selectedId) ?? rows.FirstOrDefault();
            Recheck.Visibility = Visibility.Collapsed;
            var configured = _plan.Acts.FirstOrDefault()?.SectionOrder ?? [];
            if (CustomOrder.IsChecked != true)
            {
                _sections.Clear();
                foreach (var section in configured.Concat(BatchPdfSections.All).Distinct()) _sections.Add(new(section));
            }
            UpdatePublication();
            StatusText.Text = $"Готовы {_plan.Acts.Count(a => a.IsReady)} из {_plan.Acts.Count}. Остальные акты отмечены в списке готовности.";
        });
    }

    private void OnCheckSelected(object sender, SelectionChangedEventArgs e)
    {
        var act = (Checks.SelectedItem as ReviewRow)?.Plan;
        Diagnostics.Text = act is null ? "" : string.Join(Environment.NewLine, act.Issues.Select(Describe));
        if (act?.Preflight is not { } check) { PdfFiles.ItemsSource = null; return; }
        var options = OutputOptions();
        string registry = string.Join(Environment.NewLine, check.Texts.Registries.Select(r => r.Title));
        string[] composition = ["Состав: АОСР", registry, .. check.Attachments.Select(a => a.Description + (a.Exists ? "" : " — " + a.Status))];
        Diagnostics.Text += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, composition.Where(s => s.Length > 0));
        PdfFiles.ItemsSource = BatchPdfSections.Order(act, options).SelectMany(section => check.Attachments
            .Where(a => a.Section == section && a.DocumentId.HasValue && a.Exists)
            .Select(a => new AttachmentChoice(new(act.ActId, a.Context, a.DocumentId!.Value),
                $"{BatchPdfSections.Title(section)} · {a.Description}", !_excluded.Contains(new(act.ActId, a.Context, a.DocumentId.Value))))).ToArray();
    }

    private static bool HasFormats(BatchOutputOptions options) => options.Docx || options.Xlsx || options.CopyAttachments || options.Pdf;

    private BatchReleaseMode CurrentMode() =>
        Mode?.SelectedIndex is >= 0 and <= 3 ? (BatchReleaseMode)Mode.SelectedIndex : BatchReleaseMode.ReadyOnly;

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeDescription is null) return;
        UpdateModeDescription();
        if (_plan is not null) UpdatePublication();
    }

    private void UpdateModeDescription()
    {
        if (ModeDescription is null) return;
        ModeDescription.Text = DescribeMode(CurrentMode(), _plan);
    }

    internal static string DescribeMode(BatchReleaseMode mode, BatchPlan? plan = null) => mode switch
    {
        BatchReleaseMode.ReadyOnly =>
            "Официальный выпуск только полностью готовых актов (уровень 3) с записью в историю и закреплением редакции; неготовые акты пропускаются.",
        BatchReleaseMode.DraftsAllowed => plan is null
            ? "Смешанный режим: готовые акты выпускаются официально (с записью в историю и закреплением редакции), а неготовые формируются черновиками без официального выпуска."
            : $"Смешанный режим: готовые акты ({plan.Acts.Count(a => a.IsReady)}) выпускаются официально с записью в историю и закреплением редакции, а неготовые ({plan.Acts.Count(a => !a.IsReady && a.CanDraft)}) — черновиками без официального выпуска.",
        BatchReleaseMode.RequireAllReady =>
            "Официальный выпуск всего пакета только при полной готовности каждого выбранного акта; при замечаниях выпуск пакета отменяется.",
        BatchReleaseMode.DraftOnly =>
            "Исключительно черновое формирование: все доступные акты формируются как черновики, официальный выпуск не регистрируется, статус и история редакций не изменяются.",
        _ => string.Empty,
    };

    private void UpdatePublication()
    {
        UpdateModeDescription();
        if (_plan is null)
        {
            Generate.IsEnabled = false;
            return;
        }
        var options = OutputOptions();
        var formats = new List<string>();
        if (options.Docx) formats.Add("DOCX");
        if (options.Xlsx) formats.Add("XLSX при необходимости");
        if (options.CopyAttachments) formats.Add("копии приложений");
        if (options.Pdf) formats.Add("PDF актов");
        if (options.CombinedPdf) formats.Add("общий PDF");
        string modeNote = CurrentMode() switch
        {
            BatchReleaseMode.DraftsAllowed => " Готовые акты будут выпущены официально, неготовые — черновиками.",
            BatchReleaseMode.DraftOnly => " Только черновики без официального выпуска и без изменения истории.",
            _ => "",
        };
        string folderNote = string.IsNullOrWhiteSpace(Destination.Text)
            ? " Укажите папку назначения для выпуска."
            : $" Папка: {Destination.Text}.";
        PublicationSummary.Text = $"Выбрано актов: {_plan.Acts.Count}. Форматы: {string.Join(", ", formats)}. Каждый запуск создаёт отдельную папку.{modeNote}{folderNote}";
        Generate.IsEnabled = !string.IsNullOrWhiteSpace(Destination.Text);
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        string? initial = ResolveBrowseInitialDirectory(Destination.Text, UiSettings.Current.LastBatchOutputFolder);
        if (Dialogs.PickFolder(this, "Папка назначения для выпусков АОСР", initial) is not { } folder) return;
        Destination.Text = folder;
        UiSettings.Current.LastBatchOutputFolder = folder;
        if (_plan is not null) UpdatePublication();
    }

    internal static string? ResolveBrowseInitialDirectory(string? currentDestination, string? lastFolder)
    {
        string? chosen = !string.IsNullOrWhiteSpace(currentDestination) ? currentDestination.Trim() : lastFolder?.Trim();
        if (string.IsNullOrWhiteSpace(chosen)) return null;
        string trimmed = chosen.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? parent = Path.GetDirectoryName(trimmed);
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
        return Directory.Exists(chosen) ? chosen : null;
    }

    private async void OnGenerate(object sender, RoutedEventArgs e)
    {
        if (_plan is not { } plan) return;
        var options = OutputOptions();
        var mode = CurrentMode();
        string folder = Destination.Text;
        if (string.IsNullOrWhiteSpace(folder)) return;
        UiSettings.Current.LastBatchOutputFolder = folder;

        BackgroundTaskItem? bgTask = null;
        var progress = new Progress<BatchProgress>(item =>
        {
            if (_busy is null) return;
            Progress.IsIndeterminate = false;
            Progress.Maximum = item.Total;
            Progress.Value = item.Completed;
            StatusText.Text = item.Message;
            if (bgTask is not null) _shell?.UpdateBackgroundTask(bgTask, item.Message);
        });
        await RunAsync("Начинаю выпуск", async token =>
        {
            bgTask = _shell?.StartBackgroundTask("Пакетный выпуск", $"Пакетный выпуск ({plan.Acts.Count} актов)",
                "Формирование пакета АОСР…", () => _busy?.Cancel(), isModal: true);
            var finalState = BackgroundTaskState.Completed;
            string finalDetail = "Пакет сформирован.";
            try
            {
                var result = await Task.Run(() => _service.Generate(plan, options, folder, mode, progress, token));
                _historyLoaded = false;
                ShowResult(result);
                _plan = null;
                Generate.IsEnabled = false;
                finalState = result.Status switch
                {
                    BatchStatus.Published or BatchStatus.WithDrafts => BackgroundTaskState.Completed,
                    BatchStatus.Partial or BatchStatus.Rejected => BackgroundTaskState.Warning,
                    BatchStatus.Cancelled => BackgroundTaskState.Cancelled,
                    _ => BackgroundTaskState.Failed,
                };
                finalDetail = $"{Status(result.Status)} · актов: {result.Acts.Count}";
            }
            catch (OperationCanceledException)
            {
                finalState = BackgroundTaskState.Cancelled;
                finalDetail = "Пакетный выпуск отменён.";
                throw;
            }
            catch (Exception error)
            {
                finalState = BackgroundTaskState.Failed;
                finalDetail = error.Message;
                throw;
            }
            finally
            {
                if (bgTask is not null) _shell?.FinishBackgroundTask(bgTask, finalState, finalDetail);
            }
        });
    }

    private void ShowResult(BatchResult result)
    {
        _result = result;
        string common = result.CombinedPdf is { } pdf ? $" · общий PDF, {pdf.Pages} стр." : "";
        Summary.Text = $"{Status(result.Status)} · {result.StartedAt:g}{common}" +
            (result.Issues.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, result.Issues.Select(Describe)));
        Results.ItemsSource = result.Acts.Select(a => new ResultRow(a, $"{a.Title} · {Status(a.Status)}" +
            (a.Pdf is { } individual ? $" · {individual.Pages} стр." : ""))).ToArray();
        OpenOutput.IsEnabled = result.Folder is not null && Directory.Exists(result.Folder);
        OpenCombined.IsEnabled = OpenOutput.IsEnabled && result.CombinedPdf is not null;
        VerifyOutput.IsEnabled = result.Folder is not null;
        Results.SelectedIndex = result.Acts.Count == 0 ? -1 : 0;
        ResultsStep.IsEnabled = true;
        Steps.SelectedItem = ResultsStep;
        StatusText.Text = Status(result.Status);
    }

    private void OnResultSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = Results.SelectedItem as ResultRow;
        ResultDetails.Text = row is null ? "" : string.Join(Environment.NewLine, row.Result.Issues.Select(Describe));
        OpenAct.IsEnabled = OpenOutput.IsEnabled && row?.Result.Folder is not null;
        OpenPdf.IsEnabled = OpenAct.IsEnabled && row?.Result.Pdf is not null;
    }

    private BatchOutputOptions OutputOptions() => new(Docx.IsChecked == true, Xlsx.IsChecked == true, Copies.IsChecked == true,
        Pdf.IsChecked == true, Pdf.IsChecked == true && Combined.IsChecked == true)
    {
        PdfSections = CustomOrder.IsChecked == true ? _sections.Where(s => s.Included).Select(s => s.Section).ToArray() : null,
        ExcludedPdfAttachments = _excluded.ToArray(),
    };

    private async Task RunAsync(string message, Func<CancellationToken, Task> work, bool disableSteps = true)
    {
        if (_busy is not null) return;
        using var source = new CancellationTokenSource();
        _busy = source;
        if (disableSteps) Steps.IsEnabled = false;
        LoadHistoryButton.IsEnabled = false;
        CloseWizard.IsEnabled = false;
        CancelWork.IsEnabled = true;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        StatusText.Text = message;
        try { await work(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { StatusText.Text = "Операция отменена"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        { StatusText.Text = e.Message; }
        finally
        {
            _busy = null;
            Steps.IsEnabled = CloseWizard.IsEnabled = true;
            LoadHistoryButton.IsEnabled = true;
            CancelWork.IsEnabled = false;
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) { StatusText.Text = "Останавливаю выпуск"; _busy?.Cancel(); }

    private async void OnLoadHistory(object sender, RoutedEventArgs e) => await LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        await RunAsync("Читаю журнал объекта", async _ =>
        {
            var releases = await Task.Run(_service.History);
            _historyLoaded = true;
            History.ItemsSource = releases.Select(r => new HistoryRow(r,
                $"{r.StartedAt:g} · {Status(r.Status)} · актов {r.Acts.Count} · {r.GenerationId:N}")).ToArray();
            History.SelectedIndex = releases.Count == 0 ? -1 : 0;
            StatusText.Text = releases.Count == 0 ? "Журнал выпусков пуст" : $"Записей о выпусках: {releases.Count}";
        }, disableSteps: false);
    }

    private void OnHistorySelected(object sender, SelectionChangedEventArgs e) => ShowHistory.IsEnabled = History.SelectedItem is HistoryRow;

    private void OnShowHistory(object sender, RoutedEventArgs e)
    {
        if (History.SelectedItem is HistoryRow row) ShowResult(row.Result);
    }

    private async void OnVerifyOutput(object sender, RoutedEventArgs e)
    {
        if (_result is not { } result) return;
        await RunAsync("Проверяю контрольные суммы выпуска", async token =>
        {
            var issues = await Task.Run(() => _service.Verify(result.GenerationId, token), token);
            ResultDetails.Text = string.Join(Environment.NewLine, issues.Select(Describe));
            StatusText.Text = issues.Any(i => i.Level == BatchIssueLevel.Error) ? "Проверка обнаружила расхождения" : "Контрольные суммы совпали";
        });
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnOpenOutput(object sender, RoutedEventArgs e) => OpenResult(null);
    private void OnOpenAct(object sender, RoutedEventArgs e) => OpenResult((Results.SelectedItem as ResultRow)?.Result.Folder);
    private void OnOpenCombined(object sender, RoutedEventArgs e) => OpenResult(_result?.CombinedPdf?.Name);
    private void OnOpenPdf(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is ResultRow { Result: { Folder: { } folder, Pdf: { } pdf } }) OpenResult(Path.Combine(folder, pdf.Name));
    }

    private void OpenResult(string? relative)
    {
        if (_result?.Folder is not { } folder) return;
        try
        {
            string path = relative is null ? folder : StoragePath.Require(folder, relative);
            if (StoragePath.HasLink(path) || (!Directory.Exists(path) && !File.Exists(path))) throw new IOException("Результат недоступен по сохранённому пути");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { StatusText.Text = e.Message; }
    }

    private static string Describe(BatchIssue issue)
    {
        if (issue.Code == "input.version" && issue.Message.StartsWith("Закреплённый вход ", StringComparison.Ordinal))
            return "Используется закреплённый состав акта.";
        return (issue.Level switch
        {
            BatchIssueLevel.Error => "Ошибка · ", BatchIssueLevel.Warning => "Предупреждение · ", _ => "",
        }) + issue.Message;
    }

    private static string Status(BatchStatus status) => status switch
    {
        BatchStatus.Published => "Пакет выпущен", BatchStatus.WithDrafts => "Выпущен пакет с черновиками",
        BatchStatus.Partial => "Пакет выпущен частично", BatchStatus.Cancelled => "Пакет отменён",
        BatchStatus.Rejected => "Пакет остановлен до выпуска", BatchStatus.Interrupted => "Выпуск прерван", _ => "Пакет отсутствует",
    };

    private static string Status(BatchActStatus status) => status switch
    {
        BatchActStatus.Published => "Сформирован", BatchActStatus.Draft => "Черновик", BatchActStatus.Skipped => "Пропущен",
        BatchActStatus.Cancelled => "Отменён", BatchActStatus.EditableOnly => "Сохранены редактируемые файлы, PDF отсутствует", _ => "Ошибка",
    };

    private sealed record ReviewRow(BatchActPlan Plan, string Title, string State);
    private sealed record ResultRow(BatchActResult Result, string Title);
    private sealed record HistoryRow(BatchResult Result, string Title);
    private sealed record SectionChoice(KitSection Section)
    {
        public string Title => BatchPdfSections.Title(Section);
        public bool Included { get; set; } = true;
    }
    private sealed record AttachmentChoice(PdfAttachmentSelection Key, string Title, bool InitiallyIncluded)
    {
        public bool Included { get; set; } = InitiallyIncluded;
    }
}
