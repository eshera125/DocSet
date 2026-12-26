using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Objects;

namespace DocSet.Desktop.Views;

internal static class TrashDialog
{
    private sealed record Row(TrashPackageDetails Details, string Status)
    {
        public DateTimeOffset Date => Details.DeletedAt.ToLocalTime();
        public string Kinds => Details.Kinds;
        public string Title => Details.Title;
        public int Count => Details.Count;
        public string Materials => string.Join(", ", Details.Materials);
        public int Acts => Details.ActNumbers.Count;
        public string Documents => Details.HasDocuments ? "Есть" : "—";
    }

    public static bool Show(Window owner, IObjectTrash? objectTrash, ILibraryTrash? libraryTrash)
    {
        var window = FileCenterUi.Window(owner, "Корзина");
        var tabs = new TabControl();
        FileCenterUi.SetContent(window, tabs);
        bool anyRestored = false;
        AddTab("Объект", objectTrash is null ? null : () => objectTrash.LoadTrashHistory().Select(TrashDetails.Object).ToList(),
            objectTrash is null ? null : objectTrash.RestoreDeleted, "Откройте объект, чтобы увидеть его корзину.");
        AddTab("Общая библиотека", libraryTrash is null ? null : () => libraryTrash.LoadTrashHistory().Select(TrashDetails.Library).ToList(),
            libraryTrash is null ? null : libraryTrash.RestoreDeleted, "Корзина общей библиотеки недоступна.");
        if (objectTrash is null && libraryTrash is not null) tabs.SelectedIndex = 1;
        window.ShowDialog();
        return anyRestored;

        void AddTab(string title, Func<IReadOnlyList<TrashPackageDetails>>? load, Action<Guid>? restore, string unavailable)
        {
            var layout = new DockPanel { Margin = new Thickness(12) };
            tabs.Items.Add(new TabItem { Header = title, Content = layout });
            var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
            FileCenterUi.Place(layout, summary, Dock.Top);
            var toolbar = new WrapPanel();
            FileCenterUi.Place(layout, toolbar, Dock.Bottom);
            var table = FileCenterUi.Table($"Корзина: {title}");
            layout.Children.Add(table);
            FileCenterUi.Column(table, "Удалено", nameof(Row.Date), 145, "g");
            FileCenterUi.Column(table, "Тип", nameof(Row.Kinds), 150);
            FileCenterUi.Column(table, "Наименование", nameof(Row.Title), 190);
            FileCenterUi.Column(table, "Записей", nameof(Row.Count), 78);
            FileCenterUi.Column(table, "Материалы", nameof(Row.Materials), 155);
            FileCenterUi.Column(table, "АОСР", nameof(Row.Acts), 65);
            FileCenterUi.Column(table, "Документы", nameof(Row.Documents), 100);
            FileCenterUi.Column(table, "Статус", nameof(Row.Status), 145);
            var failures = new Dictionary<Guid, string>();
            void Reload()
            {
                try
                {
                    var items = load?.Invoke() ?? [];
                    table.ItemsSource = items.OrderByDescending(item => item.DeletedAt).Select(item => new Row(item,
                        item.Restored ? "Восстановлено" : failures.GetValueOrDefault(item.Id, "Доступно к восстановлению"))).ToList();
                    summary.Text = load is null ? unavailable : items.Count == 0 ? "В корзине пока нет удалений."
                        : $"Ожидают восстановления: {items.Count(i => !i.Restored)} · восстановлено: {items.Count(i => i.Restored)}";
                }
                catch (Exception error) when (FileCenterUi.IsOperationError(error)) { summary.Text = error.Message; }
            }
            var details = FileCenterUi.Button(toolbar, "Состав пакета…", (_, _) =>
            {
                if (table.SelectedItem is not Row row) return;
                var d = row.Details;
                string text = string.Join("\n", d.Items.Select(i => $"{i.Type} · {i.Title}" + (i.File is null ? "" : $" · {i.File}")));
                text += $"\n\nМатериалы: {row.Materials}\nСвязанные АОСР: {string.Join(", ", d.ActNumbers)}\nВыпущенных файлов: {d.Artifacts}\n\n{row.Status}";
                TextEditDialog.Show(window, new LongTextRequest("Состав удаления", text, row.Title));
            });
            var restoreButton = FileCenterUi.Button(toolbar, "Восстановить выбранные", (_, _) =>
            {
                if (restore is null) return;
                var chosen = table.SelectedItems.Cast<Row>().Where(row => !row.Details.Restored).OrderBy(row => row.Date).ToList();
                var results = new List<string>();
                foreach (var row in chosen)
                {
                    try
                    {
                        restore(row.Details.Id);
                        anyRestored = true;
                        failures.Remove(row.Details.Id);
                        results.Add($"{row.Title} — восстановлено");
                    }
                    catch (Exception error) when (FileCenterUi.IsOperationError(error))
                    {
                        failures[row.Details.Id] = error.Message;
                        results.Add($"{row.Title} — {error.Message}");
                    }
                }
                Reload();
                if (results.Count > 0) TextEditDialog.Show(window, new LongTextRequest("Результат восстановления", string.Join("\n", results), title));
            });
            void UpdateSelection()
            {
                details.IsEnabled = table.SelectedItems.Count == 1;
                restoreButton.IsEnabled = restore is not null && table.SelectedItems.Cast<Row>().Any(row => !row.Details.Restored);
            }
            table.SelectionChanged += (_, _) => UpdateSelection();
            UpdateSelection();
            Reload();
        }
    }
}
