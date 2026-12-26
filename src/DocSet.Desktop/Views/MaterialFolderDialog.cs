using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;

namespace DocSet.Desktop.Views;

internal static class MaterialFolderDialog
{
    private static readonly ConditionalWeakTable<ObjectSession, Dictionary<MaterialFolderScope, UndoRedoStack>> Histories = new();

    internal static void OpenFolder(Window owner, ObjectSession session, bool library, Guid id, ObjectData? data = null)
    {
        try
        {
            if (ResolvePath(owner, session, library, id, data) is { } path)
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (FileCenterUi.IsOperationError(error) || error is Win32Exception)
        { MessageBox.Show(owner, error.Message, "Папка материала", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    internal static string? ResolvePath(Window owner, ObjectSession session, bool library, Guid id, ObjectData? data, Guid? documentId = null)
    {
        string title = documentId is null ? "Папка материала" : "Файл материала";
        MaterialFolderAccess? Read() => FileCenterUi.Run(owner, title, (_, _) => session.LocateMaterialFolder(library, id, data, documentId),
            cancellable: false);
        var access = Read();
        if (access is null || access is { State: MaterialFolderAccessState.Ready, HasMissingCopies: false }) return access?.Path;
        if (session.MaterialFolders is { } folders)
        {
            var store = session.MaterialStore(library);
            if (access.State == MaterialFolderAccessState.NotConnected)
            {
                var report = Activate(owner, session, library, id, data);
                if (report is null) return null;
                if (report.Issues.Count > 0)
                    Warn(owner, title, "Часть копий не удалось опубликовать. Проверьте «Материал → Имена и состояние папок…».");
                access = Read();
            }
            else if (access.HasMissingCopies || access.State is MaterialFolderAccessState.Missing or MaterialFolderAccessState.Pending)
            {
                string message = access.HasMissingCopies || access.State == MaterialFolderAccessState.Missing
                    ? "Папка или файл материала отсутствует. Восстановить читаемые копии выбранного материала из сохранённых версий DocSet?"
                    : "Публикация читаемых копий не завершена. Повторить публикацию выбранного материала?";
                if (!Dialogs.Confirm(owner, message)) return access.Path;
                var issues = FileCenterUi.Run(owner, "Восстановление копий материала", (token, _) => folders.Repair(store, id, token));
                if (issues is null) return null;
                access = Read();
                if (issues.Count > 0 && access is { State: MaterialFolderAccessState.Ready })
                    Warn(owner, title, "Часть копий не удалось восстановить. Проверьте «Материал → Имена и состояние папок…».");
            }
        }
        if (access is null || access.State == MaterialFolderAccessState.Ready) return access?.Path;
        Warn(owner, title, access.State switch
        {
            MaterialFolderAccessState.SaveRequired => "Нажмите «Сохранить» (Ctrl+S), чтобы сохранить выбранный материал и опубликовать его файлы. Затем повторите команду.",
            MaterialFolderAccessState.NotConnected => "Для этого материала требуется подключение читаемых папок. Повторите команду на отдельной локальной копии рабочей области.",
            MaterialFolderAccessState.Disabled => "Читаемые папки отключены. Откройте «Материал → Имена и состояние папок…» и нажмите «Включить…».",
            MaterialFolderAccessState.Missing => "Папка или файл отсутствует. Восстановление не завершилось. Проверьте «Материал → Имена и состояние папок…».",
            MaterialFolderAccessState.Pending => "Публикация не завершилась. Откройте «Материал → Имена и состояние папок…» и проверьте состояние копий.",
            MaterialFolderAccessState.Conflict => "Читаемая копия изменена вне DocSet или её путь занят. Существующее содержимое сохранено. Проверьте «Материал → Имена и состояние папок…».",
            MaterialFolderAccessState.SourceUnavailable => "Не удалось подтвердить сохранённую версию документа. Проверьте вложение в карточке материала и сохраните исправления.",
            MaterialFolderAccessState.Excluded => "У этого документа нет читаемой копии в текущем составе материала. Проверьте, используется ли документ на объекте.",
            _ => "Не удалось проверить читаемый путь. Проверьте доступ к рабочей папке и состояние копий в меню «Материал → Имена и состояние папок…»."
        });
        return null;
    }

    private static MaterialFolderReport? Activate(Window owner, ObjectSession session, bool library, Guid id, ObjectData? data)
    {
        var folders = session.MaterialFolders!;
        var store = session.MaterialStore(library);
        var plan = FileCenterUi.Run(owner, "Предпросмотр подключения", (_, _) =>
        {
            if (data?.HasChanges == true && session.LocateMaterialFolder(library, id, data).State == MaterialFolderAccessState.SaveRequired)
                throw new InvalidOperationException("Сохраните выбранный материал (Ctrl+S) и повторите подключение.");
            return folders.PreviewActivation(store, id, session.SavedMaterials(library));
        }, cancellable: false);
        if (plan is null) return null;
        if (plan.Plan.Issues.Count > 0)
        {
            Warn(owner, "Предпросмотр подключения", string.Join("\n", plan.Plan.Issues));
            return null;
        }
        string paths = string.Join("\n", plan.Plan.Rows.Select(row => row.RelativePath));
        if (!Dialogs.Confirm(owner, "Подтвердите, что материал создан в DocSet и открыт в отдельной локальной копии рабочей области.\n\n"
            + $"Планируемые копии, {plan.BytesToCopy:N0} Б\n{paths}")) return null;
        return FileCenterUi.Run(owner, "Подключение материала", (_, _) => folders.Activate(store, plan, session.SavedMaterials(library)),
            cancellable: false);
    }

    private static void Warn(Window owner, string title, string message) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    internal static void Show(Window owner, ObjectSession session, bool library, Guid? materialId = null, ObjectData? data = null)
    {
        if (session.MaterialFolders is not { } folders) return;
        var store = session.MaterialStore(library);
        var histories = Histories.GetOrCreateValue(session);
        if (!histories.TryGetValue(store.Scope, out var history)) histories.Add(store.Scope, history = new());
        var window = FileCenterUi.Window(owner, library ? "Папки материалов общей библиотеки" : "Папки материалов объекта");
        var layout = new DockPanel { Margin = new Thickness(12) };
        window.Content = layout;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        FileCenterUi.Place(layout, new ScrollViewer { Content = status, MaxHeight = 125, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Dock.Top);
        var toolbar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        FileCenterUi.Place(layout, toolbar, Dock.Bottom);
        var table = FileCenterUi.Table("Читаемые папки и файлы материалов");
        table.SelectionMode = DataGridSelectionMode.Single;
        FileCenterUi.Column(table, "Относительный путь", nameof(MaterialFolderRow.RelativePath), 375);
        FileCenterUi.Column(table, "Состояние", nameof(MaterialFolderRow.State), 335);
        FileCenterUi.Column(table, "Размер, Б", nameof(MaterialFolderRow.Bytes), 110, "N0");
        layout.Children.Add(table);

        var report = new MaterialFolderReport(false, [], []);
        var open = FileCenterUi.Button(toolbar, "Открыть папку");
        var rename = FileCenterUi.Button(toolbar, "Изменить имя…");
        var reset = FileCenterUi.Button(toolbar, "Сбросить имя…");
        var undo = FileCenterUi.Button(toolbar, "Отменить имя");
        var redo = FileCenterUi.Button(toolbar, "Повторить имя");
        var inspect = FileCenterUi.Button(toolbar, "Проверить");
        var repair = FileCenterUi.Button(toolbar, "Восстановить отсутствующие");
        var activate = FileCenterUi.Button(toolbar, "Подключить сохранённый материал…");
        var toggle = FileCenterUi.Button(toolbar, "Отключить…");
        var remove = FileCenterUi.Button(toolbar, "Убрать проверенные копии…");

        MaterialFolderRow? Selection() => table.SelectedItem as MaterialFolderRow;
        Guid? SelectedMaterial() => Selection() is { MaterialId: var id } && id != Guid.Empty ? id : materialId;

        void UpdateButtons()
        {
            open.IsEnabled = SelectedMaterial() is not null;
            bool hasRow = report.Enabled && Selection() is { MaterialId: var selected, RelativePath.Length: > 0 } && selected != Guid.Empty;
            rename.IsEnabled = hasRow;
            reset.IsEnabled = hasRow && Selection()?.CustomName is not null;
            undo.IsEnabled = report.Enabled && history.CanUndo;
            redo.IsEnabled = report.Enabled && history.CanRedo;
            repair.IsEnabled = report.Enabled;
            activate.IsEnabled = SelectedMaterial() is not null && report.Folder(SelectedMaterial()!.Value) is null;
            toggle.Content = report.Enabled ? "Отключить…" : "Включить…";
            toggle.IsEnabled = report.Enabled || report.Rows.Count > 0;
            remove.IsEnabled = !report.Enabled && report.Rows.Any(row => row.Bytes > 0);
        }

        void Display(MaterialFolderReport? result)
        {
            if (result is null) return;
            report = result;
            var previous = Selection();
            var rows = result.Rows.Where(row => materialId is null || row.MaterialId == materialId || row.MaterialId == Guid.Empty).ToArray();
            table.ItemsSource = rows;
            table.SelectedItem = rows.FirstOrDefault(row => previous is not null && row.MaterialId == previous.MaterialId && row.DocumentId == previous.DocumentId)
                ?? rows.FirstOrDefault();
            var state = report.Enabled ? "Читаемые папки включены" : "Читаемые папки отключены или ещё не подключены";
            status.Text = $"{state} · учтённые копии: {rows.Where(row => row.MaterialId != Guid.Empty).Sum(row => row.Bytes):N0} Б"
                + $" · сторонние файлы: {rows.Where(row => row.MaterialId == Guid.Empty).Sum(row => row.Bytes):N0} Б"
                + $" · временные копии: {report.StagingBytes:N0} Б";
            if (result.Issues.Count > 0) status.Text += "\n" + string.Join("\n", result.Issues);
            UpdateButtons();
        }

        void Check() => Display(FileCenterUi.Run(window, "Проверка папок материалов", (token, _) => folders.Inspect(store, token)));
        void Change(bool restoreDefault)
        {
            if (Selection() is not { } row) return;
            string? name = null;
            if (!restoreDefault)
            {
                name = TextEditDialog.Show(window, new LongTextRequest(row.DocumentId is null ? "Имя папки материала" : "Имя документа без расширения",
                    row.SuggestedName, null));
                if (name is null) return;
                name = name.Trim();
            }
            try
            {
                var proposed = folders.PreviewName(store, row.MaterialId, row.DocumentId, name);
                if (!Dialogs.Confirm(window, $"Текущий путь\n{row.RelativePath}\n\nПредлагаемый путь\n{proposed}")) return;
                var result = FileCenterUi.Run(window, "Обновление имени", (_, _) => folders.SetName(store, row.MaterialId, row.DocumentId, name,
                    expectedPath: proposed), cancellable: false);
                if (result is null) return;
                history.Push(new DelegateAction("Имя читаемой копии",
                    () => folders.SetName(store, row.MaterialId, row.DocumentId, row.CustomName, restoreComponent: Path.GetFileName(row.RelativePath)),
                    () => folders.SetName(store, row.MaterialId, row.DocumentId, name, restoreComponent: Path.GetFileName(proposed))));
                Display(result);
            }
            catch (Exception error) when (FileCenterUi.IsOperationError(error))
            { MessageBox.Show(window, error.Message, "Изменение имени", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        open.Click += (_, _) => { if (SelectedMaterial() is { } id) OpenFolder(window, session, library, id, data); };
        rename.Click += (_, _) => Change(restoreDefault: false);
        reset.Click += (_, _) => Change(restoreDefault: true);
        undo.Click += (_, _) => { FileCenterUi.Run(window, "Отмена имени", (_, _) => new NameChange(history.Undo()), cancellable: false); Check(); };
        redo.Click += (_, _) => { FileCenterUi.Run(window, "Повтор имени", (_, _) => new NameChange(history.Redo()), cancellable: false); Check(); };
        inspect.Click += (_, _) => Check();
        repair.Click += (_, _) => Display(FileCenterUi.Run(window, "Восстановление читаемых копий", (token, _) => folders.Refresh(store, true, token)));
        activate.Click += (_, _) =>
        {
            if (SelectedMaterial() is not { } id) return;
            Display(Activate(window, session, library, id, data));
        };
        toggle.Click += (_, _) =>
        {
            bool enabled = !report.Enabled;
            if (!enabled && !Dialogs.Confirm(window, "Остановить обновление читаемых папок этого хранилища?")) return;
            Display(FileCenterUi.Run(window, "Читаемые папки", (_, _) => folders.SetEnabled(store, enabled), cancellable: false));
        };
        remove.Click += (_, _) =>
        {
            if (!Dialogs.Confirm(window, "Убрать проверенные читаемые копии этого хранилища? Изменённые и сторонние файлы сохранятся.")) return;
            Display(FileCenterUi.Run(window, "Уборка читаемых копий", (_, _) => folders.SetEnabled(store, false, removeCopies: true), cancellable: false));
        };
        table.SelectionChanged += (_, _) => UpdateButtons();
        window.ContentRendered += (_, _) => Check();
        UpdateButtons();
        window.ShowDialog();
    }

    private sealed record NameChange(bool Applied);
}
