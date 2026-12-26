using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class OpenRouterModelPicker
{
    private sealed record ModelRow(OpenRouterModel Model, bool Used)
    {
        public string Vision => Model.ImageInput ? "Да" : "—";
        public string Text => Model.TextOutput ? "Да" : "—";
        public string Object => Model.JsonObject ? "Да" : "—";
        public string Schema => Model.JsonSchema ? "Да" : "—";
        public string Context => Model.ContextLength > 0 ? Model.ContextLength.ToString("N0") : "—";
        public string Recent => Used ? "Недавняя" : "";
        public bool Selectable => Model.ImageInput && Model.TextOutput;
    }

    public static OpenRouterModel? Show(Window owner, OpenRouterCatalog catalog, AiTestingStore history, string currentId)
    {
        var window = DialogShell.CreateWindow(owner, "Каталог моделей OpenRouter", 1050, 580, minWidth: 560, minHeight: 380);
        AutomationProperties.SetAutomationId(window, "OpenRouterModelPickerWindow");
        var layout = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        FileCenterUi.Place(layout, header, Dock.Top);
        var searchBar = new WrapPanel();
        header.Children.Add(searchBar);
        var searchLabel = new Label { Content = "Название или разработчик", VerticalAlignment = VerticalAlignment.Center };
        searchBar.Children.Add(searchLabel);
        var search = new TextBox { MinWidth = 245, Margin = new Thickness(0, 0, 8, 0) };
        search.SetResourceReference(FrameworkElement.StyleProperty, "SearchBox");
        searchLabel.Target = search;
        AutomationProperties.SetLabeledBy(search, searchLabel);
        AutomationProperties.SetAutomationId(search, "OpenRouterSearchBox");
        searchBar.Children.Add(search);
        var vision = new CheckBox { Content = "Только с входными изображениями", IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        searchBar.Children.Add(vision);
        var reload = new Button { Content = "Обновить модели" };
        reload.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        AutomationProperties.SetAutomationId(reload, "OpenRouterReloadButton");
        searchBar.Children.Add(reload);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        header.Children.Add(status);
        var use = new Button { Content = "Выбрать модель", IsDefault = true };
        use.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(use, "OpenRouterSelectButton");
        var manualClose = new Button { Content = "Ввести ID вручную", IsCancel = true };
        manualClose.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        manualClose.Click += (_, _) => window.Close();
        var grid = FileCenterUi.Table("Модели OpenRouter");
        AutomationProperties.SetAutomationId(grid, "OpenRouterModelsGrid");
        grid.SelectionMode = DataGridSelectionMode.Single;
        FileCenterUi.Column(grid, "Модель", "Model.Name", 190);
        FileCenterUi.Column(grid, "Разработчик", "Model.Author", 91);
        FileCenterUi.Column(grid, "API ID", "Model.Id", 215);
        FileCenterUi.Column(grid, "Изображения", nameof(ModelRow.Vision), 96);
        FileCenterUi.Column(grid, "Текст", nameof(ModelRow.Text), 62);
        FileCenterUi.Column(grid, "JSON Object", nameof(ModelRow.Object), 88);
        FileCenterUi.Column(grid, "JSON Schema", nameof(ModelRow.Schema), 94);
        FileCenterUi.Column(grid, "Контекст", nameof(ModelRow.Context), 77);
        FileCenterUi.Column(grid, "Недавние", nameof(ModelRow.Recent), 85);
        layout.Children.Add(grid);
        window.Content = DialogShell.BuildLayout(
            "Каталог моделей OpenRouter",
            "Выберите Vision-модель для профиля ИИ или закройте окно для ручного ввода API ID.",
            layout,
            [manualClose, use]);

        IReadOnlyDictionary<string, DateTimeOffset> recent;
        try { recent = history.ReadHistory().RecentOpenRouterModels(); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { recent = new Dictionary<string, DateTimeOffset>(); }
        var snapshot = catalog.ReadCache();
        OpenRouterModel? result = null;
        using var lifetime = new CancellationTokenSource();
        bool busy = false;
        bool closing = false;
        void Render()
        {
            string id = (grid.SelectedItem as ModelRow)?.Model.Id ?? currentId;
            var rows = snapshot.Search(search.Text, vision.IsChecked == true, recent)
                .Select(model => new ModelRow(model, recent.ContainsKey(model.Id))).ToArray();
            grid.ItemsSource = rows;
            grid.SelectedItem = rows.FirstOrDefault(row => row.Model.Id == id) ?? rows.FirstOrDefault();
            status.Text = snapshot.Notice ?? (snapshot.UpdatedAt is { } at ?
                $"{(snapshot.Cached ? "Сохранённый каталог" : "Каталог OpenRouter")} от {at.ToLocalTime():g}. Найдено {rows.Length}." :
                "Обновите каталог или введите ID модели вручную.");
            if (snapshot.Models.Count > 0) status.Text += " Форматы в каталоге предварительные. Маршрут проверяется отдельно.";
        }

        void Choose()
        {
            if (busy || grid.SelectedItem is not ModelRow { Selectable: true } row) return;
            result = row.Model;
            window.DialogResult = true;
        }

        grid.SelectionChanged += (_, _) => use.IsEnabled = !busy && grid.SelectedItem is ModelRow { Selectable: true };
        use.Click += (_, _) => Choose();
        grid.MouseDoubleClick += (_, _) => Choose();
        search.TextChanged += (_, _) => Render();
        vision.Click += (_, _) => Render();
        reload.Click += async (_, _) =>
        {
            busy = true;
            reload.IsEnabled = search.IsEnabled = vision.IsEnabled = grid.IsEnabled = use.IsEnabled = false;
            status.Text = "Загрузка каталога OpenRouter…";
            try { snapshot = await catalog.RefreshAsync(lifetime.Token); }
            catch (OperationCanceledException) { }
            finally
            {
                busy = false;
                reload.IsEnabled = search.IsEnabled = vision.IsEnabled = grid.IsEnabled = true;
                if (closing) window.Close();
                else Render();
            }
        };
        window.Closing += (_, args) =>
        {
            if (!busy) return;
            args.Cancel = true;
            closing = true;
            lifetime.Cancel();
        };
        Render();
        use.IsEnabled = grid.SelectedItem is ModelRow { Selectable: true };
        window.Loaded += (_, _) => search.Focus();
        window.ShowDialog();
        return result;
    }
}
