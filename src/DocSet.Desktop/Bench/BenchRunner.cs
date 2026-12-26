using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Application.Acts;
using DocSet.Application.Poc;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;

namespace DocSet.Desktop.Bench;

/// <summary>
/// Воспроизводимые замеры таблицы в реальном окне WPF. Каждая операция выполняется теми же методами,
/// что и из интерфейса, и измеряется до простоя диспетчера (DispatcherPriority.ApplicationIdle) —
/// то есть с разметкой и проходом отрисовки WPF. Результат — markdown-файл; приложение закрывается.
/// </summary>
internal sealed class BenchRunner
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] QuickSearchKeys =
    [
        ColumnKeys.Number, ColumnKeys.ActKind, ColumnKeys.WorkName, ColumnKeys.Location, ColumnKeys.Level,
        ColumnKeys.Unit, ColumnKeys.Status, ColumnKeys.DesignDoc, ColumnKeys.Note,
    ];

    private readonly MainWindow _window;
    private readonly ActsViewModel _vm;
    private readonly BenchOptions _options;
    private readonly DateTime _processStart;
    private readonly List<(string Section, string Name, string Value, string Note)> _results = [];
    private readonly List<string> _checks = [];
    private bool _started;

    public BenchRunner(MainWindow window, ActsViewModel vm, BenchOptions options, DateTime processStart)
    {
        _window = window;
        _vm = vm;
        _options = options;
        _processStart = processStart;
    }

    private ActsView View => _window.ActsView;

    private DataGrid Grid => View.ActsGrid;

    public async Task RunAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            await RunCoreAsync();
            Write(null);
            System.Windows.Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            Write(ex);
            System.Windows.Application.Current.Shutdown(1);
        }
    }

    public static void WriteCrash(BenchOptions options, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(options.OutputPath)!);
            File.AppendAllText(options.OutputPath, $"\n\n## АВАРИЙНОЕ ЗАВЕРШЕНИЕ\n\n```\n{ex}\n```\n", Encoding.UTF8);
        }
        catch
        {
            // некуда сообщить
        }
    }

    private async Task RunCoreAsync()
    {
        int n = _options.Rows;
        double startup = (DateTime.Now - _processStart).TotalMilliseconds;
        Add("Запуск", "Старт процесса → первый кадр окна (ContentRendered)", startup, "таблица пустая");
        await Idle();

        // ---- Загрузка ----
        var sw = Stopwatch.StartNew();
        var rows = TestDataGenerator.Generate(n);
        Add("Загрузка", $"Генерация {n:N0} строк в памяти", sw.Elapsed.TotalMilliseconds, "TestDataGenerator, без UI");
        double load = await Time(() => _vm.LoadRows(rows));
        Add("Загрузка", $"Привязка {n:N0} строк и первая отрисовка", load, "Editor.Load → Reset → разметка видимой части");
        Check(_vm.RowsView.Count == n, $"в представлении {n:N0} строк");

        // ---- Виртуализация ----
        int realizedRows = CountVisual<DataGridRow>(Grid);
        var firstRow = ExcelGridController.FindVisualChild<DataGridRow>(Grid);
        int realizedCells = firstRow is null ? 0 : CountVisual<DataGridCell>(firstRow);
        int visibleColumns = View.VisibleColumnsInDisplayOrder().Count;
        var presenter = ExcelGridController.FindVisualChild<DataGridRowsPresenter>(Grid);
        AddText("Виртуализация", "Создано контейнеров строк (DataGridRow)", realizedRows.ToString(Ru), $"из {n:N0} строк данных");
        AddText("Виртуализация", "Ячеек в первой видимой строке (DataGridCell)", realizedCells.ToString(Ru), $"из {visibleColumns} видимых колонок; окно {_options.WindowWidth}×{_options.WindowHeight}");
        AddText("Виртуализация", "Панель строк", presenter?.GetType().Name ?? "не найдена",
            $"IsVirtualizing={VirtualizingPanel.GetIsVirtualizing(Grid)}, Mode={VirtualizingPanel.GetVirtualizationMode(Grid)}, ScrollUnit={VirtualizingPanel.GetScrollUnit(Grid)}, CanContentScroll={ScrollViewer.GetCanContentScroll(Grid)}");
        Check(realizedRows < Math.Min(n, 200), "строки виртуализированы (контейнеров заметно меньше, чем строк)");

        // ---- Прокрутка ----
        var sv = ExcelGridController.FindVisualChild<ScrollViewer>(Grid) ?? throw new InvalidOperationException("ScrollViewer не найден");
        sv.ScrollToHome();
        await Idle();
        var pages = new List<double>();
        while (sv.VerticalOffset < sv.ScrollableHeight - 0.5 && pages.Count < 5000)
        {
            pages.Add(await Time(sv.PageDown));
        }

        AddStats("Прокрутка", $"PageDown от начала до конца ({pages.Count} стр.)", pages);
        int realizedAfterScroll = CountVisual<DataGridRow>(Grid);
        AddText("Прокрутка", "Контейнеров строк после прокрутки", realizedAfterScroll.ToString(Ru), "переиспользование (Recycling)");
        Add("Прокрутка", "Переход в начало (Ctrl+Home по смыслу)", await Time(sv.ScrollToHome), string.Empty);
        Add("Прокрутка", "Переход в конец (Ctrl+End по смыслу)", await Time(sv.ScrollToEnd), string.Empty);
        sv.ScrollToHome();
        await Idle();
        var lines = new List<double>();
        for (int i = 0; i < 100; i++)
        {
            lines.Add(await Time(sv.LineDown));
        }

        AddStats("Прокрутка", "LineDown ×100 (по одной строке)", lines);
        var horizontal = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            horizontal.Add(await Time(sv.LineRight));
        }

        AddStats("Прокрутка", "LineRight ×20 (горизонтально)", horizontal);
        sv.ScrollToHome();
        sv.ScrollToLeftEnd();
        await Idle();

        // ---- Сортировка ----
        foreach (var key in new[] { ColumnKeys.WorkName, ColumnKeys.Volume, ColumnKeys.StartDate })
        {
            foreach (bool desc in new[] { false, true })
            {
                var times = new List<double>();
                for (int rep = 0; rep < 3; rep++)
                {
                    times.Add(await Time(() => _vm.SetSort([new ColumnSort(key, desc)])));
                }

                AddStats("Сортировка", $"{ActColumns.Get(key).Header} {(desc ? "по убыванию" : "по возрастанию")} (3 повтора)", times);
                Check(IsSorted(key, desc), $"порядок «{ActColumns.Get(key).Header}» {(desc ? "↓" : "↑")} верный, пустые в конце");
            }
        }

        Add("Сортировка", "Два уровня: Статус ↑, Дата начала ↓", await Time(() => _vm.SetSort([new ColumnSort(ColumnKeys.Status, false), new ColumnSort(ColumnKeys.StartDate, true)])), string.Empty);
        Check(IsSortedTwoLevel(), "двухуровневая сортировка верна");
        Add("Сортировка", "Снятие сортировки", await Time(() => _vm.SetSort([])), string.Empty);

        // ---- Фильтры ----
        var f = _vm.Filters;
        await FilterCase("Текст «содержит»: Наименование ∋ «бетон»", () => ((TextFilter)f.ByColumn[ColumnKeys.WorkName]).Text = "бетон",
            r => r.WorkName.Contains("бетон", StringComparison.OrdinalIgnoreCase));
        await FilterCase("Точное значение: Ед. изм. = «м3»", () =>
        {
            var tf = (TextFilter)f.ByColumn[ColumnKeys.Unit];
            tf.Exact = true;
            tf.Text = "м3";
        }, r => r.Unit == "м3");
        await FilterCase("Список: Статус = «Подписан»", () => ((ChoiceFilter)f.ByColumn[ColumnKeys.Status]).Only("Подписан"),
            r => r.Status == "Подписан");
        await FilterCase("Число: 100 ≤ Объём ≤ 500", () =>
        {
            var nf = (NumberFilter)f.ByColumn[ColumnKeys.Volume];
            nf.MinText = "100";
            nf.MaxText = "500";
        }, r => r.Volume is >= 100m and <= 500m);
        await FilterCase("Дата: 01.03.2026 ≤ Дата начала ≤ 31.05.2026", () =>
        {
            var df = (DateFilter)f.ByColumn[ColumnKeys.StartDate];
            df.FromText = "01.03.2026";
            df.ToText = "31.05.2026";
        }, r => r.StartDate is { } d && d >= new DateTime(2026, 3, 1) && d <= new DateTime(2026, 5, 31));
        await FilterCase("Флажок: только отмеченные", () => ((BoolFilter)f.ByColumn[ColumnKeys.IsSelected]).ModeIndex = 1,
            r => r.IsSelected);
        await FilterCase("Быстрый поиск «секция 2»", () => f.QuickSearch = "секция 2",
            r => QuickSearchKeys.Any(k => r.GetCellText(k).Contains("секция 2", StringComparison.OrdinalIgnoreCase)));
        await FilterCase("Комбинация: Статус = «Готов» + Объём ≥ 10 + сортировка по дате", () =>
        {
            ((ChoiceFilter)f.ByColumn[ColumnKeys.Status]).Only("Готов");
            ((NumberFilter)f.ByColumn[ColumnKeys.Volume]).MinText = "10";
            _vm.SetSort([new ColumnSort(ColumnKeys.StartDate, false)]);
        }, r => r.Status == "Готов" && r.Volume >= 10);
        _vm.SetSort([]);
        await Idle();

        if (_options.MeasureOnly)
        {
            AddText("Режим", "Проверки системного буфера обмена", "Пропущены", "Выбран --measure-table");
            return;
        }

        // ---- Вставка ----
        int anchorColumn = View.VisibleColumnsInDisplayOrder().ToList().FindIndex(c => c.SortMemberPath == ColumnKeys.WorkName);
        await PasteCase("Вставка 100×8 в существующие строки", BuildTsv(100, withErrors: false), 10, anchorColumn, expectedAdded: 0, n);
        await PasteCase("Вставка 1 000×8 (500 существующих + 500 новых строк)", BuildTsv(1000, withErrors: false), n - 500, anchorColumn, expectedAdded: 500, n);
        await PasteCase("Вставка 100×8 с ошибками в каждой 10-й строке", BuildTsv(100, withErrors: true), 0, anchorColumn, expectedAdded: 0, n);

        // 1 ячейка → 1 000 выделенных ячеек
        int statusColumn = View.VisibleColumnsInDisplayOrder().ToList().FindIndex(c => c.SortMemberPath == ColumnKeys.Status);
        int fillRows = Math.Min(1000, n);
        Add("Выделение", $"Программное выделение {fillRows:N0} ячеек (по одной)", await Time(() => View.SelectRect(0, fillRows - 1, statusColumn, statusColumn)), "SelectedCells.Add в цикле");
        ClipboardAccess.SetText("Отменён\r\n");
        Add("Вставка", $"1 ячейка → {fillRows:N0} выделенных ячеек", await Time(_vm.Paste), Describe(_vm.LastPasteResult));
        Check(_vm.LastPasteResult is { IsFill: true } r1 && r1.CellsWritten == fillRows, "заполнение выделения одной ячейкой");
        Add("Вставка", "Отмена заполнения", await Time(_vm.Undo), string.Empty);

        // ---- Копирование ----
        Add("Выделение", $"Выделить всё (Ctrl+A): {n:N0}×{visibleColumns}", await Time(Grid.SelectAllCells), string.Empty);
        Add("Копирование", $"Копирование всех {n:N0}×{visibleColumns} в буфер", await Time(_vm.Copy), string.Empty);
        string? copied = ClipboardAccess.GetText();
        var parsed = TsvParser.Parse(copied);
        AddText("Копирование", "Размер TSV в буфере", $"{copied?.Length ?? 0:N0} симв.", $"строк {parsed.Count:N0}, колонок {TsvParser.Width(parsed)}");
        Check(parsed.Count == n && TsvParser.Width(parsed) == visibleColumns && parsed.All(p => p.Length == visibleColumns),
            "копия прямоугольная: строк и колонок столько же, сколько выделено");

        View.SelectRect(0, Math.Min(1000, n) - 1, 0, visibleColumns - 1);
        await Idle();
        Add("Копирование", $"Копирование {Math.Min(1000, n):N0}×{visibleColumns}", await Time(_vm.Copy), "выделение задано заранее");

        // ---- Массовая смена статуса ----
        Grid.SelectAllCells();
        await Idle();
        Add("Массовые изменения", $"Статус «Подписан» для всех {n:N0} строк", await Time(() => _vm.ApplyStatus("Подписан")), string.Empty);
        Check(_vm.Editor.Rows.All(r => r.Status == "Подписан"), "статус установлен всем строкам");
        Add("Массовые изменения", "Отмена массовой смены статуса", await Time(_vm.Undo), string.Empty);
        Check(_vm.Editor.Rows.Any(r => r.Status != "Подписан"), "отмена вернула прежние статусы");
        Add("Массовые изменения", $"Delete: очистка «Примечание» у {n:N0} строк", await Time(() =>
        {
            int noteColumn = View.VisibleColumnsInDisplayOrder().ToList().FindIndex(c => c.SortMemberPath == ColumnKeys.Note);
            Grid.UnselectAllCells();
            Grid.SelectedCells.Clear();
            View.SelectRect(0, n - 1, noteColumn, noteColumn);
        }), "только выделение ячеек колонки");
        Add("Массовые изменения", "  …сама очистка", await Time(_vm.ClearSelectedCells), string.Empty);
        Add("Массовые изменения", "  …отмена очистки", await Time(_vm.Undo), string.Empty);

        // ---- Строки: удаление, дублирование ----
        var firstIdsBefore = _vm.Editor.Rows.Take(600).Select(r => r.Id).ToArray();
        Add("Строки", "Выделить 500 строк по заголовкам", await Time(() => View.SelectRows(0, 500)), "SelectedItems.Add в цикле");
        Add("Строки", "Удаление 500 строк", await Time(_vm.DeleteSelectedRows), string.Empty);
        Check(_vm.Editor.Rows.Count == n - 500, "удалено 500 строк");
        Add("Строки", "Отмена удаления 500 строк", await Time(_vm.Undo), string.Empty);
        Check(_vm.Editor.Rows.Take(600).Select(r => r.Id).SequenceEqual(firstIdsBefore), "отмена восстановила строки на прежних местах");
        Add("Строки", "Повтор удаления (Ctrl+Y)", await Time(_vm.Redo), string.Empty);
        Add("Строки", "Снова отмена", await Time(_vm.Undo), string.Empty);
        View.SelectRows(0, 100);
        await Idle();
        Add("Строки", "Дублирование 100 строк", await Time(_vm.DuplicateSelectedRows), string.Empty);
        Check(_vm.Editor.Rows.Count == n + 100, "добавлено 100 копий");
        Add("Строки", "Отмена дублирования", await Time(_vm.Undo), string.Empty);
        Check(_vm.Editor.Rows.Count == n, "копии убраны");

        // ---- Память ----
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var process = Process.GetCurrentProcess();
        process.Refresh();
        AddText("Память", "Управляемая куча после сборки", $"{GC.GetTotalMemory(true) / 1024.0 / 1024.0:0.0} МБ", string.Empty);
        AddText("Память", "Рабочий набор процесса", $"{process.WorkingSet64 / 1024.0 / 1024.0:0.0} МБ", string.Empty);
        AddText("Память", "Частная память процесса", $"{process.PrivateMemorySize64 / 1024.0 / 1024.0:0.0} МБ", string.Empty);
    }

    private async Task FilterCase(string name, Action configure, Func<ActRow, bool> expected)
    {
        _vm.Filters.ClearAll();
        await Time(_vm.ApplyFilterNow);
        configure();
        double t = await Time(_vm.ApplyFilterNow);
        int visible = _vm.RowsView.Count;
        int expectedCount = _vm.Editor.Rows.Count(expected);
        Add("Фильтр", name, t, $"показано {visible:N0}");
        Check(visible == expectedCount, $"фильтр «{name}»: {visible:N0} = ожидаемым {expectedCount:N0}");
        double clear = await Time(() =>
        {
            _vm.Filters.ClearAll();
            _vm.ApplyFilterNow();
        });
        Add("Фильтр", "  …снятие фильтра", clear, string.Empty);
    }

    private async Task PasteCase(string name, string tsv, int anchorRow, int anchorColumn, int expectedAdded, int n)
    {
        ClipboardAccess.SetText(tsv);
        View.SelectRect(anchorRow, anchorRow, anchorColumn, anchorColumn);
        await Idle();
        var before = _vm.Editor.Rows.Count;
        double t = await Time(_vm.Paste);
        var result = _vm.LastPasteResult;
        Add("Вставка", name, t, Describe(result));
        Check(result is not null && result.RowsAdded == expectedAdded && _vm.Editor.Rows.Count == before + expectedAdded,
            $"{name}: добавлено строк {result?.RowsAdded} (ожидалось {expectedAdded})");
        var firstLine = TsvParser.Parse(tsv)[0];
        var target = (ActRow)_vm.RowsView.GetItemAt(anchorRow);
        Check(target.WorkName == firstLine[0], $"{name}: первая ячейка записана в якорную строку");
        Add("Вставка", "  …отмена (Ctrl+Z)", await Time(_vm.Undo), string.Empty);
        Check(_vm.Editor.Rows.Count == n, $"{name}: после отмены строк снова {n:N0}");
        Add("Вставка", "  …повтор (Ctrl+Y)", await Time(_vm.Redo), string.Empty);
        Add("Вставка", "  …снова отмена", await Time(_vm.Undo), string.Empty);
    }

    /// <summary>Тестовый TSV из 8 колонок: Наименование, Помещение, Отметка, Ед., Объём, Начало, Окончание, Статус.</summary>
    private static string BuildTsv(int rows, bool withErrors)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < rows; i++)
        {
            bool bad = withErrors && i % 10 == 9;
            var start = new DateTime(2026, 4, 1).AddDays(i % 60);
            sb.Append(CultureInfo.InvariantCulture, $"Вставленная работа {i + 1}\t");
            sb.Append(CultureInfo.InvariantCulture, $"Секция 9, оси {i % 12 + 1}-{i % 12 + 2}\t");
            sb.Append(CultureInfo.InvariantCulture, $"{i % 15 + 1} этаж\t");
            sb.Append("м2\t");
            sb.Append(bad ? "много" : (i * 1.25m + 0.5m).ToString("0.##", Ru)).Append('\t');
            sb.Append(bad ? "32.13.2026" : start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append('\t');
            sb.Append(start.AddDays(5).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append('\t');
            sb.Append(bad ? "Утверждён" : "Готов").Append("\r\n");
        }

        return sb.ToString();
    }

    private bool IsSorted(string key, bool descending)
    {
        var comparer = new ActRowComparer([new ColumnSort(key, descending)]);
        for (int i = 1; i < _vm.RowsView.Count; i++)
        {
            if (comparer.Compare((ActRow)_vm.RowsView.GetItemAt(i - 1), (ActRow)_vm.RowsView.GetItemAt(i)) > 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool IsSortedTwoLevel()
    {
        var comparer = new ActRowComparer([new ColumnSort(ColumnKeys.Status, false), new ColumnSort(ColumnKeys.StartDate, true)]);
        for (int i = 1; i < _vm.RowsView.Count; i++)
        {
            if (comparer.Compare((ActRow)_vm.RowsView.GetItemAt(i - 1), (ActRow)_vm.RowsView.GetItemAt(i)) > 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string Describe(PasteResult? r) => r is null
        ? "нет результата"
        : $"записано {r.CellsWritten:N0}, новых строк {r.RowsAdded:N0}, с ошибкой {r.Invalid:N0}, не принято {r.Rejected:N0}";

    private static async Task<double> Time(Action action)
    {
        await Idle();
        var sw = Stopwatch.StartNew();
        action();
        await Idle();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static int CountVisual<T>(DependencyObject root)
        where T : DependencyObject
        => ExcelGridController.FindVisualChildren<T>(root).Count();

    private void Add(string section, string name, double ms, string note)
        => _results.Add((section, name, ms.ToString("0.0", Ru), note));

    private void AddText(string section, string name, string value, string note)
        => _results.Add((section, name, value, note));

    private void AddStats(string section, string name, List<double> values)
    {
        if (values.Count == 0)
        {
            AddText(section, name, "—", "нет замеров");
            return;
        }

        var sorted = values.OrderBy(v => v).ToArray();
        double p95 = sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1)];
        AddText(section, name,
            sorted[sorted.Length / 2].ToString("0.0", Ru),
            string.Create(Ru, $"медиана; мин {sorted[0]:0.0}, p95 {p95:0.0}, макс {sorted[^1]:0.0}, сумма {values.Sum():0}"));
    }

    private void Check(bool ok, string description) => _checks.Add($"- {(ok ? "OK  " : "FAIL")} — {description}");

    private void Write(Exception? error)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Замеры таблицы «Акты»: {_options.Rows:N0} строк");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Дата: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- ОС: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- .NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Логических процессоров: {Environment.ProcessorCount}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Окно: {_window.ActualWidth:0}×{_window.ActualHeight:0} DIP; экран {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0} DIP");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Сборка: {(IsDebugBuild() ? "Debug" : "Release")}");
        sb.AppendLine("- Время — от вызова операции до простоя диспетчера WPF (ApplicationIdle): логика + разметка + проход отрисовки.");
        sb.AppendLine("- Первые вызовы включают JIT; для сортировки показаны 3 повтора.");
        sb.AppendLine();
        sb.AppendLine("| Раздел | Операция | Значение, мс | Примечание |");
        sb.AppendLine("|---|---|---:|---|");
        foreach (var (section, name, value, note) in _results)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {section} | {name} | {value} | {note} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Проверки корректности");
        sb.AppendLine();
        foreach (var check in _checks)
        {
            sb.AppendLine(check);
        }

        if (error is not null)
        {
            sb.AppendLine();
            sb.AppendLine("## ОШИБКА");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(error.ToString());
            sb.AppendLine("```");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_options.OutputPath)!);
        File.WriteAllText(_options.OutputPath, sb.ToString(), new UTF8Encoding(true));
    }

    private static bool IsDebugBuild()
    {
#if DEBUG
        return true;
#else
        return false;
#endif
    }
}
