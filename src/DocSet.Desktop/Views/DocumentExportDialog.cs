using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Library;
using DocSet.Application.Objects;

namespace DocSet.Desktop.Views;

internal static class DocumentExportDialog
{
    private sealed record Scope(string Title, IReadOnlyList<ObjectDocumentFile> Documents);
    private sealed record PreviewRow(string Path, long? Bytes, string Status);

    public static string? Show(Window owner, ObjectData data, IReadOnlyList<ObjectDocumentFile> plan,
        IReadOnlyList<ObjectDocumentFile> selection)
    {
        var current = plan.Where(row => row.AppliesToObject).ToList();
        var scope = FileCenterUi.Window(owner, "Состав экспорта", 540, 510);
        var mode = new ComboBox { ItemsSource = new[] { "Весь объект", "Разделы", "Материалы", "Выделенные документы" } };
        AutomationProperties.SetName(mode, "Объём экспорта");
        var groups = new ListBox { DisplayMemberPath = nameof(Scope.Title), SelectionMode = SelectionMode.Extended };
        AutomationProperties.SetName(groups, "Выбранные разделы или материалы");
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
        var footer = new WrapPanel();
        var next = FileCenterUi.Button(footer, "Проверить файлы…", (_, _) => scope.DialogResult = true);
        void Update() => next.IsEnabled = mode.SelectedIndex switch
        {
            0 => current.Count > 0,
            3 => selection.Count > 0,
            _ => groups.SelectedItems.Count > 0,
        };
        void Populate()
        {
            groups.ItemsSource = mode.SelectedIndex switch
            {
                1 => current.GroupBy(r => r.Category).Select(g => new Scope(g.Key, g.ToList())).ToList(),
                2 => current.Where(r => r.MaterialId is not null).GroupBy(r => r.MaterialId)
                    .Select(g => new Scope(string.Join(" / ", g.First().Folders.Skip(1)), g.ToList())).ToList(),
                _ => null
            };
            groups.Visibility = groups.ItemsSource is null ? Visibility.Collapsed : Visibility.Visible;
            description.Text = mode.SelectedIndex switch
            {
                0 => $"Документов в текущем составе: {current.Count}",
                3 => $"Выделено документов: {selection.Count}",
                _ => "Выделите один или несколько пунктов в списке."
            };
            Update();
        }
        groups.SelectionChanged += (_, _) => Update();
        mode.SelectionChanged += (_, _) => Populate();
        mode.SelectedIndex = selection.Count > 1 ? 3 : 0;
        var layout = new DockPanel { Margin = new Thickness(12) };
        FileCenterUi.Place(layout, mode, Dock.Top);
        FileCenterUi.Place(layout, description, Dock.Top);
        FileCenterUi.Place(layout, footer, Dock.Bottom);
        layout.Children.Add(groups);
        scope.Content = layout;
        if (scope.ShowDialog() != true) return null;

        IReadOnlyList<ObjectDocumentFile> documents = mode.SelectedIndex switch
        {
            0 => current,
            3 => selection,
            _ => groups.SelectedItems.Cast<Scope>().SelectMany(group => group.Documents).ToList(),
        };
        var preview = FileCenterUi.Run(owner, "Проверка файлов экспорта", (token, progress) =>
            data.PreviewExport(documents, token, new ExportProgress(progress)));
        if (preview is null) return "Экспорт остановлен до публикации.";
        var confirm = FileCenterUi.Window(owner, "Предварительный просмотр экспорта");
        var table = FileCenterUi.Table("Структура экспорта");
        table.ItemsSource = preview.Items.Select(i => new PreviewRow(i.RelativeTarget, i.Source.Length,
            i.Source.State == DocumentFileState.Verified ? "Проверен" : i.Source.Text)).ToList();
        FileCenterUi.Column(table, "Относительный путь", nameof(PreviewRow.Path), 520);
        FileCenterUi.Column(table, "Размер, Б", nameof(PreviewRow.Bytes), 100, "N0");
        FileCenterUi.Column(table, "Состояние", nameof(PreviewRow.Status), 175);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
            Text = $"Проверено: {preview.AvailableCount} · объём: {preview.AvailableBytes:N0} Б · пропущено: {preview.SkippedCount}." };
        var footerPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var partial = new CheckBox { Visibility = preview.SkippedCount == 0 ? Visibility.Collapsed : Visibility.Visible,
            Content = new TextBlock { Text = "Разрешить неполный экспорт с отчётом о пропусках", TextWrapping = TextWrapping.Wrap } };
        footerPanel.Children.Add(partial);
        var buttons = new WrapPanel();
        footerPanel.Children.Add(buttons);
        string? destination = null;
        var export = FileCenterUi.Button(buttons, "Выбрать папку и экспортировать…", (_, _) =>
        {
            destination = Dialogs.PickFolder(confirm, "Папка для нового каталога экспорта");
            if (destination is not null) confirm.DialogResult = true;
        });
        void UpdateExport() => export.IsEnabled = preview.AvailableCount > 0 && (preview.SkippedCount == 0 || partial.IsChecked == true);
        partial.Checked += (_, _) => UpdateExport();
        partial.Unchecked += (_, _) => UpdateExport();
        UpdateExport();
        var previewLayout = new DockPanel { Margin = new Thickness(12) };
        FileCenterUi.Place(previewLayout, summary, Dock.Top);
        FileCenterUi.Place(previewLayout, footerPanel, Dock.Bottom);
        previewLayout.Children.Add(table);
        confirm.Content = previewLayout;
        if (confirm.ShowDialog() != true || destination is null) return null;
        bool allowSkipped = partial.IsChecked == true;
        var result = FileCenterUi.Run(owner, "Экспорт документов", (token, progress) =>
            data.PublishExport(preview, destination, allowSkipped, token, new ExportProgress(progress)));
        return result is null ? "Экспорт остановлен до публикации."
            : $"Готово: {result.Files} файлов, {result.Bytes:N0} Б. Пропущено: {result.Skipped}. {result.Folder}";
    }

    private sealed class ExportProgress(IProgress<double> target) : IProgress<DocumentExportProgress>
    {
        public void Report(DocumentExportProgress progress) => target.Report(progress.Done * 100.0 / Math.Max(1, progress.Total));
    }
}
