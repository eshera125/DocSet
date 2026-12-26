using System.Windows;
using System.Windows.Controls;
using DocSet.Application.Objects;

namespace DocSet.Desktop.Views;

internal static class StorageCleanupDialog
{
    private sealed record Row(FileRemovalCandidate Candidate)
    {
        public string Name => System.IO.Path.GetFileName(Candidate.File.RelativePath);
        public string Path => Candidate.File.RelativePath;
        public long Bytes => Candidate.File.Length;
        public string? Hash => Candidate.File.Hash;
        public string Reason => Candidate.Reason;
    }

    public static bool Show(Window owner, ObjectSession session, FileDependencyReport report)
    {
        var window = FileCenterUi.Window(owner, "Подтверждённые кандидаты на очистку");
        var layout = new DockPanel { Margin = new Thickness(12) };
        window.Content = layout;
        var info = new TextBlock { Text = "Выберите копии. Перед подтверждением DocSet снова проверит их зависимости и контрольные суммы.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        FileCenterUi.Place(layout, info, Dock.Top);
        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        FileCenterUi.Place(layout, footer, Dock.Bottom);
        var table = FileCenterUi.Table("Кандидаты на очистку");
        table.ItemsSource = report.Files.Where(candidate => candidate.SafeToRemove).Select(candidate => new Row(candidate)).ToList();
        FileCenterUi.Column(table, "Имя", nameof(Row.Name), 175);
        FileCenterUi.Column(table, "Путь", nameof(Row.Path), 320);
        FileCenterUi.Column(table, "Размер, Б", nameof(Row.Bytes), 100, "N0");
        FileCenterUi.Column(table, "SHA-256", nameof(Row.Hash), 395);
        FileCenterUi.Column(table, "Причина допуска", nameof(Row.Reason), 195);
        layout.Children.Add(table);
        bool attempted = false;
        var prepare = FileCenterUi.Button(footer, "Проверить выбранные…", (_, _) =>
        {
            var selected = table.SelectedItems.Cast<Row>().Select(row => row.Candidate.File).ToList();
            var verified = FileCenterUi.Run(window, "Повторная проверка зависимостей", (token, _) => StorageCleanup.Recheck(session, selected, token));
            if (verified is null) return;
            string question = $"Безвозвратно удалить {verified.Count} копий ({verified.Sum(file => file.Length):N0} Б)?";
            if (MessageBox.Show(window, question, "Подтверждение физического удаления",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            attempted = true;
            var result = FileCenterUi.Run(window, "Физическая очистка", (_, progress) => StorageCleanup.Execute(session, verified, progress), cancellable: false);
            if (result is not null)
            {
                string text = $"Фактически освобождено: {result.RemovedBytes:N0} Б\n\n"
                    + string.Join("\n", result.Files.Select(file => $"{file.RelativePath} — {file.Message}"));
                TextEditDialog.Show(window, new LongTextRequest("Результат очистки", text, "Операция завершена"));
            }
            window.Close();
        });
        prepare.IsEnabled = false;
        table.SelectionChanged += (_, _) => prepare.IsEnabled = table.SelectedItems.Count > 0;
        window.ShowDialog();
        return attempted;
    }
}
