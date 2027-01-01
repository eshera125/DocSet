using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DocSet.Application.Acts;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class UiFoundationH31Tests
{
    [Fact]
    public void Sidebar_preserves_navigation_and_preference_across_width_changes() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        shell.CreateObject("Объект навигации", "Адрес");
        var group = Assert.Single(shell.ObjectGroups);
        group.IsExpanded = false;
        shell.Section = ShellSection.People;
        shell.SetWindowWidth(900);
        Assert.False(shell.IsSidebarCompact);

        shell.SetWindowWidth(899);
        Assert.True(shell.IsSidebarCompact);
        Assert.False(UiSettings.Current.SidebarCollapsed);
        Assert.False(shell.ShowSidebarToggle);
        shell.SetWindowWidth(900);
        Assert.False(shell.IsSidebarCompact);
        Assert.True(shell.ShowSidebarToggle);

        shell.ToggleSidebarCommand.Execute(null);
        Assert.True(shell.IsSidebarCompact);
        Assert.True(new UiSettings(Path.Combine(harness.Root, "ui-settings.json")).SidebarCollapsed);
        shell.SetWindowWidth(899);
        shell.SetWindowWidth(900);
        Assert.True(shell.IsSidebarCompact);
        Assert.Equal(ShellSection.People, shell.Section);
        Assert.Same(group, Assert.Single(shell.ObjectGroups));
        Assert.False(group.IsExpanded);
        shell.ToggleSidebarCommand.Execute(null);
        Assert.False(shell.IsSidebarCompact);
        Assert.False(new UiSettings(Path.Combine(harness.Root, "ui-settings.json")).SidebarCollapsed);
    });

    [Fact]
    public void Navigation_rail_remains_present_without_an_object() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        var window = new MainWindow { DataContext = harness.Shell };
        try
        {
            var rail = (Border)window.FindName("NavigationRail");
            Assert.False(harness.Shell.HasObject);
            Assert.Equal(Visibility.Visible, rail.Visibility);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
    });

    [Fact]
    public void People_split_survives_resize_and_compact_switch() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var view = new PeopleView();
        void Layout(double width, double height = 700)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
        }
        Layout(900);
        var people = (RowDefinition)view.FindName("PeopleRow");
        var assignments = (RowDefinition)view.FindName("AssignmentsRow");
        var splitter = (GridSplitter)view.FindName("PeopleSplitter");
        void Drag(double delta)
        {
            splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            splitter.RaiseEvent(new DragDeltaEventArgs(0, delta) { RoutedEvent = Thumb.DragDeltaEvent });
            splitter.RaiseEvent(new DragCompletedEventArgs(0, delta, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Layout(900);
        }
        double initial = people.ActualHeight;
        Drag(40);
        Assert.True(people.ActualHeight > initial);
        Drag(-80);
        Assert.True(people.ActualHeight < initial);
        Drag(-2000);
        Assert.InRange(people.ActualHeight, 159, 161);
        Drag(2000);
        Assert.InRange(assignments.ActualHeight, 189, 191);
        Drag(-50);
        var draggedPeopleHeight = people.Height;
        var draggedAssignmentsHeight = assignments.Height;
        Layout(420);
        Layout(900);
        Assert.Equal(draggedPeopleHeight, people.Height);
        Assert.Equal(draggedAssignmentsHeight, assignments.Height);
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
        Assert.Equal(160, people.MinHeight);
        Assert.Equal(190, assignments.MinHeight);
        Assert.Equal(GridResizeBehavior.PreviousAndNext, splitter.ResizeBehavior);
        Assert.Equal(2, Grid.GetRow(splitter));
        Assert.Equal(3, Grid.GetRow((DockPanel)view.FindName("AssignmentsPane")));
        people.Height = new GridLength(2, GridUnitType.Star);
        assignments.Height = new GridLength(3, GridUnitType.Star);
        Layout(850);
        Assert.True(assignments.ActualHeight > people.ActualHeight && people.ActualHeight >= 160);
        Layout(850, 500);
        Assert.Equal(Visibility.Visible, ((DockPanel)view.FindName("AssignmentsPane")).Visibility);
        ((System.Windows.Controls.Primitives.ToggleButton)view.FindName("ShowAssignments")).IsChecked = false;
        Assert.Equal(Visibility.Visible, ((RecordGridView)view.FindName("PersonRows")).Visibility);
        Layout(850);
        Assert.Equal(2, people.Height.Value);
        Assert.Equal(3, assignments.Height.Value);
    });

    [Fact]
    public void Inspector_section_matrix_preserves_width() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        shell.CreateObject("Объект инспектора", "Адрес");
        shell.InspectorWidth = 510;
        shell.IsInspectorOpen = true;
        foreach (var section in Enum.GetValues<ShellSection>())
        {
            shell.Section = section;
            Assert.Equal(section is ShellSection.Object or ShellSection.Schemes, shell.IsShellInspectorVisible);
            Assert.True(shell.IsInspectorOpen);
            Assert.Equal(510, shell.InspectorWidth);
        }
        shell.SetWindowWidth(420);
        Assert.Equal(510, shell.InspectorWidth);
        shell.SetWindowWidth(1360);
        Assert.Equal(510, shell.InspectorWidth);
    });

    [Theory]
    [InlineData(ToolbarLabelMode.IconOnly, 1360, 12, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 680, 12, true)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 679, 12, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 680, 16, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 906, 16, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 907, 16, true)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 460, 12, false)]
    [InlineData(ToolbarLabelMode.IconAndLabel, 640, 11, true)]
    public void Toolbar_labels_follow_panel_width_and_font(ToolbarLabelMode mode, double width, double font, bool expected) =>
        Assert.Equal(expected, ActionLabels.Show(mode, width, font));

    [Fact]
    public void Action_label_scope_resolves_nearest_panel_and_effective_visibility() => DesktopHarness.Sta(() =>
    {
        var previousSettings = UiSettings.Current;
        try
        {
            using var harness = new DesktopHarness();
            var settings = UiSettings.Current;
            static void Layout(FrameworkElement host, double width)
            {
                host.Measure(new Size(width, 100));
                host.Arrange(new Rect(0, 0, width, 100));
                host.UpdateLayout();
            }
            var root = new Border();
            var inner = new StackPanel { Width = 500 };
            var button = new Button();
            inner.Children.Add(button);
            root.Child = inner;
            var host = new Grid { Width = 1000 };
            host.Children.Add(root);
            Layout(host, 1000);
            ActionLabels.Track(root);
            ActionLabels.SetScope(inner, true);
            root.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            inner.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Layout(host, 1000);

            Assert.Same(inner, ActionLabels.FindScope(button));
            var outerChild = new Border();
            var outerTracked = new Border { Child = outerChild };
            ActionLabels.Track(outerTracked);
            Assert.Null(ActionLabels.FindScope(outerChild));
            ActionLabels.SetScope(outerTracked, true);
            Assert.Same(outerTracked, ActionLabels.FindScope(outerChild));
            settings.ToolbarLabelMode = ToolbarLabelMode.IconAndLabel;
            settings.BaseFontSize = UiSettings.DefaultBaseFontSize;
            Layout(host, 1000);
            Assert.Equal(Visibility.Collapsed, ActionLabels.GetEffectiveLabels(button));

            inner.Width = 700;
            Layout(host, 1000);
            Assert.Equal(Visibility.Visible, ActionLabels.GetEffectiveLabels(button));

            settings.ToolbarLabelMode = ToolbarLabelMode.IconOnly;
            Layout(host, 1000);
            Assert.Equal(Visibility.Collapsed, ActionLabels.GetEffectiveLabels(button));

            settings.ToolbarLabelMode = ToolbarLabelMode.IconAndLabel;
            settings.BaseFontSize = 16;
            Layout(host, 1000);
            Assert.Equal(Visibility.Collapsed, ActionLabels.GetEffectiveLabels(button));
            inner.Width = 910;
            Layout(host, 1000);
            Assert.Equal(Visibility.Visible, ActionLabels.GetEffectiveLabels(button));

            inner.Visibility = Visibility.Collapsed;
            Layout(host, 1000);
            inner.Width = 500;
            Layout(host, 1000);
            inner.Visibility = Visibility.Visible;
            Layout(host, 1000);
            Assert.Equal(Visibility.Collapsed, ActionLabels.GetEffectiveLabels(button));
            inner.Width = 910;
            Layout(host, 1000);
            Assert.Equal(Visibility.Visible, ActionLabels.GetEffectiveLabels(button));

            var rootWithoutPanel = new Border();
            rootWithoutPanel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Null(ActionLabels.FindScope(rootWithoutPanel));
            Assert.Equal(DependencyProperty.UnsetValue, rootWithoutPanel.ReadLocalValue(ActionLabels.LabelsProperty));
            Assert.Null(ActionLabels.FindScope(new Button()));
        }
        finally
        {
            UiSettings.Current = previousSettings;
        }
    });

    [Fact]
    public void Action_labels_are_owned_by_scoped_panels_only()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..");
        foreach (string relative in new[]
        {
            "src/DocSet.Desktop/Views/ObjectCardView.xaml.cs",
            "src/DocSet.Desktop/Views/ActsView.xaml.cs",
            "src/DocSet.Desktop/Views/MaterialsView.xaml.cs",
            "src/DocSet.Desktop/Views/RecordGridView.xaml.cs",
            "src/DocSet.Desktop/Views/ActEditorView.xaml.cs",
            "src/DocSet.Desktop/Views/MaterialInspectorView.xaml.cs",
            "src/DocSet.Desktop/Views/SchemesView.xaml.cs",
            "src/DocSet.Desktop/Views/SectionView.xaml.cs",
            "src/DocSet.Desktop/Views/PeopleView.xaml.cs",
            "src/DocSet.Desktop/Controls/InlineFindReplaceBar.xaml.cs",
        })
        {
            string source = File.ReadAllText(Path.Combine(root, relative));
            Assert.DoesNotContain("ActionLabels.Track(this)", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Action_labels_unsubscribe_on_unload_and_dispatcher_shutdown()
    {
        var previousSettings = UiSettings.Current;
        try
        {
            DesktopHarness.Sta(() =>
            {
                using var harness = new DesktopHarness();
                var settings = UiSettings.Current;
                bool original = settings.InspectorCollapsed;
                var panel = new Border();
                ActionLabels.Track(panel);
                panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                UiSettings.Current = new UiSettings(Path.Combine(harness.Root, "other-ui-settings.json"));
                panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                ActionLabels.SetLabels(panel, Visibility.Visible);
                settings.InspectorCollapsed = !original;
                Assert.Equal(Visibility.Visible, ActionLabels.GetLabels(panel));

                UiSettings.Current = settings;
                panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                ActionLabels.SetLabels(panel, Visibility.Visible);
                settings.InspectorCollapsed = original;
                Assert.Equal(Visibility.Collapsed, ActionLabels.GetLabels(panel));

                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                DesktopHarness.Sta(() => settings.InspectorCollapsed = !original);
                GC.KeepAlive(panel);
            });
        }
        finally
        {
            UiSettings.Current = previousSettings;
        }
    }

    [Fact]
    public void Act_editor_remove_buttons_expose_accessible_names()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..");
        string source = File.ReadAllText(Path.Combine(root, "src/DocSet.Desktop/Views/ActEditorView.xaml"));
        const string style = "Style=\"{StaticResource RemoveButton}\"";
        const string accessibleName = "AutomationProperties.Name=\"{Binding ToolTip, RelativeSource={RelativeSource Self}}\"";
        int count = 0;
        for (int index = source.IndexOf(style, StringComparison.Ordinal); index >= 0;
             index = source.IndexOf(style, index + style.Length, StringComparison.Ordinal))
        {
            int tagStart = source.LastIndexOf("<Button", index, StringComparison.Ordinal);
            int tagEnd = source.IndexOf('>', index);
            Assert.True(tagStart >= 0 && tagEnd > tagStart);
            string tag = source[tagStart..(tagEnd + 1)];
            Assert.Contains(accessibleName, tag, StringComparison.Ordinal);
            count++;
        }
        Assert.Equal(5, count);
        Assert.Contains("<Setter Property=\"ToolTip\" Value=\"Убрать из акта (библиотека не меняется)\" />", source, StringComparison.Ordinal);
    }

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
            Assert.Equal("Компактный · 25 DIP · 9 пт (12 DIP)", settings.FormatAppearanceSummary());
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
    public void UiSettings_formats_all_font_sizes_in_points_with_DIP_in_parentheses()
    {
        Assert.Equal("8,25 пт (11 DIP)", UiSettings.FormatFontSize(11.0));
        Assert.Equal("9 пт (12 DIP)", UiSettings.FormatFontSize(12.0));
        Assert.Equal("9,75 пт (13 DIP)", UiSettings.FormatFontSize(13.0));
        Assert.Equal("10,5 пт (14 DIP)", UiSettings.FormatFontSize(14.0));
        Assert.Equal("11,25 пт (15 DIP)", UiSettings.FormatFontSize(15.0));
        Assert.Equal("12 пт (16 DIP)", UiSettings.FormatFontSize(16.0));
        Assert.Equal("12 пт (16 DIP)", UiSettings.FormatFontSize(99.0));
        Assert.Equal("9 пт (12 DIP)", UiSettings.FormatFontSize(double.NaN));

        foreach (double size in UiSettings.AllowedBaseFontSizes)
        {
            string formatted = UiSettings.FormatFontSize(size);
            string label = UiSettings.FontSizeLabel(size);
            Assert.StartsWith(formatted, label, StringComparison.Ordinal);
            Assert.Contains($"({size:0} DIP)", formatted, StringComparison.Ordinal);
            Assert.True(formatted.IndexOf("пт", StringComparison.Ordinal) <
                formatted.IndexOf("DIP", StringComparison.Ordinal), formatted);
        }
    }

    [Fact]
    public void Appearance_settings_surfaces_share_the_single_font_size_formatter()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..");
        foreach (string relative in new[]
        {
            "src/DocSet.Desktop/Views/AppearanceSettingsDialog.cs",
            "src/DocSet.Desktop/Views/SettingsCenterWindow.cs",
        })
        {
            string source = File.ReadAllText(Path.Combine(root, relative));
            Assert.Contains("UiSettings.FontSizeLabel(value)", source, StringComparison.Ordinal);
            Assert.Contains("12 DIP = 9 пт, 16 DIP = 12 пт", source, StringComparison.Ordinal);
            foreach (double size in UiSettings.AllowedBaseFontSizes)
                Assert.DoesNotContain($"{size:0} DIP (", source, StringComparison.Ordinal);
        }
        string menuSource = File.ReadAllText(Path.Combine(root, "src/DocSet.Desktop/MainWindow.xaml"));
        foreach (double size in UiSettings.AllowedBaseFontSizes)
            Assert.DoesNotContain($"{size:0} DIP (", menuSource, StringComparison.Ordinal);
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
    public void Shell_inspector_notifications_observe_synchronized_settings() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        int notifications = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(shell.IsInspectorOpen) or nameof(shell.IsInspectorVisible) or nameof(shell.InspectorWidth))
            {
                Assert.Equal(!shell.IsInspectorOpen, UiSettings.Current.InspectorCollapsed);
                Assert.Equal(shell.InspectorWidth, UiSettings.Current.InspectorWidth);
                notifications++;
            }
        };
        shell.IsInspectorOpen = true;
        shell.InspectorWidth = 510;
        shell.IsInspectorOpen = false;
        Assert.True(notifications >= 5);
    });

    [Fact]
    public void ShellViewModel_tracks_inspector_background_drawer_and_responsive_width() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;

        Assert.False(shell.IsInspectorOpen);
        Assert.False(shell.IsInspectorVisible);
        Assert.False(shell.IsBackgroundTasksOpen);
        Assert.Equal("", shell.BackgroundTaskSummary);
        Assert.Equal("", shell.ActiveTaskDetails);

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

        shell.SetWindowWidth(460);
        Assert.True(shell.IsSidebarCompact);
        Assert.False(shell.ShowSidebarToggle);
        Assert.True(shell.IsVeryNarrowWindow);
        Assert.True(shell.HideSaveLabel);
        Assert.Equal(100.0, shell.PickerWidth);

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
    public void Background_task_row_binds_string_tooltip_and_refreshes_when_finished() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        var task = harness.Shell.StartBackgroundTask("Тест", "Название", "Подробность", () => { }, isModal: true);
        harness.Shell.IsBackgroundTasksOpen = true;
        var window = new MainWindow { DataContext = harness.Shell, Width = 1360, Height = 800 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var list = ExcelGridController.FindVisualChildren<ItemsControl>(window)
                .Single(c => AutomationProperties.GetAutomationId(c) == "BackgroundTasksList");
            var row = ExcelGridController.FindVisualChildren<Border>(list)
                .Single(b => ReferenceEquals(b.DataContext, task) && b.ToolTip is string);
            Assert.Equal($"{task.TimeLabel} · {task.ExecutionLabel}", Assert.IsType<string>(row.ToolTip));
            var texts = ExcelGridController.FindVisualChildren<TextBlock>(row).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
            Assert.Contains(task.Title, texts);
            Assert.Contains(task.Detail, texts);
            Assert.Contains(task.StateLabel, texts);
            Assert.DoesNotContain(task.TimeLabel, texts);
            Assert.DoesNotContain(task.ExecutionLabel, texts);
            Assert.Contains(ExcelGridController.FindVisualChildren<Button>(row),
                b => b.IsVisible && Equals(b.Content, "Остановить") && ReferenceEquals(b.Command, task.CancelCommand));
            bool notified = false;
            task.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(BackgroundTaskItem.TooltipLabel);
            string startedTooltip = Assert.IsType<string>(row.ToolTip);
            Thread.Sleep(1100);
            harness.Shell.FinishBackgroundTask(task, BackgroundTaskState.Completed, "Готово");
            window.UpdateLayout();
            Assert.True(notified);
            Assert.NotEqual(task.StartedAt.ToLocalTime().ToString("HH:mm:ss"), task.TimeLabel);
            Assert.NotEqual(startedTooltip, Assert.IsType<string>(row.ToolTip));
            Assert.Equal($"{task.TimeLabel} · {task.ExecutionLabel}", Assert.IsType<string>(row.ToolTip));
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
    });

    [Fact]
    public void Title_bar_controls_fit_and_sidebar_toggle_is_hidden_at_460() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект верхней строки", "Адрес");
        harness.Shell.SetWindowWidth(460);
        var window = new MainWindow { DataContext = harness.Shell, Width = 460, Height = 700 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var bar = (Border)window.FindName("TitleBar");
            Assert.Equal(new Thickness(0), bar.Padding);
            var titleLayout = Assert.IsType<DockPanel>(bar.Child);
            var leftGroup = Assert.IsType<StackPanel>(titleLayout.Children[2]);
            Assert.Equal(new Thickness(6, 0, 0, 0), leftGroup.Margin);
            var toggle = ExcelGridController.FindVisualChildren<Control>(bar)
                .Single(control => AutomationProperties.GetAutomationId(control) == "ToggleSidebarButton");
            Assert.False(harness.Shell.ShowSidebarToggle);
            Assert.False(toggle.IsVisible);

            var controls = ExcelGridController.FindVisualChildren<Control>(bar)
                .Where(control => control.IsVisible && control is ButtonBase or MenuItem).ToArray();
            Assert.Equal(10, controls.Length);
            Assert.All(controls, control =>
            {
                var bounds = control.TransformToAncestor(bar).TransformBounds(new Rect(control.RenderSize));
                Assert.True(bounds.Width > 0 && bounds.Height > 0 &&
                    new Rect(bar.RenderSize).Contains(bounds),
                    $"{AutomationProperties.GetAutomationId(control) ?? control.GetType().Name}: {bounds} вне {bar.RenderSize}");
            });
            var globalSearch = controls.Single(control =>
                AutomationProperties.GetAutomationId(control) == "GlobalSearchTrigger");
            Assert.IsType<SolidColorBrush>(globalSearch.Background);

            foreach (double width in new[] { 420d, 460d, 680d, 1360d })
            {
                window.Width = width;
                harness.Shell.SetWindowWidth(width);
                window.UpdateLayout();
                var visibleControls = ExcelGridController.FindVisualChildren<Control>(bar)
                    .Where(control => control.IsVisible && control is ButtonBase or MenuItem).ToArray();
                Assert.Equal(harness.Shell.ShowSidebarToggle ? 11 : 10, visibleControls.Length);
                Assert.Contains(visibleControls, control => AutomationProperties.GetName(control) == "Свернуть");
                Assert.Contains(visibleControls, control => AutomationProperties.GetName(control) == "Развернуть");
                Assert.Contains(visibleControls, control => AutomationProperties.GetName(control) == "Закрыть");
                Assert.All(visibleControls, control =>
                {
                    var bounds = control.TransformToAncestor(bar).TransformBounds(new Rect(control.RenderSize));
                    Assert.True(bounds.Width > 0 && bounds.Height > 0 &&
                        new Rect(bar.RenderSize).Contains(bounds),
                        $"{width}: {AutomationProperties.GetAutomationId(control) ?? control.GetType().Name}: {bounds} вне {bar.RenderSize}");
                });
                for (int i = 0; i < visibleControls.Length; i++)
                {
                    var first = visibleControls[i].TransformToAncestor(bar)
                        .TransformBounds(new Rect(visibleControls[i].RenderSize));
                    for (int j = i + 1; j < visibleControls.Length; j++)
                    {
                        var second = visibleControls[j].TransformToAncestor(bar)
                            .TransformBounds(new Rect(visibleControls[j].RenderSize));
                        Assert.False(first.Left < second.Right && second.Left < first.Right &&
                            first.Top < second.Bottom && second.Top < first.Bottom,
                            $"{width}: {first} перекрывает {second}");
                    }
                }
            }

            harness.Shell.SetWindowWidth(1280);
            window.UpdateLayout();
            Assert.True(harness.Shell.ShowSidebarToggle);
            Assert.True(toggle.IsVisible);
            Assert.Equal(11, ExcelGridController.FindVisualChildren<Control>(bar)
                .Count(control => control.IsVisible && control is ButtonBase or MenuItem));
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
    });

    [Fact]
    public void MainWindow_keeps_all_categories_under_one_menu_and_uses_point_font_labels() => DesktopHarness.Sta(() =>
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
                Assert.Equal(UiSettings.FontSizeLabel(size), header);
                Assert.StartsWith(UiSettings.FormatFontSize(size), header, StringComparison.Ordinal);
                Assert.True(header.IndexOf("пт", StringComparison.Ordinal) <
                    header.IndexOf("DIP", StringComparison.Ordinal), header);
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
        font.Items.Add(Menu("MenuFont11", UiSettings.FontSizeLabel(11.0), "11", checkable: true));
        font.Items.Add(Menu("MenuFont12", UiSettings.FontSizeLabel(12.0), "12", checkable: true));
        font.Items.Add(Menu("MenuFont13", UiSettings.FontSizeLabel(13.0), "13", checkable: true));
        font.Items.Add(Menu("MenuFont14", UiSettings.FontSizeLabel(14.0), "14", checkable: true));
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
        foreach (var section in Enum.GetValues<ShellSection>())
        {
            harness.Shell.Section = section;
            MainWindow.SyncApplicationMenuState(menu, UiSettings.Current, harness.Shell);
            Assert.Equal(section is ShellSection.Object or ShellSection.Schemes or ShellSection.Materials,
                byId["MenuViewInspector"].IsEnabled);
            Assert.Equal(section is ShellSection.Object or ShellSection.Schemes, byId["MenuViewInspector"].IsChecked);
            Assert.True(harness.Shell.IsInspectorOpen);
        }
        harness.Shell.Section = ShellSection.Materials;
        harness.Shell.Materials.IsSelectedDocumentsTableMode = true;
        MainWindow.SyncApplicationMenuState(menu, UiSettings.Current, harness.Shell);
        Assert.False(byId["MenuViewInspector"].IsEnabled);
        harness.Shell.Materials.IsSelectedDocumentsTableMode = false;
        MainWindow.SyncApplicationMenuState(menu, UiSettings.Current, harness.Shell);
        Assert.True(byId["MenuViewInspector"].IsEnabled);
        Assert.True(harness.Shell.IsInspectorOpen);
    });

    [Theory]
    [InlineData(420)]
    [InlineData(1360)]
    public void Acts_inspector_menu_requires_selection_and_tracks_panel_visibility(double width) => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        shell.CreateObject("Объект актов", "Адрес");
        shell.IsInspectorOpen = true;
        shell.Section = ShellSection.Acts;
        var window = new MainWindow { DataContext = shell, Width = width, Height = 700 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var topMenu = (Menu)window.FindName("TopMenuBar");
            var menu = EnumerateMenu(topMenu).Single(m => AutomationProperties.GetAutomationId(m) == "MenuViewInspector");
            var panel = (FrameworkElement)window.ActsView.FindName("DetailsPanel");
            void OpenMenu() => topMenu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
            void ClickMenu() => menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Assert.Empty(shell.Acts.Editor.Rows);
            bool collapsed = UiSettings.Current.InspectorCollapsed;
            OpenMenu();
            Assert.False(menu.IsEnabled);
            Assert.False(menu.IsChecked);
            ClickMenu();
            Assert.Equal(collapsed, UiSettings.Current.InspectorCollapsed);

            var row = new ActRow();
            shell.Acts.LoadRows([row]);
            shell.Acts.SelectRow(row);
            window.UpdateLayout();
            OpenMenu();
            Assert.True(menu.IsEnabled);
            Assert.Equal(panel.IsVisible, menu.IsChecked);
            if (width >= 860)
            {
                window.ActsView.ToggleInspectorFullscreen();
                window.UpdateLayout();
                OpenMenu();
                Assert.True(panel.IsVisible);
                Assert.True(menu.IsChecked);
                window.ActsView.ToggleInspectorFullscreen();
                window.UpdateLayout();
            }
            ClickMenu();
            window.UpdateLayout();
            OpenMenu();
            Assert.Equal(panel.IsVisible, menu.IsChecked);
            Assert.NotEqual(width >= 860, panel.IsVisible);

            shell.Acts.SelectRow(null);
            window.UpdateLayout();
            collapsed = UiSettings.Current.InspectorCollapsed;
            OpenMenu();
            Assert.False(menu.IsEnabled);
            Assert.False(menu.IsChecked);
            ClickMenu();
            Assert.Equal(collapsed, UiSettings.Current.InspectorCollapsed);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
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
            ActiveTaskSummary = "Проверка актов…",
            ActiveTaskDetails = "Пакетный выпуск: Проверка актов…\nРаспознавание: Лист 2 из 5",
            IsTasksDrawerOpen = false,
        };
        var drawer = FindLogical<Border>(statusBar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "BackgroundTasksDrawer");
        var tasksToggle = FindLogical<ToggleButton>(statusBar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "BackgroundTasksToggle");
        Assert.Equal(Visibility.Visible, tasksToggle.Visibility);
        Assert.Equal(Visibility.Collapsed, drawer.Visibility);
        string tooltip = Assert.IsType<string>(tasksToggle.ToolTip);
        Assert.Contains("Пакетный выпуск: Проверка актов…", tooltip);
        Assert.Contains("Распознавание: Лист 2 из 5", tooltip);
        tasksToggle.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
        {
            RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent,
        });
        Assert.False(statusBar.IsTasksDrawerOpen);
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
