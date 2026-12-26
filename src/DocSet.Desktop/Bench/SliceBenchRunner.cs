using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Diagnostics;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop.Bench;

/// <summary>
/// Параметры сценария vertical slice: DocSet.Desktop.exe --slice-bench --phase edit|verify --workspace папка --out отчёт.md [--act 43] [--runs 5].
/// edit — открыть объект, открыть АОСР, изменить и сохранить, выйти. verify — после перезапуска процесса проверить,
/// что изменения сохранились, сформировать DOCX и сравнить с эталоном legacy.
/// </summary>
internal sealed record SliceBenchOptions(string Phase, string Workspace, string OutputPath, int ActLegacyId, int Runs)
{
    public static SliceBenchOptions? Parse(IReadOnlyList<string> args)
    {
        if (!args.Contains("--slice-bench", StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        string phase = "verify";
        string? workspace = null;
        string? output = null;
        int act = 43;
        int runs = 5;
        for (int i = 0; i < args.Count - 1; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--phase":
                    phase = args[i + 1].ToLowerInvariant();
                    break;
                case "--workspace":
                    workspace = args[i + 1];
                    break;
                case "--out":
                    output = args[i + 1];
                    break;
                case "--act":
                    act = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--runs":
                    runs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
            }
        }

        workspace ??= Path.Combine(Path.GetTempPath(), "docset-slice-bench");
        output ??= Path.Combine(workspace, $"slice-{phase}.md");
        return new SliceBenchOptions(phase, Path.GetFullPath(workspace), Path.GetFullPath(output), act, runs);
    }
}

/// <summary>
/// Сценарий vertical slice в реальном окне теми же методами, что вызывает интерфейс. Время — до простоя диспетчера
/// WPF (ApplicationIdle), то есть с разметкой и отрисовкой. Отчёт — markdown без персональных данных; процесс завершается
/// с кодом 0 (все проверки прошли) или 1.
/// </summary>
internal sealed partial class SliceBenchRunner(MainWindow window, ShellViewModel shell, SliceBenchOptions options, DateTime processStart)
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private const string MarkerPrefix = "e2e-проверка ";

    private readonly List<(string Name, string Value, string Note)> _rows = [];
    private readonly List<(string Check, bool Ok, string Note)> _checks = [];
    private bool _started;

    private ActsViewModel Acts => shell.Acts;

    public async Task RunAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            Add("Запуск процесса → первый кадр окна", (DateTime.Now - processStart).TotalMilliseconds, string.Empty);
            if (options.Phase == "edit")
            {
                await EditPhaseAsync();
            }
            else if (options.Phase == "1d-edit")
            {
                await Phase1DEditAsync();
            }
            else if (options.Phase == "1d-verify")
            {
                await Phase1DVerifyAsync();
            }
            else if (options.Phase == "1d-smoke")
            {
                await SmokeEditAsync();
            }
            else if (options.Phase == "1d-smoke-verify")
            {
                await SmokeVerifyAsync();
            }
            else if (options.Phase == "1d-pass2")
            {
                await Pass2EditAsync();
            }
            else if (options.Phase == "1d-pass2-verify")
            {
                await Pass2VerifyAsync();
            }
            else if (options.Phase == "ui-review")
            {
                await ReviewUiAsync();
            }
            else if (options.Phase == "foundation-g")
            {
                await MeasureWorkspaceAsync();
            }
            else
            {
                await VerifyPhaseAsync();
            }

            Write(null);
            System.Windows.Application.Current.Shutdown(_checks.All(c => c.Ok) ? 0 : 1);
        }
        catch (Exception ex)
        {
            Write(ex);
            System.Windows.Application.Current.Shutdown(1);
        }
    }

    public static void WriteCrash(SliceBenchOptions options, Exception ex)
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

    private void SeedGolden()
    {
        var workspace = new FileSystemObjectWorkspace(options.Workspace);
        var (location, _) = GoldenCaseSeeder.Seed(workspace, GoldenCaseFiles.Locate());
        shell.RefreshObjects();
        shell.OpenObjectCommand.Execute(location);
    }

    private void OpenLastObject()
    {
        if (shell.Recent.FirstOrDefault() is { } recent)
            shell.OpenRecentCommand.Execute(recent);
        else if (shell.Objects.FirstOrDefault() is { } location)
            shell.OpenObjectCommand.Execute(location);
    }

    private async Task MeasureWorkspaceAsync()
    {
        var fixture = shell.Objects.Single();
        if (!int.TryParse(Directory.GetParent(options.Workspace)?.Name, CultureInfo.InvariantCulture, out int rows) ||
            rows is not (100 or 1000 or 10000))
            throw new InvalidOperationException("Папка тестовой области должна находиться внутри каталога 100, 1000 или 10000.");
        Add("Открытие объекта и привязка таблицы актов", await Time(() => shell.OpenObjectCommand.Execute(fixture)),
            $"ожидается {rows:N0} актов, SQLite и разметка WPF");
        Check("Таблица открытого объекта", Acts.TotalCount == rows && window.ActsView.ActsGrid.IsVisible,
            $"актов: {Acts.TotalCount:N0}");
        Add("Переход из актов в материалы", await Time(() => shell.ShowSectionCommand.Execute(ShellSection.Materials)),
            "до простоя Dispatcher");
        int materials = shell.Materials.ObjectMaterials?.RowsView.Count ?? 0;
        Check("Таблица материалов объекта", shell.Section == ShellSection.Materials && materials == rows / 10,
            $"материалов: {materials:N0}");
        Add("Переход из материалов в акты", await Time(() => shell.ShowSectionCommand.Execute(ShellSection.Acts)),
            "до простоя Dispatcher");
        Check("Таблица актов снова видима", window.ActsView.ActsGrid.IsVisible, $"актов: {Acts.TotalCount:N0}");
        Add("Закрытие объекта", await Time(() => shell.CloseObjectCommand.Execute(null)), "до простоя Dispatcher");
        Check("Сессия закрыта", Acts.Session is null, "");
    }

    /// <summary>Свежий тестовый объект из Golden Case, правка АОСР, сохранение. Выход — процесс завершается (перезапуск — следующей фазой).</summary>
    private async Task EditPhaseAsync()
    {
        Add("Создание тестового объекта (seed case-001 → SQLite)", await Time(SeedGolden), "импорт книги, копия шаблона, запись БД");
        Check("Тестовый объект открыт из SQLite", Acts.Session is not null && Acts.TotalCount > 0, $"актов: {Acts.TotalCount}");

        var row = FindRow();
        Add("Открытие АОСР в редакторе", await Time(() => Select(row)), $"акт id {options.ActLegacyId}");
        Check("Редактор открыт на выбранном акте", ReferenceEquals(Acts.ActEditor?.Row, row), Acts.ActEditor?.Title ?? string.Empty);

        string marker = MarkerPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        row.Note = marker;
        row.Status = "Готов";
        var editor = Acts.ActEditor!;
        var first = editor.Materials.FirstOrDefault()?.Documents.LastOrDefault();
        if (first is not null)
        {
            first.IsIncluded = false; // исключить документ материала из акта…
            first.IsIncluded = true;  // …и вернуть: связь «акт → документ» прошла через редактор
        }

        Check("Правка помечена как несохранённая", Acts.HasUnsavedChanges, $"изменено актов: {Acts.DirtyCount}");
        Add("Сохранение", await Time(() => Acts.Save()), "одна транзакция SQLite");
        Check("После сохранения несохранённого нет", !Acts.HasUnsavedChanges, string.Empty);
        File.WriteAllText(MarkerPath, marker, Encoding.UTF8);
        AddText("Метка для проверки после перезапуска", "записана", "Примечание акта (в документ не попадает)");

        await EditSchemesAsync();
    }

    /// <summary>
    /// Раздел «Схемы»: новая схема в библиотеке, связь с двумя не эталонными актами через редактор АОСР, общее сохранение.
    /// Эталонные акты (35, 36, 43, 45) не трогаются — Golden regression после перезапуска должен остаться без отличий.
    /// </summary>
    private async Task EditSchemesAsync()
    {
        Add("Переход в раздел «Схемы»", await Time(() => shell.Section = ShellSection.Schemes), string.Empty);
        var schemes = shell.Schemes;
        Check("Раздел «Схемы» показывает библиотеку объекта", schemes.Library is not null && schemes.TotalCount > 0, $"схем: {schemes.TotalCount}");

        string number = "E2E-" + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
        var before = schemes.Editor.Rows.ToHashSet();
        Add("Добавление схемы (кнопка «Схема»)", await Time(schemes.AddRow), "id — следующий свободный");
        var scheme = schemes.Editor.Rows.Single(r => !before.Contains(r));
        scheme.Number = number;
        scheme.Title = "Схема сценария e2e";
        scheme.DateText = DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        scheme.SheetsText = "1";
        Check("Новая схема: id = max + 1, без ошибок", scheme.LegacyId == schemes.Editor.Rows.Max(r => r.LegacyId) && !scheme.HasErrors, $"id {scheme.LegacyId}");
        SaveWindowPng(Path.Combine(ScreensFolder, "20-раздел-схемы-новая.png"));

        Add("Возврат в раздел «Акты»", await Time(() => shell.Section = ShellSection.Acts), "обновление выбора схем в редакторе");
        var targets = NonGoldenRows().Take(2).ToList();
        foreach (var target in targets)
        {
            Select(target);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = Acts.ActEditor!;
            editor.SchemePicker.SearchText = number;
            editor.SchemePicker.Selected = editor.SchemePicker.Results.FirstOrDefault();
            editor.AddSchemeCommand.Execute(null);
        }

        Check("Схема связана с двумя актами через редактор АОСР",
            targets.Count == 2 && targets.All(r => r.Act.SupportingDocumentIds.Contains(scheme.DocumentId)),
            string.Join("; ", targets.Select(r => r.FinalNumber)));
        Add("Сохранение (схемы + акты)", await Time(() => schemes.Save()), "одна транзакция: библиотека, затем акты");
        Check("После сохранения несохранённого нет", !Acts.HasUnsavedChanges && !schemes.HasUnsavedChanges, Acts.StatusMessage);
        File.WriteAllText(SchemeMarkerPath, number, Encoding.UTF8);
    }

    /// <summary>После перезапуска: схема на месте, связи на месте; снятие связи из акта не удаляет схему.</summary>
    private async Task VerifySchemesAsync()
    {
        string number = File.Exists(SchemeMarkerPath) ? File.ReadAllText(SchemeMarkerPath, Encoding.UTF8) : string.Empty;
        var library = Acts.Library!;
        var scheme = library.Rows.FirstOrDefault(r => r.Number == number);
        Check("Схема из прошлого запуска сохранилась", number.Length > 0 && scheme is not null,
            number.Length == 0 ? "нет метки — сначала фаза edit" : $"id {scheme?.LegacyId}, «{scheme?.InAct}»");
        if (scheme is null)
        {
            return;
        }

        Check("Связи «схема ↔ акт» сохранились (одна схема — два акта)", library.LinkCount(scheme.DocumentId) == 2, library.LinkedActs(scheme.DocumentId));
        Add("Переход в раздел «Схемы»", await Time(() => shell.Section = ShellSection.Schemes), string.Empty);
        SaveWindowPng(Path.Combine(ScreensFolder, "21-раздел-схемы-после-перезапуска.png"));

        Add("Возврат в раздел «Акты»", await Time(() => shell.Section = ShellSection.Acts), string.Empty);
        var linked = Acts.Editor.Rows.Where(r => r.Act.SupportingDocumentIds.Contains(scheme.DocumentId)).ToList();
        Select(linked[0]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var editor = Acts.ActEditor!;
        Check("Вкладка «Схемы» редактора показывает связанную схему", editor.Schemes.Any(s => s.Id == scheme.DocumentId),
            $"схем в акте: {editor.Schemes.Count}");
        await CaptureTabAsync("Схемы", "22-редактор-вкладка-схемы.png");

        Select(linked[1]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        editor = Acts.ActEditor!;
        editor.RemoveSupportingCommand.Execute(editor.Schemes.Single(s => s.Id == scheme.DocumentId));
        Add("Снятие связи и сохранение", await Time(() => Acts.Save()), linked[1].FinalNumber);
        var stored = Acts.Session!.Repository.LoadCatalog();
        var storedActs = Acts.Session.Repository.LoadActs();
        Check("Связь снята — схема осталась в библиотеке и в другом акте",
            stored.SupportingDocument(scheme.DocumentId) is not null
            && !storedActs.Single(a => a.Id == linked[1].ActId).SupportingDocumentIds.Contains(scheme.DocumentId)
            && storedActs.Single(a => a.Id == linked[0].ActId).SupportingDocumentIds.Contains(scheme.DocumentId),
            "прочитано заново из БД");
        await CaptureTabAsync("Схемы", "23-редактор-связь-снята.png");
    }

    private IEnumerable<ActRow> NonGoldenRows()
        => Acts.Editor.Rows.Where(r => r.Act.ActType == Domain.Acts.ActTypes.Aosr && r.Act.LegacyId is not (35 or 36 or 43 or 45));

    private async Task CaptureTabAsync(string header, string file)
    {
        var tabs = Views.ExcelGridController.FindVisualChildren<System.Windows.Controls.TabControl>(window.ActsView).FirstOrDefault();
        var tab = tabs?.Items.OfType<System.Windows.Controls.TabItem>().FirstOrDefault(t => (t.Header as string) == header);
        if (tabs is null || tab is null)
        {
            return;
        }

        tabs.SelectedItem = tab;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        SaveWindowPng(Path.Combine(ScreensFolder, file));
        tabs.SelectedIndex = 0;
    }

    /// <summary>После перезапуска: объект из БД, правка на месте, DOCX, сравнение с эталоном legacy, повторы.</summary>
    private async Task VerifyPhaseAsync()
    {
        string expectedMarker = File.Exists(MarkerPath) ? File.ReadAllText(MarkerPath, Encoding.UTF8) : string.Empty;
        Add("Открытие объекта (БД, справочники, акты) + список актов", await Time(OpenLastObject), string.Empty);
        Check("Объект открыт из SQLite после перезапуска", Acts.Session is not null && Acts.TotalCount > 0, $"актов: {Acts.TotalCount}");

        var row = FindRow();
        Check("Правка из прошлого запуска сохранилась", expectedMarker.Length > 0 && row.Note == expectedMarker && row.Status == "Готов",
            expectedMarker.Length == 0 ? "нет метки — сначала фаза edit" : $"примечание «{row.Note}», статус «{row.Status}», ожидалось «{expectedMarker}»");

        Add("Открытие АОСР в редакторе", await Time(() => Select(row)), $"акт id {options.ActLegacyId}");
        var editor = Acts.ActEditor!;
        Check("Подписанты, РД, материалы, НТД загружены", editor.Signatories.Count(s => s.Selected.Value is not null) > 0 && editor.DesignDocuments.Count > 0
            && editor.Materials.Count > 0 && editor.NormativeRefs.Count > 0,
            $"подписантов {editor.Signatories.Count(s => s.Selected.Value is not null)}, РД {editor.DesignDocuments.Count}, материалов {editor.Materials.Count}, НТД {editor.NormativeRefs.Count}, приложений {editor.Attachments.Count}");

        var timings = new List<double>();
        for (int i = 0; i < Math.Max(1, options.Runs); i++)
        {
            timings.Add(await Time(() => Acts.GenerateCurrent()));
        }

        Add("Формирование DOCX (первое, с JIT)", timings[0], "кнопка «Сформировать DOCX»: снимок из БД → шаблон → DOCX → запись GeneratedArtifact");
        if (timings.Count > 1)
        {
            var rest = timings.Skip(1).OrderBy(x => x).ToList();
            AddText("Формирование DOCX (повторы)", $"{rest[rest.Count / 2].ToString("0.0", Ru)} медиана; {rest.Max().ToString("0.0", Ru)} макс",
                $"{rest.Count} повторов; последний: данные из БД {Acts.LastGeneration?.LoadMs:0.0} мс, проверка шаблона + DOCX + запись {Acts.LastGeneration?.RenderMs:0.0} мс");
        }

        string? generated = Acts.LastGeneration?.FullPath;
        Check("DOCX сформирован без Word", generated is not null && File.Exists(generated) && Process.GetProcessesByName("WINWORD").Length == 0,
            generated is null ? Acts.StatusMessage : Path.GetFileName(generated));

        if (generated is not null)
        {
            var files = GoldenCaseFiles.Locate();
            var expected = DocxSnapshot.Load(files.ExpectedDocx(row.FinalNumber));
            var actual = DocxSnapshot.Load(generated);
            int c = DocxComparer.CompareContent(expected, actual).Count;
            int s = DocxComparer.CompareStructure(expected, actual).Count;
            int x = DocxComparer.CompareNormalizedXml(expected, actual).Count;
            Check("Golden regression: текст, структура, XML = эталон legacy", c + s + x == 0, $"отличий: текст {c}, структура {s}, XML {x}");
            var artifacts = Acts.Session!.Repository.LoadGeneratedArtifacts(row.ActId);
            Check("GeneratedArtifact записан на каждую генерацию, входной хэш стабилен",
                artifacts.Count >= timings.Count && artifacts.TakeLast(timings.Count).Select(a => a.InputHash).Distinct().Count() == 1,
                $"записей {artifacts.Count}");
            Check("Состояние «данные не менялись» после формирования", Acts.IsGeneratedCurrent, Acts.GeneratedInfo);
        }

        await CaptureEditorTabsAsync();
        await VerifySchemesAsync();

        // Правка и сохранение после перезапуска: замер «сохранение» на тёплом приложении.
        row.Note = expectedMarker + " ✓";
        Add("Сохранение (повторное, тёплое)", await Time(() => Acts.Save()), "одна транзакция SQLite");
        Check("Сохранение после перезапуска", !Acts.HasUnsavedChanges, string.Empty);
        Add("Открытие другого акта (выбор строки в таблице)", await Time(() => Select(Acts.Editor.Rows.First(r => !ReferenceEquals(r, row)))), "включая прокрутку и фокус ячейки");
        Add("Возврат к акту (выбор строки в таблице)", await Time(() => Select(row)), "включая прокрутку и фокус ячейки");

        // Только редактор: то, что происходит при щелчке по видимой строке (без программной прокрутки таблицы).
        var other = Acts.Editor.Rows.First(r => !ReferenceEquals(r, row) && r.Act.Materials.Count > 0);
        var opens = new List<double>();
        for (int i = 0; i < 6; i++)
        {
            var target = i % 2 == 0 ? other : row;
            opens.Add(await Time(() => Acts.OnCurrentRowChanged(target)));
        }

        var warm = opens.Skip(1).OrderBy(x => x).ToList();
        AddText("Открытие АОСР в редакторе (только редактор, тёплое)", $"{warm[warm.Count / 2].ToString("0.0", Ru)} медиана; {warm.Max().ToString("0.0", Ru)} макс",
            $"{warm.Count} переключений между двумя актами; {Acts.LastOperation}");
    }

    private string MarkerPath => Path.Combine(options.Workspace, "slice-marker.txt");

    private string SchemeMarkerPath => Path.Combine(options.Workspace, "slice-scheme-marker.txt");

    private string ScreensFolder
    {
        get
        {
            string folder = Path.Combine(Path.GetDirectoryName(options.OutputPath)!, "screens");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>Снимки окна на каждой вкладке редактора (PNG рядом с отчётом) — для визуальной проверки экрана.</summary>
    private async Task CaptureEditorTabsAsync()
    {
        var tabs = Views.ExcelGridController.FindVisualChildren<System.Windows.Controls.TabControl>(window).FirstOrDefault();
        if (tabs is null)
        {
            return;
        }

        string folder = Path.Combine(Path.GetDirectoryName(options.OutputPath)!, "screens");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < tabs.Items.Count; i++)
        {
            tabs.SelectedIndex = i;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            string header = ((System.Windows.Controls.TabItem)tabs.Items[i]).Header?.ToString() ?? i.ToString(CultureInfo.InvariantCulture);
            SaveWindowPng(Path.Combine(folder, $"{i + 1:00}-{header}.png"));
        }

        tabs.SelectedIndex = 0;
        AddText("Снимки окна по вкладкам редактора", tabs.Items.Count.ToString(CultureInfo.InvariantCulture), folder);
    }

    private void SaveWindowPng(string path, Window? target = null)
    {
        target ??= window;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(target);
        var content = (System.Windows.FrameworkElement)target.Content;
        double width = content.ActualWidth + content.Margin.Left + content.Margin.Right;
        double height = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(content);
        // Window chrome lives in a separate native surface. Composite the client content over the window background.
        var drawing = new System.Windows.Media.DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, bitmap.Width, bitmap.Height);
            context.DrawRectangle(target.Background, null, bounds);
            context.DrawImage(bitmap, bounds);
        }
        var framed = new System.Windows.Media.Imaging.RenderTargetBitmap(bitmap.PixelWidth, bitmap.PixelHeight,
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        framed.Render(drawing);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(framed));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private ActRow FindRow()
        => Acts.Editor.Rows.FirstOrDefault(r => r.Act.LegacyId == options.ActLegacyId)
           ?? throw new InvalidOperationException($"В объекте нет АОСР с legacy id {options.ActLegacyId}");

    private void Select(ActRow row) => window.ActsView.SelectRow(row);

    private static async Task<double> Time(Action action)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var sw = Stopwatch.StartNew();
        action();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return sw.Elapsed.TotalMilliseconds;
    }

    private void Add(string name, double ms, string note) => _rows.Add((name, ms.ToString("0.0", Ru), note));

    private void AddText(string name, string value, string note) => _rows.Add((name, value, note));

    private void Check(string name, bool ok, string note) => _checks.Add((name, ok, note));

    private void Write(Exception? error)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# DocSet — сценарий в реальном окне (Фазы 1C/1D), фаза «{options.Phase}»");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Дата: {DateTime.Now:yyyy-MM-dd HH:mm:ss}; .NET {Environment.Version}; окно {window.ActualWidth:0}×{window.ActualHeight:0}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Рабочая папка: {options.Workspace}; акт legacy id {options.ActLegacyId}");
        sb.AppendLine("- Время — от вызова операции до простоя диспетчера WPF (ApplicationIdle): логика + разметка + отрисовка.");
        sb.AppendLine();
        sb.AppendLine("| Операция | Время, мс | Примечание |");
        sb.AppendLine("|---|---:|---|");
        foreach (var (name, value, note) in _rows)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {value} | {note} |");
        }

        sb.AppendLine();
        sb.AppendLine("| Проверка | Итог | Подробности |");
        sb.AppendLine("|---|---|---|");
        foreach (var (check, ok, note) in _checks)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {check} | {(ok ? "PASS" : "FAIL")} | {note} |");
        }

        if (error is not null)
        {
            sb.AppendLine().AppendLine("## Ошибка").AppendLine().AppendLine("```").AppendLine(error.ToString()).AppendLine("```");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(options.OutputPath)!);
        File.WriteAllText(options.OutputPath, sb.ToString(), Encoding.UTF8);
    }
}
