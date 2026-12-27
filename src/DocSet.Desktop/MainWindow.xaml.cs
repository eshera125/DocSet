using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;

namespace DocSet.Desktop;

public partial class MainWindow : Window
{
    private readonly List<Task> _recognitionRetention = [];
    private readonly MenuItem[] _topMenuCategories;
    private readonly MenuItem _compactMenuRoot;
    private readonly Style? _topBarMenuItemStyle;
    private Func<string, bool>? _confirmDeleteHandler;
    private bool _compactMenuActive;
    private void OnOpenSettings(object sender, RoutedEventArgs e)
        => OpenSettingsCenter(SettingsSection.General);

    private void OnAiSettings(object sender, RoutedEventArgs e)
        => OpenSettingsCenter(SettingsSection.Recognition, expandAiFinance: true, expandAiData: true);

    private void OnAutomaticRecognitionSettings(object sender, RoutedEventArgs e)
        => OpenSettingsCenter(SettingsSection.Recognition);

    private void OnAiTesting(object sender, RoutedEventArgs e) => Recognition.AiTestingDialog.Show(this);

    private void OnAppearanceSettings(object sender, RoutedEventArgs e)
        => OpenSettingsCenter(SettingsSection.Appearance);

    private void OnOpenRecognitionWorkspace(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel { Acts.Data: { } data } shell)
        {
            shell.CommitVisibleRecords?.Invoke();
            if (Recognition.RecognitionDialog.Show(this, data, shell: shell))
            {
                shell.Materials.InvalidateRecognitionCache();
                shell.Materials.Inspector.Refresh();
            }
        }
    }

    internal void OpenSettingsCenter(SettingsSection initialSection = SettingsSection.General,
        bool expandAiFinance = false, bool expandAiData = false)
    {
        var shell = DataContext as ShellViewModel;
        var actions = new SettingsCenterActions(
            ApplyAppearance: ApplyAppearanceAndSyncShell,
            ChooseWorkspace: () => OnChooseWorkspace(this, new RoutedEventArgs()),
            ReviewDrafts: () => OnReviewDrafts(this, new RoutedEventArgs()),
            BackupWorkspace: () => OnBackupWorkspace(this, new RoutedEventArgs()),
            RestoreWorkspace: () => OnRestoreWorkspace(this, new RoutedEventArgs()),
            OpenTrash: () => OnTrash(this, new RoutedEventArgs()),
            OpenStorageReport: () => OnStorageReport(this, new RoutedEventArgs()),
            OpenMaterialFolders: () =>
            {
                if (shell is { Acts.Session: { } session, Acts.Data: { } data })
                    MaterialFolderDialog.Show(this, session, shell.Materials.IsLibraryMode, shell.Materials.MaterialFolderSelection, data);
            },
            OpenRecognitionWorkspace: () => OnOpenRecognitionWorkspace(this, new RoutedEventArgs()),
            OpenAiTesting: () => OnAiTesting(this, new RoutedEventArgs()),
            OpenObjectCard: () =>
            {
                if (shell is not null) shell.Section = ShellSection.Object;
            },
            OpenFeedbackSettings: () => FeedbackConnectionsDialog.Show(this));
        SettingsCenterWindow.Show(this, shell, actions, initialSection, expandAiFinance: expandAiFinance, expandAiData: expandAiData);
    }

    private void OnQuickThemeToggle(object sender, RoutedEventArgs e)
    {
        var current = UiSettings.Current.Theme;
        UiSettings.Current.Theme = current == UiTheme.Dark ? UiTheme.Light : UiTheme.Dark;
        ApplyAppearanceAndSyncShell();
    }

    private void OnChooseWorkspace(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell) return;
        string initial = shell.HasWorkspaceProblem ? Infrastructure.Workspace.FileSystemObjectWorkspace.SuggestedLocalRoot : shell.WorkspaceRoot;
        WorkspaceSetupDialog.Show(this, initial, shell.SwitchWorkspace);
    }

    private void OnAbout(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell) return;
        var assembly = typeof(MainWindow).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string revision = version?.Split('+', 2) is [_, var sourceRevision] ? sourceRevision : "Не указана в сборке";
        string workspace = shell.IsWorkspaceReady ? shell.WorkspaceRoot : $"{shell.WorkspaceRoot} (недоступна)";
        string library = Path.Combine(shell.WorkspaceRoot, "_library", "library.docset");
        TextEditDialog.Show(this, new LongTextRequest("О программе DocSet",
            $"Версия сборки\n{version}\n\nGit-ревизия сборки\n{revision}\n\nИсполняемый файл\n{Environment.ProcessPath}"
            + $"\n\nРабочая папка\n{workspace}\n\nОбщая библиотека\n{library}", "Диагностика запуска"));
    }

    private void OnFeedback(object sender, RoutedEventArgs e)
    {
        string section = (DataContext as ShellViewModel)?.Section.ToString() ?? "unknown";
        if (FeedbackDialog.Show(this, section) is { SendNow: true } submission)
            FeedbackDeliveryWindow.Start(this, submission.ReportId);
    }

    private void OnMyFeedback(object sender, RoutedEventArgs e) => FeedbackListWindow.Show(this);

    public MainWindow()
    {
        InitializeComponent();
        _topBarMenuItemStyle = TryFindResource("TopBarMenuItem") as Style;
        _topMenuCategories =
        [
            MenuCategoryFile,
            MenuCategoryEdit,
            MenuCategoryView,
            MenuCategorySettings,
            MenuCategoryTools,
            MenuCategoryHelp,
        ];
        _compactMenuRoot = CreateCompactMenuRoot();
        _draftTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(20),
        };
        _draftTimer.Tick += (_, _) => (DataContext as ShellViewModel)?.Acts.AutosaveDraft();
        _draftTimer.Start();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ShellViewModel oldShell)
                oldShell.PropertyChanged -= OnShellPropertyChanged;
            if (e.NewValue is ShellViewModel shell)
            {
                shell.PropertyChanged += OnShellPropertyChanged;
                shell.SetWindowWidth(ActualWidth);
                SetCompactMenuMode(shell.IsCompactMenu);
                shell.ConfirmUnsaved = ConfirmUnsaved;
                shell.OfferDraft = session =>
                {
                    ScheduleRecognitionRetention(session);
                    return ReviewDrafts(session, allowRestore: true);
                };
                shell.Acts.CaptureActiveInput = () => CaptureDraftEditor(shell);
                shell.Acts.CaptureCardInput = () => shell.Card?.CaptureDraftInput();
                shell.Acts.ValidateDraftCard = () => shell.Card?.ValidateDraftInput() ?? [];
                shell.Acts.CommitForSave = () => shell.CommitVisibleRecords?.Invoke();
                shell.AskNewWorkingObject = name => NewObjectDialog.Ask(this, name);
                shell.AskConstruction = (sites, current, allowUnassigned) => NewObjectDialog.ChooseConstruction(this, sites, current, allowUnassigned);
                shell.AskObjectName = (title, current) => NewObjectDialog.AskName(this, title, current);
                shell.CommitVisibleRecords = () =>
                {
                    if (Keyboard.FocusedElement is TextBox { IsReadOnly: false } input &&
                        ExcelGridController.FindAncestor<DataGridCell>(input) is null)
                        input.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                    MaterialsSection.CommitFocusedInput();
                    foreach (var grid in ExcelGridController.FindVisualChildren<RecordGridView>(this).Where(grid => grid.IsVisible))
                        grid.Table.CommitEdit();
                };
                shell.PickObjectFolder = () => Dialogs.PickFolder(this, "Папка объекта DocSet (с файлом object.docset)");
                shell.ShowMessage = message => MessageBox.Show(this, message, "DocSet", MessageBoxButton.OK, MessageBoxImage.Warning);
                shell.Acts.ConfirmWarnings = message => MessageBox.Show(this, message, "DocSet — проверка акта", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
                shell.Acts.ConfirmOperation = request => MessageBox.Show(this, request.Message, "DocSet — " + request.Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
                shell.Acts.AskCopyOptions = (count, initial) => CopyActsDialog.Show(this, count, initial);
                shell.Acts.BusyScope = Dialogs.Busy;
                _confirmDeleteHandler = message => Dialogs.Confirm(this, message);
                SectionViewModel.ConfirmDelete = _confirmDeleteHandler;
                Acts.SyncInspectorSettings();
                MaterialsSection.SyncInspectorSettings();
                UpdateShellInspectorLayout(shell);
            }
            else if (_confirmDeleteHandler is not null && ReferenceEquals(SectionViewModel.ConfirmDelete, _confirmDeleteHandler))
            {
                SectionViewModel.ConfirmDelete = null;
                _confirmDeleteHandler = null;
            }
        };
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ShellViewModel shell) return;
        if (e.PropertyName == nameof(ShellViewModel.IsCompactMenu))
        {
            SetCompactMenuMode(shell.IsCompactMenu);
            return;
        }
        if (e.PropertyName is nameof(ShellViewModel.IsInspectorOpen)
            or nameof(ShellViewModel.IsInspectorVisible)
            or nameof(ShellViewModel.IsShellInspectorVisible)
            or nameof(ShellViewModel.IsInspectorFullscreen)
            or nameof(ShellViewModel.InspectorWidth)
            or nameof(ShellViewModel.Section))
        {
            if (e.PropertyName is nameof(ShellViewModel.IsInspectorOpen)
                or nameof(ShellViewModel.InspectorWidth)
                or nameof(ShellViewModel.Section))
            {
                Acts.SyncInspectorSettings();
                MaterialsSection.SyncInspectorSettings();
            }
            UpdateShellInspectorLayout(shell);
        }
    }

    private void UpdateShellInspectorLayout(ShellViewModel shell)
    {
        if (!shell.IsShellInspectorVisible)
        {
            WorkspaceCenterColumn.MinWidth = 340;
            WorkspaceCenterColumn.Width = new GridLength(1, GridUnitType.Star);
            ShellInspectorColumn.Width = new GridLength(0);
            ShellInspector.Visibility = Visibility.Collapsed;
            ShellInspectorSplitter.Visibility = Visibility.Collapsed;
            return;
        }

        bool full = shell.IsInspectorFullscreen || ActualWidth is > 0 and < 860;
        if (full)
        {
            WorkspaceCenterColumn.MinWidth = 0;
            WorkspaceCenterColumn.Width = new GridLength(0);
            ShellInspectorColumn.Width = new GridLength(1, GridUnitType.Star);
            ShellInspectorSplitter.Visibility = Visibility.Collapsed;
            ShellInspector.Visibility = Visibility.Visible;
        }
        else
        {
            WorkspaceCenterColumn.MinWidth = 340;
            WorkspaceCenterColumn.Width = new GridLength(1, GridUnitType.Star);
            double sidebarWidth = shell.IsSidebarCompact ? 46 : 220;
            double maxAllowed = ActualWidth > 420
                ? Math.Max(UiSettings.MinInspectorWidth, Math.Min(ActualWidth * 0.58, ActualWidth - sidebarWidth - 360))
                : UiSettings.DefaultInspectorWidth;
            double targetWidth = Math.Min(shell.InspectorWidth, maxAllowed);
            ShellInspectorColumn.Width = new GridLength(targetWidth);
            ShellInspectorSplitter.Visibility = Visibility.Visible;
            ShellInspector.Visibility = Visibility.Visible;
        }
    }

    private void OnShellInspectorDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (DataContext is ShellViewModel { IsInspectorVisible: true, IsInspectorFullscreen: false } shell &&
            ShellInspectorColumn.ActualWidth >= UiSettings.MinInspectorWidth)
        {
            shell.InspectorWidth = ShellInspectorColumn.ActualWidth;
        }
    }

    private void ScheduleRecognitionRetention(DocSet.Application.Objects.ObjectSession session)
    {
        var documents = session.Catalog.ObjectMaterials.SelectMany(material => material.Documents)
            .Where(document => !string.IsNullOrEmpty(document.FileHash))
            .ToDictionary(document => document.Id, document => document.FileHash!);
        string directory = Path.Combine(session.Location.Folder, ".docset", "recognition");
        _recognitionRetention.RemoveAll(task => task.IsCompleted);
        _recognitionRetention.Add(Task.Run(() =>
        {
            try
            {
                var policy = new Recognition.CloudProfileStore();
                policy.RemoveExpiredDetails();
                var result = new DocSet.Infrastructure.Recognition.JsonRecognitionStore(directory)
                    .CleanupDetails(DateTimeOffset.UtcNow.AddDays(-policy.RetentionDays), documents);
                if (result.Failed > 0) System.Diagnostics.Trace.TraceWarning("OCR retention skipped {0} unreadable records.", result.Failed);
            }
            catch (Exception error) when (Recognition.CloudProfilesDialog.IsSettingsError(error))
            { System.Diagnostics.Trace.TraceWarning("OCR retention failed ({0:X8}).", error.HResult); }
        }));
    }

    internal Views.ActsView ActsView => Acts;

    internal Views.MaterialsView MaterialsView => MaterialsSection;

    internal Views.SchemesView SchemesView => SchemesSection;

    internal void ShowBenchTable()
    {
        StartPage.Visibility = Visibility.Collapsed;
        WorkspaceHost.Visibility = Visibility.Visible;
        WorkspaceViews.Visibility = Visibility.Visible;
        Acts.Visibility = Visibility.Visible;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
        {
            shell.SetWindowWidth(e.NewSize.Width);
            SetCompactMenuMode(shell.IsCompactMenu);
            UpdateShellInspectorLayout(shell);
        }
    }

    private void OnWorkspaceKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) &&
            (e.Key == Key.F || (e.Key == Key.System && e.SystemKey == Key.F)))
        {
            e.Handled = true;
            OnFeedback(this, new RoutedEventArgs());
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma)
        {
            e.Handled = true;
            OpenSettingsCenter(SettingsSection.General);
            return;
        }
        if (DataContext is not ShellViewModel { HasObject: true } shell) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            e.Handled = true;
            shell.Acts.Save();
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            e.Handled = true;
            OnObjectFiles(sender, e);
        }
        else if (TryHandleWorkspaceUndoRedo(shell, e.OriginalSource as DependencyObject, e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    internal static bool IsActiveTextInput(DependencyObject? source) =>
        source is System.Windows.Controls.Primitives.TextBoxBase or ComboBox ||
        ExcelGridController.FindAncestor<System.Windows.Controls.Primitives.TextBoxBase>(source) is not null ||
        ExcelGridController.FindAncestor<ComboBox>(source) is not null;

    internal static bool TryHandleWorkspaceUndoRedo(ShellViewModel shell, DependencyObject? source, Key key, ModifierKeys modifiers)
    {
        if (!shell.HasObject || source is null || IsActiveTextInput(source))
            return false;
        if (modifiers == ModifierKeys.Control && key == Key.Z)
        {
            shell.Acts.Undo();
            return true;
        }
        if (modifiers == ModifierKeys.Control && key == Key.Y ||
            modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z)
        {
            shell.Acts.Redo();
            return true;
        }
        return false;
    }

    private void OnObjectMenuAction(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Command: not null }) ObjectPicker.IsChecked = false;
    }

    private void OnConstructionMenu(object sender, RoutedEventArgs e) => OpenButtonMenu((Button)sender);

    private void OnObjectMenuOpened(object? sender, EventArgs e)
        => Dispatcher.InvokeAsync(() => CreateFromPicker.Focus(), DispatcherPriority.Input);

    private void OnObjectMenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ObjectPicker.IsChecked = false;
        ObjectPicker.Focus();
    }

    internal static void OpenButtonMenu(Button button)
    {
        if (button.ContextMenu is not { } menu) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    internal bool IsCompactMenuMode => _compactMenuActive;

    private MenuItem CreateCompactMenuRoot()
    {
        var icon = new TextBlock { Text = "\uE700", VerticalAlignment = VerticalAlignment.Center };
        if (TryFindResource("IconText") is Style iconStyle) icon.Style = iconStyle;
        var label = new TextBlock { Text = "Меню", Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(icon);
        header.Children.Add(label);

        var item = new MenuItem
        {
            Header = header,
            Style = _topBarMenuItemStyle,
            ToolTip = "Меню приложения",
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(item, "CompactMenuButton");
        System.Windows.Automation.AutomationProperties.SetName(item, "Меню");
        return item;
    }

    internal void SetCompactMenuMode(bool compact)
    {
        if (_compactMenuActive == compact) return;
        _compactMenuRoot.IsSubmenuOpen = false;
        foreach (var category in _topMenuCategories)
            category.IsSubmenuOpen = false;

        if (compact)
        {
            foreach (var category in _topMenuCategories)
            {
                TopMenuBar.Items.Remove(category);
                category.ClearValue(StyleProperty);
                _compactMenuRoot.Items.Add(category);
            }
            if (!TopMenuBar.Items.Contains(_compactMenuRoot))
                TopMenuBar.Items.Add(_compactMenuRoot);
        }
        else
        {
            TopMenuBar.Items.Remove(_compactMenuRoot);
            foreach (var category in _topMenuCategories)
            {
                _compactMenuRoot.Items.Remove(category);
                category.Style = _topBarMenuItemStyle;
                TopMenuBar.Items.Add(category);
            }
        }
        _compactMenuActive = compact;
    }

    private void OnTopMenuSubmenuOpened(object sender, RoutedEventArgs e)
    {
        var shell = DataContext as ShellViewModel;
        SyncApplicationMenuState(TopMenuBar, UiSettings.Current, shell);
        if (shell?.Section == ShellSection.Acts)
            MenuViewInspector.IsChecked = Acts.IsInspectorOpen;
    }

    private void OnMinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreWindow(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootShell.Margin = maximized ? new Thickness(7) : new Thickness(0);
        if (MaximizeRestoreButton is not null)
        {
            MaximizeRestoreButton.Content = maximized ? "\uE923" : "\uE922";
            MaximizeRestoreButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
        }
    }

    internal static void SyncApplicationMenuState(ItemsControl menu, UiSettings settings, ShellViewModel? shell)
    {
        var byId = EnumerateMenuItems(menu)
            .Select(item => (Id: System.Windows.Automation.AutomationProperties.GetAutomationId(item), Item: item))
            .Where(pair => !string.IsNullOrEmpty(pair.Id))
            .ToDictionary(pair => pair.Id, pair => pair.Item);

        if (byId.TryGetValue("MenuViewTheme", out var themeMenu))
        {
            foreach (var item in themeMenu.Items.OfType<MenuItem>())
                item.IsChecked = Equals(item.Tag, settings.Theme.ToString());
        }
        if (byId.TryGetValue("MenuViewDensity", out var densityMenu))
        {
            foreach (var item in densityMenu.Items.OfType<MenuItem>())
                item.IsChecked = item.Tag is string tag && double.TryParse(tag, out double h) && Math.Abs(settings.TableRowHeight - h) < 0.1;
        }
        if (byId.TryGetValue("MenuViewFontSize", out var fontMenu))
        {
            foreach (var item in fontMenu.Items.OfType<MenuItem>())
                item.IsChecked = item.Tag is string tag && double.TryParse(tag, out double f) && Math.Abs(settings.BaseFontSize - f) < 0.1;
        }

        if (shell is not null)
        {
            if (byId.TryGetValue("MenuViewSidebar", out var sidebar)) sidebar.IsChecked = shell.IsSidebarCollapsed;
            if (byId.TryGetValue("MenuViewInspector", out var inspector)) inspector.IsChecked = shell.IsInspectorOpen;
            if (byId.TryGetValue("MenuViewBackgroundTasks", out var tasks)) tasks.IsChecked = shell.IsBackgroundTasksOpen;
        }
    }

    private static IEnumerable<MenuItem> EnumerateMenuItems(ItemsControl root)
    {
        foreach (var item in root.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (var child in EnumerateMenuItems(item))
                yield return child;
        }
    }

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || !Enum.TryParse<UiTheme>(item.Tag as string, out var theme)) return;
        UiSettings.Current.Theme = theme;
        ApplyAppearanceAndSyncShell();
    }

    private void OnTableRowHeight(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string tag || !double.TryParse(tag, out double rowHeight)) return;
        UiSettings.Current.TableRowHeight = rowHeight;
        ApplyAppearanceAndSyncShell();
    }

    private void OnBaseFontSize(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string tag || !double.TryParse(tag, out double fontSize)) return;
        UiSettings.Current.BaseFontSize = fontSize;
        ApplyAppearanceAndSyncShell();
    }

    private void OnToggleSidebarMenu(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
            shell.IsSidebarCollapsed = !shell.IsSidebarCollapsed;
    }

    private void OnToggleInspectorMenu(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell || !shell.HasObject) return;
        if (shell.Section == ShellSection.Acts && Acts.ActualWidth > 0 && Acts.ActualWidth < 860)
        {
            Acts.IsInspectorOpen = !Acts.IsInspectorOpen;
            return;
        }
        shell.IsInspectorOpen = !shell.IsInspectorOpen;
    }

    private void OnToggleBackgroundTasksMenu(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
            shell.IsBackgroundTasksOpen = !shell.IsBackgroundTasksOpen;
    }

    private void ApplyAppearanceAndSyncShell()
    {
        (System.Windows.Application.Current as App)?.ApplyAppearance();
        if (DataContext is ShellViewModel shell)
        {
            shell.RefreshAppearanceSummary();
            Acts.SyncInspectorSettings();
            MaterialsSection.SyncInspectorSettings();
            UpdateShellInspectorLayout(shell);
        }
    }

    private void OnObjectFiles(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel { Acts.Data: { } data, Acts.Session: { } session } shell)
            ObjectFilesDialog.Show(this, data, session, shell.ShowObjectMaterial);
    }

    private void OnTrash(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
            shell.WithTrash((objectTrash, libraryTrash) => TrashDialog.Show(this, objectTrash, libraryTrash));
    }

    private void OnStorageReport(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel { Acts.Session: { } session } shell && shell.Acts.Save())
            StorageReportDialog.Show(this, session);
    }

    /// <summary>Несохранённые изменения при закрытии окна или смене объекта: Да — сохранить, Нет — отбросить, Отмена.</summary>
    private bool? ConfirmUnsaved()
    {
        var answer = MessageBox.Show(this, "Есть несохранённые изменения объекта (акты, справочники, общая библиотека). Сохранить?", "DocSet",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_approvedUpdate is not null && !CanInstallUpdate(out string reason))
        {
            _approvedUpdate = null;
            e.Cancel = true;
            UpdateMessage(reason);
            return;
        }
        if (DataContext is ShellViewModel shell && !shell.CanLeaveCurrent())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _updateLifetime.Cancel();
        _draftTimer.Stop();
        if (_confirmDeleteHandler is not null && ReferenceEquals(SectionViewModel.ConfirmDelete, _confirmDeleteHandler))
        {
            SectionViewModel.ConfirmDelete = null;
            _confirmDeleteHandler = null;
        }
        if (DataContext is ShellViewModel shell)
        {
            shell.PropertyChanged -= OnShellPropertyChanged;
            shell.Dispose();
        }
        if (_approvedUpdate is { } update)
        {
            try
            {
                Updates.ReleaseUpdates.ApplyAfterExit(update.Manager, update.Asset);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
                                          System.ComponentModel.Win32Exception or Velopack.Exceptions.NotInstalledException)
            {
                MessageBox.Show("Не удалось запустить установку обновления. Откройте DocSet и повторите проверку.", "Обновление DocSet");
            }
        }
        base.OnClosed(e);
    }
}
