using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DocSet.Application.Common;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

internal static class ObjectFilesDialog
{
    private const string LayoutKey = "ObjectFiles";

    private sealed class Row(ObjectDocumentFile document) : ObservableBase
    {
        private DocumentFileStatus? _file;
        public ObjectDocumentFile Document { get; } = document;
        public DocumentFileStatus? File { get => _file; set { if (SetField(ref _file, value)) { OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(Size)); } } }
        public string Status => File?.State == DocumentFileState.Verified ? "Проверен" : File?.Text ?? (Document.HasFile ? "Ожидает проверки" : "Не прикреплён");
        public long? Size => File?.Length;
    }

    public static void Show(Window owner, ObjectData data, ObjectSession session, Action<Guid>? showMaterial = null)
    {
        var repository = session.Repository;
        var window = FileCenterUi.Window(owner, "Документы объекта");
        var plan = data.PlanDocumentExport();
        var rows = plan.Select(document => new Row(document)).ToList();
        var documents = new ListCollectionView(rows);
        var table = FileCenterUi.Table("Документы по разделам");
        table.ItemsSource = documents;
        FileCenterUi.Column(table, "Раздел", "Document.Category", 155);
        FileCenterUi.Column(table, "Материал / владелец", "Document.Owner", 180);
        FileCenterUi.Column(table, "Тип документа", "Document.Type", 150);
        FileCenterUi.Column(table, "Наименование", "Document.Title", 180);
        FileCenterUi.Column(table, "Номер", "Document.Number", 115);
        FileCenterUi.Column(table, "Дата", "Document.Date", 104);
        FileCenterUi.Column(table, "Файл", "Document.PhysicalName", 160);
        FileCenterUi.Column(table, "Размер, Б", nameof(Row.Size), 90, "N0");
        FileCenterUi.Column(table, "Состояние", nameof(Row.Status), 151);
        if (UiSettings.Current.Layout(LayoutKey) is { } saved)
        {
            foreach (var column in saved.Columns.OrderBy(c => c.DisplayIndex))
                if (table.Columns.FirstOrDefault(c => c.SortMemberPath == column.Key) is { } match)
                {
                    match.DisplayIndex = Math.Clamp(column.DisplayIndex, 0, table.Columns.Count - 1);
                    if (double.IsFinite(column.Width) && column.Width >= match.MinWidth) match.Width = column.Width;
                }
        }

        Row? Selected() => table.SelectedItem as Row;
        var status = new TextBlock { Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var commands = new DocumentFileCommands(() => table.SelectedItems.Count == 1 && Selected()?.Document.HasFile == true,
            () => Selected() is { } row ? row.File = data.Inspect(row.Document) : null,
            message => status.Text = message, folder => Selected() is { } row ? data.Export(row.Document, folder) : null,
            openCopy: file => OpenCopy(data, file), owner: () => window, readablePath: () =>
                Selected()?.Document is { MaterialId: { } materialId } document
                    ? (true, MaterialFolderDialog.ResolvePath(window, session, false, materialId, data, document.DocumentId))
                    : (false, null));
        var toolbar = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var context = new ContextMenu();
        table.ContextMenu = context;
        void Command(string label, RelayCommand command)
        {
            var button = FileCenterUi.Button(toolbar, label);
            button.Command = command;
            context.Items.Add(new MenuItem { Header = label, Command = command });
        }
        Command("Открыть файл", commands.Open);
        Command("Показать в Проводнике", commands.Reveal);
        Command("Копировать путь", commands.CopyPath);
        Command("Экспорт файла…", commands.Export);

        var details = new RelayCommand(() => ShowDetails(window, data, plan, Selected()!.Document, repository),
            () => table.SelectedItems.Count == 1 && Selected() is not null);
        Command("Подробности и версии…", details);
        var related = new RelayCommand(() => ShowUsage(window, data, Selected()!.Document, repository),
            () => table.SelectedItems.Count == 1 && Selected() is not null);
        Command("Связанные акты…", related);
        var material = new RelayCommand(() =>
        {
            if (Selected()?.Document.MaterialId is not { } id) return;
            window.Close();
            showMaterial?.Invoke(id);
        }, () => table.SelectedItems.Count == 1 && Selected()?.Document.MaterialId is not null && showMaterial is not null);
        Command("К материалу", material);
        FileCenterUi.Button(toolbar, "Массовый экспорт…", (_, _) =>
        {
            var selected = table.SelectedItems.Cast<Row>().Select(row => row.Document).ToList();
            if (DocumentExportDialog.Show(window, data, plan, selected) is { } message) status.Text = message;
        });
        table.SelectionChanged += (_, _) =>
        {
            commands.Refresh();
            details.RaiseCanExecuteChanged();
            related.RaiseCanExecuteChanged();
            material.RaiseCanExecuteChanged();
        };
        table.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ExcelGridController.FindAncestor<DataGridRow>(source) is not null
                && commands.Open.CanExecute(null)) commands.Open.Execute(null);
        };

        var search = new TextBox { Margin = new Thickness(0, 4, 0, 6), Tag = "Поиск по реквизитам и имени файла" };
        search.SetResourceReference(FrameworkElement.StyleProperty, "SearchBox");
        var filters = new WrapPanel();
        var category = new ComboBox { MinWidth = 145, Margin = new Thickness(0, 0, 6, 4) };
        AutomationProperties.SetName(category, "Раздел");
        category.ItemsSource = new[] { "Все разделы" }.Concat(plan.Select(d => d.Category).Distinct()).ToList();
        category.SelectedIndex = 0;
        filters.Children.Add(category);
        var state = new ComboBox { MinWidth = 145, Margin = new Thickness(0, 0, 6, 4) };
        AutomationProperties.SetName(state, "Состояние файла");
        filters.Children.Add(state);
        state.ItemsSource = new[] { "Все состояния", "Проверен", "Не прикреплён", "не найден", "повреждён (SHA-256)",
            "нет доступа", "небезопасный путь", "ошибка чтения", "есть (без сохранённого SHA-256)", "хранилище недоступно", "Ожидает проверки" };
        state.SelectedIndex = 0;
        var summary = new TextBlock();
        summary.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        void Filter()
        {
            documents.Filter = item => item is Row row && row.Document.Matches(search.Text)
                && (category.SelectedIndex <= 0 || Equals(category.SelectedItem, row.Document.Category))
                && (state.SelectedIndex <= 0 || Equals(state.SelectedItem, row.Status));
            summary.Text = documents.Count == 0
                ? (plan.Count == 0 ? "В объекте пока нет документов." : "Совпадений нет.")
                : $"Документов: {documents.Count}";
        }
        search.TextChanged += (_, _) => Filter();
        category.SelectionChanged += (_, _) => Filter();
        state.SelectionChanged += (_, _) => Filter();
        Filter();

        var header = new StackPanel();
        header.Children.Add(search);
        header.Children.Add(filters);
        header.Children.Add(summary);
        var footer = new StackPanel();
        footer.Children.Add(toolbar);
        footer.Children.Add(status);
        var layout = new DockPanel();
        FileCenterUi.Place(layout, header, Dock.Top);
        FileCenterUi.Place(layout, footer, Dock.Bottom);
        layout.Children.Add(table);
        FileCenterUi.SetContent(window, layout);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        async void CheckFiles()
        {
            var snapshot = rows.ToArray();
            try
            {
                var inspected = await Task.Run(() =>
                {
                    var results = new Dictionary<(string?, string?), DocumentFileStatus>();
                    foreach (var row in snapshot)
                    {
                        token.ThrowIfCancellationRequested();
                        var key = (row.Document.RelativePath, row.Document.ExpectedHash);
                        if (!results.ContainsKey(key)) results.Add(key, data.Inspect(row.Document, token));
                    }
                    return results;
                }, token);
                if (cancellation.IsCancellationRequested) return;
                foreach (var row in snapshot) row.File = inspected[(row.Document.RelativePath, row.Document.ExpectedHash)];
                documents.Refresh();
                Filter();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
        }

        window.Loaded += (_, _) => { search.Focus(); CheckFiles(); };
        if (data.Files is IVersionedDocumentFiles && data.ObjectFolder is not null)
            FileCenterUi.Button(toolbar, "Распознать документы…", (_, _) =>
            {
                if (!RecognitionDialog.Show(window, data)) return;
                plan = data.PlanDocumentExport();
                rows.Clear();
                rows.AddRange(plan.Select(document => new Row(document)));
                category.ItemsSource = new[] { "Все разделы" }.Concat(plan.Select(d => d.Category).Distinct()).ToList();
                category.SelectedIndex = 0;
                Filter();
                CheckFiles();
            });
        window.Closed += (_, _) =>
        {
            cancellation.Cancel();
            UiSettings.Current.SaveLayout(LayoutKey, new GridLayout
            {
                Columns = table.Columns.Select(c => new GridColumnLayout(c.SortMemberPath, c.DisplayIndex, c.ActualWidth, true)).ToList()
            });
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { search.Focus(); search.SelectAll(); }
            else return;
            e.Handled = true;
        };
        window.ShowDialog();
    }

    private static string OpenCopy(ObjectData data, DocumentFileStatus source)
    {
        string folder = Path.Combine(Path.GetTempPath(), "DocSet-Preview", Guid.NewGuid().ToString("N"));
        string copy = DocumentExport.Copy(data.Files!, source, folder, Path.GetFileName(source.Path!));
        File.SetAttributes(copy, FileAttributes.ReadOnly);
        return copy;
    }

    private static void ShowDetails(Window owner, ObjectData data, IReadOnlyList<ObjectDocumentFile> plan, ObjectDocumentFile document,
        IObjectRepository? repository)
    {
        try
        {
            var source = data.Inspect(document);
            var text = new List<string>
            {
                document.Title, $"Раздел: {document.Category}", $"Владелец: {document.Owner}", $"Тип: {document.Type}",
                $"Номер: {document.Number}", $"Дата: {document.Date}", $"Организация / производитель: {document.Organization}",
                $"Состояние: {source.Text}", $"Конкретный файл: {document.RelativePath ?? "не прикреплён"}",
                $"Сохранённый SHA-256: {document.ExpectedHash ?? "отсутствует"}"
            };
            if (!document.AppliesToObject) text.Add("Документ исключён из применения или заменён новой редакцией.");
            var versions = data.FileVersions(document, plan);
            text.Add("");
            text.Add(versions.Count == 0 ? "Зарегистрированных версий для этого контекста нет." : "Версии файла");
            foreach (var version in versions)
                text.Add($"{(version.IsCurrent ? "Текущая" : "Предыдущая")} · {version.Version.CreatedAt.ToLocalTime():g} · "
                    + $"{version.Version.OriginalName} · {version.Version.Length:N0} Б · {version.Status.Text}\n"
                    + $"SHA-256: {version.Version.Sha256}\nРазмещение: {version.RelativePath}\n");
            text.Add(DescribeUsage(data.FileUsage(document, repository)));
            TextEditDialog.Show(owner, new LongTextRequest("Подробности и версии", string.Join("\n", text), "Документ объекта"));
        }
        catch (Exception error) when (FileCenterUi.IsOperationError(error))
        {
            MessageBox.Show(owner, error.Message, "Подробности документа");
        }
    }

    private static void ShowUsage(Window owner, ObjectData data, ObjectDocumentFile document, IObjectRepository? repository)
    {
        try { TextEditDialog.Show(owner, new LongTextRequest("Связанные АОСР", DescribeUsage(data.FileUsage(document, repository)), document.Title)); }
        catch (Exception error) when (FileCenterUi.IsOperationError(error)) { MessageBox.Show(owner, error.Message, "Связанные АОСР"); }
    }

    private static string DescribeUsage(IReadOnlyList<ObjectFileUsage> usage) => usage.Count == 0 ? "Связанных АОСР нет."
        : string.Join("\n", usage.Select(item => $"АОСР {item.ActNumber} · {item.WorkName} · "
            + (item.InputDate is { } date ? $"{(item.Published ? "Выпуск" : "Закрепление")} {date.ToLocalTime():g}" : "Текущий состав")));
}
