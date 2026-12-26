using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;

namespace DocSet.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _draftTimer;

    private DraftInput? CaptureDraftEditor(ShellViewModel shell)
    {
        var box = Keyboard.FocusedElement as TextBox ?? FocusManager.GetFocusedElement(this) as TextBox;
        if (box is not { IsReadOnly: false } || Window.GetWindow(box) != this) return null;
        if (ExcelGridController.FindAncestor<DataGridCell>(box) is { IsEditing: true } cell && cell.DataContext is IGridRow gridRow)
            return shell.Acts.IdentifyDraftInput(gridRow, cell.Column.SortMemberPath, box.Text);

        var binding = box.GetBindingExpression(TextBox.TextProperty);
        string? field = binding?.ResolvedSourcePropertyName;
        if (binding?.ResolvedSource is ObjectCardViewModel card)
            return card.CaptureDraftInput(field, box.Text);
        if (binding?.ResolvedSource is MaterialInspectorViewModel inspector && field is not null)
        {
            if (inspector.IsLibraryCard && shell.Materials.Library?.Current is { } libCard &&
                shell.Acts.Data?.LibraryMaterials.RowOf(libCard) is { } libRow)
            {
                string libKey = field == nameof(MaterialInspectorViewModel.DisplayName) ? "Name" : field;
                return shell.Acts.IdentifyDraftInput(libRow, libKey, box.Text);
            }
            if (inspector.IsObjectMaterial)
            {
                var mat = shell.Materials.IsAllDocumentsMode
                    ? shell.Materials.AllObjectDocuments?.Current?.Material ?? shell.Materials.ObjectMaterials?.Current
                    : shell.Materials.ObjectMaterials?.Current;
                if (mat is not null && shell.Acts.Data?.ObjectMaterials.RowOf(mat) is { } matRow)
                    return shell.Acts.IdentifyDraftInput(matRow, field, box.Text);
            }
            return null;
        }
        if (binding?.ResolvedSource is MaterialItem material && field == nameof(MaterialItem.NameOverride) &&
            shell.Acts.CurrentRow is { } current && material.NameOverride != box.Text)
            return new("act-material", current.ActId, material.ObjectMaterialId.ToString("N"), box.Text, IsActive: true);
        if (field is null) return null;
        var row = binding?.ResolvedSource as ActRow ?? (binding?.ResolvedSource as ActEditorModel)?.Row;
        if (row is null) return null;
        string key = field switch
        {
            nameof(ActRow.NumberText) => ColumnKeys.Number,
            nameof(ActRow.VolumeText) => ColumnKeys.Volume,
            nameof(ActRow.StartDateText) => ColumnKeys.StartDate,
            nameof(ActRow.EndDateText) => ColumnKeys.EndDate,
            nameof(ActRow.ActDateText) => ColumnKeys.ActDate,
            _ => field,
        };
        var input = shell.Acts.IdentifyDraftInput(row, key, box.Text);
        if (input is not null) return input;
        if (binding?.ResolvedSource is ActEditorModel model && ExtraActText(model, field) is { } value && value != box.Text)
            return new("act-details", row.ActId, field, box.Text, IsActive: true);
        return null;
    }

    private static string? ExtraActText(ActEditorModel model, string field) => field switch
    {
        nameof(model.Level2) => model.Level2,
        nameof(model.Level3) => model.Level3,
        nameof(model.NextWorks) => model.NextWorks,
        nameof(model.Copies) => model.Copies,
        nameof(model.AdditionalInfo) => model.AdditionalInfo,
        nameof(model.ManualAppendices) => model.ManualAppendices,
        _ => null,
    };

    private void OnReviewDrafts(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel { Acts.Session: { } session })
            ReviewDrafts(session, allowRestore: false);
    }

    private DraftContent? ReviewDrafts(ObjectSession session, bool allowRestore)
    {
        IReadOnlyList<DraftEntry> entries;
        try { entries = session.ReadDrafts(); }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException)
        {
            MessageBox.Show(this, error.Message, "Черновики объекта", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (entries.Count == 0)
        {
            if (!allowRestore) MessageBox.Show(this, "Сохранённых черновиков нет.", "Черновики объекта");
            return null;
        }

        var dialog = new Window
        {
            Owner = this, Title = "Черновики объекта", Width = 720, Height = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        var panel = new DockPanel { Margin = new Thickness(12) };
        var list = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetAutomationId(list, "WorkingDrafts");
        foreach (var entry in entries)
            list.Items.Add(entry.Draft is null ? $"Повреждённый черновик {entry.Id}" : $"{entry.WrittenAt.LocalDateTime:g} · {entry.Id:N}");
        DockPanel.SetDock(list, Dock.Top);
        panel.Children.Add(list);
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(info, Dock.Top);
        panel.Children.Add(info);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var preview = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        panel.Children.Add(preview);
        Button Button(string id, string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
            return button;
        }

        DraftContent? restored = null;
        var restore = Button("RestoreDraft", "Восстановить", () =>
        {
            try { restored = session.RestoreDraft(entries[list.SelectedIndex]); dialog.Close(); }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException)
            { info.Text = error.Message; }
        });
        Button("KeepDraft", allowRestore ? "Открыть сохранённое" : "Закрыть", dialog.Close).IsCancel = true;
        var remove = Button("DeleteDraft", "Удалить черновик…", () =>
        {
            if (MessageBox.Show(dialog, "Удалить выбранный черновик?", "Черновики объекта", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try
            {
                if (session.RemoveDraft(entries[list.SelectedIndex])) dialog.Close();
                else info.Text = "Версия черновика изменилась. Откройте список ещё раз.";
            }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error)) { info.Text = error.Message; }
        });
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var entry = entries[list.SelectedIndex];
            string? issue = session.DraftProblem(entry);
            restore.IsEnabled = allowRestore && issue is null;
            remove.IsEnabled = entry.Id != Guid.Empty && entry.Stamp.Length > 0 && session.WrittenDraft?.Id != entry.Id;
            info.Text = issue ?? "Восстановленные правки будут открыты для редактирования.";
            if (!allowRestore && issue is null) info.Text = "Для восстановления откройте объект повторно.";
            if (entry.Draft is not { } draft) { preview.Text = entry.Diagnostic; return; }
            var current = session.InitialActs.ToDictionary(act => act.Id);
            int added = draft.Content.Acts.Count(act => !current.ContainsKey(act.Id));
            int changed = draft.Content.Acts.Count(act => current.TryGetValue(act.Id, out var old) &&
                SnapshotJson.Write(act) != SnapshotJson.Write(old));
            int deleted = current.Keys.Except(draft.Content.Acts.Select(act => act.Id)).Count();
            info.Text += $" Акты: добавлено {added}, изменено {changed}, удалено {deleted}. " +
                $"Поля ввода: {draft.Content.Inputs.Length}. Файловые ссылки: {draft.Files.Length}.";
            using var content = JsonDocument.Parse(SnapshotJson.Write(draft.Content));
            preview.Text = JsonSerializer.Serialize(content.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        };
        list.SelectedIndex = 0;
        dialog.Content = panel;
        dialog.ShowDialog();
        return restored;
    }
}
