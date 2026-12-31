using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class UiFoundationH31Tests
{
    [Fact]
    public void People_split_survives_resize_and_compact_switch() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var view = new PeopleView();
        void Layout(double width)
        {
            view.Measure(new Size(width, 700));
            view.Arrange(new Rect(0, 0, width, 700));
            view.UpdateLayout();
        }
        Layout(900);
        var people = (RowDefinition)view.FindName("PeopleRow");
        var assignments = (RowDefinition)view.FindName("AssignmentsRow");
        people.Height = new GridLength(3, GridUnitType.Star);
        assignments.Height = new GridLength(2, GridUnitType.Star);
        Layout(850);
        Assert.Equal(3, people.Height.Value);
        Layout(420);
        ((System.Windows.Controls.Primitives.ToggleButton)view.FindName("ShowAssignments")).IsChecked = true;
        Assert.Equal(Visibility.Visible, ((DockPanel)view.FindName("AssignmentsPane")).Visibility);
        Layout(900);
        Assert.Equal(3, people.Height.Value);
        Assert.Equal(2, assignments.Height.Value);
        Assert.True(people.ActualHeight > assignments.ActualHeight && assignments.ActualHeight >= 190);
    });

    [Theory]
    [InlineData(ToolbarLabelMode.IconOnly, 1360, 12, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 680, 12, true)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 679, 12, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 680, 16, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 640, 11, true)]
    public void Toolbar_labels_follow_panel_width_and_font(ToolbarLabelMode mode, double width, double font, bool expected) =>
        Assert.Equal(expected, ActionLabels.Show(mode, width, font));

    [Fact]
    public void UiSettings_defaults_to_Compact_and_persists_all_independent_appearance_settings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "docset-h31-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "ui-settings.json");
        try
        {
            var settings = new UiSettings(path);
            Assert.Equal(UiTheme.System, settings.Theme);
            Assert.Equal(25.0, settings.TableRowHeight);
            Assert.Equal(12.0, settings.BaseFontSize);
            Assert.Equal(430.0, settings.InspectorWidth);
            Assert.False(settings.ComfortableRows);
            Assert.True(settings.InspectorCollapsed);
            Assert.False(settings.BackgroundPanelExpanded);
            Assert.Contains("Компактный", settings.FormatAppearanceSummary(), StringComparison.Ordinal);
            Assert.Contains("12 DIP", settings.FormatAppearanceSummary(), StringComparison.Ordinal);
            Assert.DoesNotContain("пт", settings.FormatAppearanceSummary(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Compact", settings.FormatAppearanceSummary(), StringComparison.OrdinalIgnoreCase);

            // Независимые изменения каждой оси
            settings.Theme = UiTheme.Dark;
            settings.TableRowHeight = 22.0;
            settings.BaseFontSize = 14.0;
            settings.InspectorWidth = 520.0;
            settings.InspectorCollapsed = false;
            settings.BackgroundPanelExpanded = true;
            settings.SidebarCollapsed = true;

            // Перезагрузка «после перезапуска»
            var reloaded = new UiSettings(path);
            Assert.Equal(UiTheme.Dark, reloaded.Theme);
            Assert.Equal(22.0, reloaded.TableRowHeight);
            Assert.Equal(14.0, reloaded.BaseFontSize);
            Assert.Equal(520.0, reloaded.InspectorWidth);
            Assert.False(reloaded.ComfortableRows);
            Assert.False(reloaded.InspectorCollapsed);
            Assert.True(reloaded.BackgroundPanelExpanded);
            Assert.True(reloaded.SidebarCollapsed);

            // Нормализация недопустимых значений
            reloaded.TableRowHeight = 29.0;
            Assert.Equal(30.0, reloaded.TableRowHeight);
            Assert.True(reloaded.ComfortableRows);
            reloaded.BaseFontSize = 99.0;
            Assert.Equal(16.0, reloaded.BaseFontSize);
            reloaded.InspectorWidth = 100.0;
            Assert.Equal(UiSettings.MinInspectorWidth, reloaded.InspectorWidth);
            reloaded.InspectorWidth = 1500.0;
            Assert.Equal(UiSettings.MaxInspectorWidth, reloaded.InspectorWidth);

            // Сброс к Компактному
            reloaded.ResetAppearanceToCompact();
            Assert.Equal(UiTheme.System, reloaded.Theme);
            Assert.Equal(25.0, reloaded.TableRowHeight);
            Assert.Equal(12.0, reloaded.BaseFontSize);
            Assert.Equal(430.0, reloaded.InspectorWidth);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UiSettings_preserves_compatibility_with_legacy_ComfortableRows_profile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "docset-h31-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "ui-settings.json");
        try
        {
            File.WriteAllText(path, """{"SidebarCollapsed":true,"Theme":2,"ComfortableRows":true,"LastSection":2}""");
            var migrated = new UiSettings(path);
            Assert.True(migrated.SidebarCollapsed);
            Assert.Equal(UiTheme.Dark, migrated.Theme);
            Assert.Equal(34.0, migrated.TableRowHeight);
            Assert.True(migrated.ComfortableRows);
            Assert.Equal(12.0, migrated.BaseFontSize);
            Assert.Equal(430.0, migrated.InspectorWidth);
            Assert.Equal(ShellSection.Materials, migrated.LastSection);

            // Обратная совместимость записи ComfortableRows
            migrated.ComfortableRows = false;
            Assert.Equal(25.0, migrated.TableRowHeight);
            migrated.ComfortableRows = true;
            Assert.Equal(34.0, migrated.TableRowHeight);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ShellViewModel_tracks_inspector_background_drawer_and_responsive_width() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;

        Assert.False(shell.IsInspectorOpen);
        Assert.False(shell.IsInspectorVisible);
        Assert.False(shell.IsBackgroundTasksOpen);
        Assert.Equal("Нет активных фоновых задач.", shell.BackgroundTaskSummary);

        shell.CreateObject("Объект H31", "ул. Тестовая, 1");
        Assert.True(shell.HasObject);

        shell.ToggleInspectorCommand.Execute(null);
        Assert.True(shell.IsInspectorOpen);
        Assert.True(shell.IsInspectorVisible);

        shell.InspectorWidth = 510;
        Assert.Equal(510, UiSettings.Current.InspectorWidth);
        Assert.False(UiSettings.Current.InspectorCollapsed);

        shell.ToggleInspectorFullscreenCommand.Execute(null);
        Assert.True(shell.IsInspectorFullscreen);

        shell.CloseInspectorCommand.Execute(null);
        Assert.False(shell.IsInspectorOpen);
        Assert.False(shell.IsInspectorFullscreen);
        Assert.True(UiSettings.Current.InspectorCollapsed);

        shell.ToggleBackgroundTasksCommand.Execute(null);
        Assert.True(shell.IsBackgroundTasksOpen);
        Assert.True(UiSettings.Current.BackgroundPanelExpanded);

        shell.SetWindowWidth(820);
        Assert.True(shell.IsSidebarCompact);
        Assert.False(shell.ShowSidebarToggle);
        Assert.False(shell.IsVeryNarrowWindow);
        Assert.True(shell.HideSaveLabel);

        shell.SetWindowWidth(520);
        Assert.True(shell.IsVeryNarrowWindow);
        Assert.True(shell.HideSaveLabel);

        shell.SetWindowWidth(960);
        Assert.False(shell.IsVeryNarrowWindow);
        Assert.False(shell.HideSaveLabel);

        UiSettings.Current.BaseFontSize = 16.0;
        shell.RefreshAppearanceSummary();
        Assert.True(shell.HideSaveLabel);

        UiSettings.Current.BaseFontSize = UiSettings.DefaultBaseFontSize;
        shell.RefreshAppearanceSummary();
        Assert.False(shell.HideSaveLabel);

        shell.SetWindowWidth(1280);
        Assert.False(shell.IsVeryNarrowWindow);
        Assert.False(shell.HideSaveLabel);
        Assert.True(shell.ShowSidebarToggle);
    });

    [Fact]
    public void MainWindow_keeps_all_categories_under_one_menu_and_uses_DIP_font_labels() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект узкого меню", "Адрес");
        var window = new MainWindow { DataContext = harness.Shell };
        try
        {
            var topMenu = (Menu)window.FindName("TopMenuBar");

            Assert.Equal(Visibility.Visible, topMenu.Visibility);
            Assert.True(window.IsCompactMenuMode);
            Assert.Equal(6, Assert.Single(topMenu.Items.OfType<MenuItem>()).Items.Count);

            foreach (double size in UiSettings.AllowedBaseFontSizes)
            {
                var item = EnumerateMenu(topMenu).Single(m => AutomationProperties.GetAutomationId(m) == $"MenuFont{size:0}");
                string header = Assert.IsType<string>(item.Header);
                Assert.Contains($"{size:0} DIP", header, StringComparison.Ordinal);
                Assert.DoesNotContain("пт", header, StringComparison.OrdinalIgnoreCase);
            }

            harness.Shell.SetWindowWidth(520);
            Assert.True(harness.Shell.IsVeryNarrowWindow);
            Assert.True(harness.Shell.HideSaveLabel);
            Assert.True(window.IsCompactMenuMode);
            Assert.Equal(Visibility.Visible, topMenu.Visibility);

            var compactRoot = Assert.Single(topMenu.Items.OfType<MenuItem>());
            Assert.Equal("CompactMenuButton", AutomationProperties.GetAutomationId(compactRoot));
            Assert.Equal(6, compactRoot.Items.OfType<MenuItem>().Count());

            UiSettings.Current.BaseFontSize = 15.0;
            MainWindow.SyncApplicationMenuState(topMenu, UiSettings.Current, harness.Shell);
            Assert.True(EnumerateMenu(topMenu).Single(m => AutomationProperties.GetAutomationId(m) == "MenuFont15").IsChecked);

            harness.Shell.SetWindowWidth(1280);
            Assert.True(window.IsCompactMenuMode);
            Assert.Equal(6, Assert.Single(topMenu.Items.OfType<MenuItem>()).Items.Count);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
    });

    private static void EnsureWpfResources()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.MergedDictionaries.Count == 0)
        {
            foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                });
            }
        }
    }

    [Fact]
    public void Design_system_resources_provide_Compact_defaults_and_full_light_dark_key_parity() => DesktopHarness.Sta(() =>
    {
        var light = LoadDict("Colors.xaml");
        var dark = LoadDict("Colors.Dark.xaml");
        var typography = LoadDict("Typography.xaml");
        var grid = LoadDict("DataGrid.xaml");

        var lightKeys = light.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(k => k).ToArray();
        var darkKeys = dark.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(k => k).ToArray();
        Assert.Equal(lightKeys, darkKeys);
        Assert.Equal(12.0, (double)typography["FontSizeBase"]);
        Assert.Equal(25.0, (double)grid["GridRowHeight"]);
        Assert.Equal(28.0, (double)grid["GridHeaderHeight"]);
    });

    [Fact]
    public void Application_menu_syncs_state_by_stable_ids_without_positional_index_dependency() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект меню", "Адрес");
        harness.Shell.IsSidebarCollapsed = true;
        harness.Shell.IsInspectorOpen = true;
        harness.Shell.IsBackgroundTasksOpen = true;

        var menu = new ContextMenu();
        var view = Menu("MenuCategoryView", "Вид");
        var theme = Menu("MenuViewTheme", "Тема");
        theme.Items.Add(Menu("MenuThemeSystem", "Системная (как в Windows)", "System", checkable: true));
        theme.Items.Add(Menu("MenuThemeLight", "Светлая", "Light", checkable: true));
        theme.Items.Add(Menu("MenuThemeDark", "Тёмная", "Dark", checkable: true));
        var density = Menu("MenuViewDensity", "Плотность таблиц");
        density.Items.Add(Menu("MenuDensity22", "Сверхплотный (22 DIP)", "22", checkable: true));
        density.Items.Add(Menu("MenuDensity25", "Компактный (25 DIP)", "25", checkable: true));
        density.Items.Add(Menu("MenuDensity30", "Комфортный (30 DIP)", "30", checkable: true));
        density.Items.Add(Menu("MenuDensity34", "Увеличенный (34 DIP)", "34", checkable: true));
        var font = Menu("MenuViewFontSize", "Размер текста");
        font.Items.Add(Menu("MenuFont11", "11 DIP (мелкий)", "11", checkable: true));
        font.Items.Add(Menu("MenuFont12", "12 DIP (Компактный)", "12", checkable: true));
        font.Items.Add(Menu("MenuFont13", "13 DIP (стандартный)", "13", checkable: true));
        font.Items.Add(Menu("MenuFont14", "14 DIP (крупный)", "14", checkable: true));
        view.Items.Add(theme);
        view.Items.Add(density);
        view.Items.Add(font);
        view.Items.Add(Menu("MenuViewSidebar", "Свернуть навигацию", checkable: true));
        view.Items.Add(Menu("MenuViewInspector", "Правый инспектор", checkable: true));
        view.Items.Add(Menu("MenuViewBackgroundTasks", "Панель фоновых задач", checkable: true));
        // Помещаем "Вид" не на позицию 0 — проверяем отсутствие индексной зависимости
        menu.Items.Add(Menu("MenuCategoryFile", "Файл"));
        menu.Items.Add(Menu("MenuCategoryEdit", "Правка"));
        menu.Items.Add(view);

        UiSettings.Current.Theme = UiTheme.Dark;
        UiSettings.Current.TableRowHeight = 30.0;
        UiSettings.Current.BaseFontSize = 13.0;

        MainWindow.SyncApplicationMenuState(menu, UiSettings.Current, harness.Shell);
        var byId = EnumerateMenu(menu).ToDictionary(AutomationProperties.GetAutomationId);
        Assert.True(byId["MenuThemeDark"].IsChecked);
        Assert.False(byId["MenuThemeLight"].IsChecked);
        Assert.True(byId["MenuDensity30"].IsChecked);
        Assert.False(byId["MenuDensity25"].IsChecked);
        Assert.True(byId["MenuFont13"].IsChecked);
        Assert.False(byId["MenuFont12"].IsChecked);
        Assert.True(byId["MenuViewSidebar"].IsChecked);
        Assert.True(byId["MenuViewInspector"].IsChecked);
        Assert.True(byId["MenuViewBackgroundTasks"].IsChecked);
    });

    [Fact]
    public void Reusable_H31_controls_behave_consistently_on_STA_thread() => DesktopHarness.Sta(() =>
    {
        // 1. StatusBadge
        var badge = new StatusBadge { Text = "Готов", Tone = StatusTone.Ready };
        Assert.Equal(Visibility.Visible, badge.Visibility);
        Assert.Equal("Готов", AutomationProperties.GetName(badge));
        badge.Text = "";
        Assert.Equal(Visibility.Collapsed, badge.Visibility);

        // 2. EmptyStateView
        bool invoked = false;
        var empty = new EmptyStateView
        {
            Title = "Нет записей",
            Description = "Добавьте первую запись",
            ActionText = "Добавить",
            ActionCommand = new RelayCommand(() => invoked = true),
        };
        var actionBtn = FindLogical<Button>(empty).Single();
        Assert.Equal(Visibility.Visible, actionBtn.Visibility);
        actionBtn.Command!.Execute(null);
        Assert.True(invoked);

        // 3. BatchActionBar
        bool cleared = false;
        var batch = new BatchActionBar { ClearSelectionCommand = new RelayCommand(() => cleared = true) };
        Assert.Equal(Visibility.Collapsed, batch.Visibility);
        batch.SelectionCount = 3;
        Assert.Equal(Visibility.Visible, batch.Visibility);
        var clearBtn = FindLogical<Button>(batch).Single();
        clearBtn.Command!.Execute(null);
        Assert.True(cleared);

        // 4. CompactToolbar
        var overflow = new ContextMenu();
        overflow.Items.Add(new MenuItem { Header = "Экспорт…" });
        var toolbar = new CompactToolbar { PrimaryContent = new TextBlock { Text = "Команды" }, OverflowMenu = overflow };
        var overflowBtn = FindLogical<Button>(toolbar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "ToolbarOverflowButton");
        Assert.Equal(Visibility.Visible, overflowBtn.Visibility);

        // 5. CollapsibleSection
        var section = new CollapsibleSection
        {
            SectionTag = "п. 1",
            Title = "Работы",
            SummaryText = "Монтаж трубопроводов ХВС",
            Severity = SectionSeverity.Warning,
            IsExpanded = false,
            BodyContent = new TextBlock { Text = "Поля формы" },
        };
        var summaryBtn = FindLogical<Button>(section)
            .Single(b => AutomationProperties.GetAutomationId(b) == "SectionSummaryButton");
        Assert.Equal(Visibility.Visible, summaryBtn.Visibility);
        summaryBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(section.IsExpanded);
        Assert.Equal(Visibility.Collapsed, summaryBtn.Visibility);

        // 6. ContextInspectorPane
        bool fullscreenToggled = false;
        bool closed = false;
        var inspector = new ContextInspectorPane
        {
            Title = "Инспектор",
            Subtitle = "Подзаголовок",
            ToggleFullscreenCommand = new RelayCommand(() => fullscreenToggled = true),
            CloseCommand = new RelayCommand(() => closed = true),
        };
        var fsBtn = FindLogical<Button>(inspector)
            .Single(b => AutomationProperties.GetAutomationId(b) == "InspectorFullscreenButton");
        var closeBtn = FindLogical<Button>(inspector)
            .Single(b => AutomationProperties.GetAutomationId(b) == "InspectorCloseButton");
        fsBtn.Command!.Execute(null);
        closeBtn.Command!.Execute(null);
        Assert.True(fullscreenToggled);
        Assert.True(closed);

        // 7. ShellStatusBar
        var statusBar = new ShellStatusBar
        {
            StatusText = "Сохранено",
            DraftStatusText = "Черновик актуален",
            ActiveTaskCount = 2,
            IsTasksDrawerOpen = false,
        };
        var drawer = FindLogical<Border>(statusBar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "BackgroundTasksDrawer");
        Assert.Equal(Visibility.Collapsed, drawer.Visibility);
        statusBar.IsTasksDrawerOpen = true;
        Assert.Equal(Visibility.Visible, drawer.Visibility);
        Assert.Contains(FindLogical<TextBlock>(statusBar),
            t => AutomationProperties.GetAutomationId(t) == "DraftStatus" && t.Text == "Черновик актуален");

        // 8. DialogShell
        var layout = DialogShell.BuildLayout("Заголовок", "Описание", new TextBlock { Text = "Тело" }, [new Button { Content = "Готово" }]);
        Assert.Equal(3, layout.Children.Count);
    });

    private static MenuItem Menu(string id, string header, string? tag = null, bool checkable = false)
    {
        var item = new MenuItem { Header = header, Tag = tag, IsCheckable = checkable };
        AutomationProperties.SetAutomationId(item, id);
        return item;
    }

    private static ResourceDictionary LoadDict(string fileName) =>
        (ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri($"/DocSet.Desktop;component/Resources/{fileName}", UriKind.Relative));

    private static IEnumerable<T> FindLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object? child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            if (dep is T match) yield return match;
            foreach (var nested in FindLogical<T>(dep)) yield return nested;
        }
    }

    private static IEnumerable<MenuItem> EnumerateMenu(ItemsControl root)
    {
        foreach (var item in root.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (var child in EnumerateMenu(item))
                yield return child;
        }
    }
}
