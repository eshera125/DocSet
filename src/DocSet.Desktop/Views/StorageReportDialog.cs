using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Objects;

namespace DocSet.Desktop.Views;

internal static class StorageReportDialog
{
    private sealed record Row(FileRemovalCandidate Item)
    {
        public string Path => Item.File.RelativePath;
        public long Bytes => Item.File.Length;
        public string State => Item.Reason;
        public string Cleanup => Item.SafeToRemove ? "Допущен" : "Защищён";
    }

    public static void Show(Window owner, ObjectSession session)
    {
        var window = FileCenterUi.Window(owner, "Состояние файлового хранилища");
        var layout = new DockPanel();
        FileCenterUi.SetContent(window, layout);
        var summary = new TextBlock { Text = "Нажмите «Пересчитать», чтобы проверить хранилище.", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var header = new ScrollViewer { Content = summary, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 128,
            Margin = new Thickness(0, 0, 0, 8) };
        FileCenterUi.Place(layout, header, Dock.Top);
        var toolbar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        FileCenterUi.Place(layout, toolbar, Dock.Bottom);
        var table = FileCenterUi.Table("Файлы хранилища и зависимости");
        FileCenterUi.Column(table, "Файл или каталог", nameof(Row.Path), 375);
        FileCenterUi.Column(table, "Размер, Б", nameof(Row.Bytes), 100, "N0");
        FileCenterUi.Column(table, "Состояние", nameof(Row.State), 230);
        FileCenterUi.Column(table, "Очистка", nameof(Row.Cleanup), 100);
        layout.Children.Add(table);

        FileDependencyReport? report = null;
        var recalculate = FileCenterUi.Button(toolbar, "Пересчитать");
        var cleanup = FileCenterUi.Button(toolbar, "Кандидаты на очистку…");
        cleanup.IsEnabled = false;
        void Refresh()
        {
            cleanup.IsEnabled = false;
            report = FileCenterUi.Run(window, "Инвентаризация хранилища", (token, _) => FileDependencies.Inspect(session, token));
            table.ItemsSource = report?.Files.Select(item => new Row(item)).ToList();
            summary.Text = report is null ? "Проверка не завершена. Пересчитайте отчёт." : DescribeSummary(report);
            cleanup.IsEnabled = report?.Complete == true && report.Files.Any(item => item.SafeToRemove) && StorageCleanup.IsSupported(session);
        }
        recalculate.Click += (_, _) => Refresh();
        cleanup.Click += (_, _) =>
        {
            if (report is { Complete: true } result && StorageCleanupDialog.Show(window, session, result)) Refresh();
        };
        var blockers = FileCenterUi.Button(toolbar, "Причины блокировки…", (_, _) =>
        {
            if (report is not { } result) return;
            TextEditDialog.Show(window, new LongTextRequest("Причины блокировки",
                result.Blockers.Count == 0 ? "Проверка завершена. Причины защиты каждой копии доступны в её подробностях."
                    : string.Join("\n", result.Blockers), "Состояние хранилища"));
        });
        var details = FileCenterUi.Button(toolbar, "Подробности файла…", (_, _) =>
        {
            if (table.SelectedItem is not Row row) return;
            var item = row.Item;
            var dependencies = item.Dependencies.GroupBy(d => d.Kind).Select(group => $"{DescribeDependency(group.Key)} · {group.Count()}");
            string text = $"{row.Path}\nРазмер: {row.Bytes:N0} Б\nSHA-256: {item.File.Hash ?? "не подтверждён"}\n{row.State}"
                + "\n\n" + string.Join("\n", dependencies);
            TextEditDialog.Show(window, new LongTextRequest("Зависимости файла", text, "Результат инвентаризации"));
        });
        details.IsEnabled = false;
        table.SelectionChanged += (_, _) => details.IsEnabled = table.SelectedItem is Row;
        FileCenterUi.Button(toolbar, "Папки материалов объекта…", (_, _) => MaterialFolderDialog.Show(window, session, library: false));
        FileCenterUi.Button(toolbar, "Папки общей библиотеки…", (_, _) => MaterialFolderDialog.Show(window, session, library: true));
        window.ShowDialog();
    }

    private static string DescribeSummary(FileDependencyReport report)
    {
        if (report.Statistics is not { } s) return string.Join("\n", report.Blockers);
        return $"{(report.Complete ? "Проверка завершена" : "Проверка неполная · очистка заблокирована")} · "
            + $"физические копии: {s.PhysicalCopies:N0}, объём: {s.Bytes:N0} Б\n"
            + $"Документы: {s.Documents:N0} · файловые записи: {s.Records:N0} · версии: {s.Versions:N0} · размещения: {s.Locations:N0}\n"
            + $"Текущие копии: {s.CurrentCopies:N0} · исторические версии: {s.HistoricalVersions:N0}\n"
            + $"Повреждены: {s.Damaged:N0} · отсутствуют: {s.Missing:N0} · происхождение неизвестно: {s.Unknown:N0}\n"
            + $"Незавершённые операции: {s.PendingOperations:N0} · затронутые файлы: {s.PendingFiles:N0}\n"
            + $"Потенциально освобождается: {report.PotentiallyReclaimableBytes:N0} Б";
    }

    private static string DescribeDependency(string kind) => kind switch
    {
        "object:material" => "Документ материала",
        "object:supporting" => "Приложение объекта",
        "object:design" => "Рабочая документация",
        "act" => "Действующая АОСР",
        "act-history" or "act-version" => "Исторический состав АОСР",
        "file-history" => "Зарегистрированная версия файла",
        "kit" or "kit-input" => "Выпущенный комплект",
        "object-template" => "Шаблон объекта",
        _ when kind.StartsWith("trash:", StringComparison.Ordinal) => "Корзина объекта",
        _ when kind.StartsWith("save-history:", StringComparison.Ordinal) => "Журнал сохранения",
        _ => kind
    };
}
