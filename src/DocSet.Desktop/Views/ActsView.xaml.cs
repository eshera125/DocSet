using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>
/// Экран «Акты АОСР». UI-техника таблицы — в <see cref="ExcelGridController"/>,
/// логика — в <see cref="ActsViewModel"/> и Application, карточка акта — в последовательном инспекторе <see cref="ActEditorView"/>.
/// </summary>
public partial class ActsView : UserControl
{
    private bool _showDetails = !UiSettings.Current.InspectorCollapsed;
    private bool _narrowDetails;
    private bool _inspectorFullscreen;
    private bool _split;
    private double _appliedInspectorWidth;

    public ActsView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        Table = new ExcelGridController(ActsGrid);
        DetailsPanel.ToggleFullscreenCommand = new RelayCommand(ToggleInspectorFullscreen);
        DetailsPanel.CloseCommand = new RelayCommand(CloseInspector);

        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ActsViewModel old)
            {
                old.PropertyChanged -= OnViewModelChanged;
                old.FindBarRequested -= OnFindBarRequested;
                old.CommitInspectorInput = null;
                old.ConfirmReplace = null;
                old.NotifyReplaceRejected = null;
            }
            if (e.NewValue is ActsViewModel vm)
            {
                Table.Attach(vm, "acts");
                vm.PropertyChanged += OnViewModelChanged;
                vm.FindBarRequested += OnFindBarRequested;
                vm.CommitInspectorInput = () => ActDetails.CommitFocusedInput();
                vm.ConfirmReplace = (title, message) =>
                    MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.OKCancel,
                        MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
                vm.NotifyReplaceRejected = (title, message) =>
                    MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
                ActDetails.DataContext = vm.ActEditor;
            }
            else
            {
                ActDetails.DataContext = null;
            }
            UpdateLayoutMode();
        };
        SizeChanged += (_, _) => UpdateLayoutMode();
        IsVisibleChanged += (_, _) => UpdateLayoutMode();
        PreviewKeyDown += OnActKeys;
    }

    /// <summary>Таблица актов (для замеров и сценариев).</summary>
    internal ExcelGridController Table { get; }

    private const double SplitBreakpoint = 860;

    internal bool IsInspectorVisible => DetailsPanel.IsVisible;

    /// <summary>Открыт ли правый инспектор акта (для синхронизации с меню «Вид → Правый инспектор»).</summary>
    public bool IsInspectorOpen
    {
        get => ActualWidth >= SplitBreakpoint ? _showDetails : _narrowDetails;
        set
        {
            Table.CommitEdit();
            ActDetails.CommitFocusedInput();
            if (ActualWidth >= SplitBreakpoint)
            {
                _showDetails = value;
                if (!value)
                {
                    _inspectorFullscreen = false;
                    _narrowDetails = false;
                }
                UiSettings.Current.InspectorCollapsed = !value;
            }
            else
            {
                _narrowDetails = value;
                if (!value) _inspectorFullscreen = false;
            }
            UpdateLayoutMode();
        }
    }

    public bool IsInspectorFullscreen => _inspectorFullscreen;

    /// <summary>Синхронизировать ширину и состояние открытости инспектора с общими настройками оболочки.</summary>
    public void SyncInspectorSettings()
    {
        _showDetails = !UiSettings.Current.InspectorCollapsed;
        if (!_showDetails && ActualWidth >= SplitBreakpoint)
        {
            _inspectorFullscreen = false;
            _narrowDetails = false;
        }
        _appliedInspectorWidth = 0;
        UpdateLayoutMode();
    }

    public void ToggleInspectorFullscreen()
    {
        if (DataContext is not ActsViewModel { CurrentRow: not null }) return;
        Table.CommitEdit();
        ActDetails.CommitFocusedInput();
        _inspectorFullscreen = !_inspectorFullscreen;
        if (_inspectorFullscreen)
        {
            _showDetails = true;
            _narrowDetails = true;
        }
        else
        {
            _narrowDetails = false;
        }
        UpdateLayoutMode();
    }

    public void CloseInspector()
    {
        Table.CommitEdit();
        ActDetails.CommitFocusedInput();
        _inspectorFullscreen = false;
        _narrowDetails = false;
        if (ActualWidth >= SplitBreakpoint)
        {
            _showDetails = false;
            UiSettings.Current.InspectorCollapsed = true;
        }
        UpdateLayoutMode();
        ActsGrid.Focus();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActsViewModel.ActEditor) && sender is ActsViewModel vm)
            ActDetails.DataContext = vm.ActEditor;
        if (e.PropertyName is nameof(ActsViewModel.ActEditor) or nameof(ActsViewModel.CurrentRow) or
            nameof(ActsViewModel.TotalCount) or nameof(ActsViewModel.VisibleCount))
        {
            UpdateLayoutMode();
        }
    }

    private void OnFindBarRequested(object? sender, bool replace)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (DetailsPanel.IsVisible && _inspectorFullscreen)
            {
                _inspectorFullscreen = false;
                UpdateLayoutMode();
            }
            InlineFindBar.FocusQuery();
        }, DispatcherPriority.Input);
    }

    private void OnInlineFindClosedByEscape(object? sender, EventArgs e) => ActsGrid.Focus();

    private void OnActKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.Enter || e.SystemKey == Key.Enter) && DetailsSwitch.IsEnabled)
        {
            OnDetailsSwitch(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is ActsViewModel { IsFindBarOpen: true } vm && InlineFindBar.IsKeyboardFocusWithin)
        {
            vm.IsFindBarOpen = false;
            ActsGrid.Focus();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F && ActSearch.IsKeyboardFocusWithin)
        {
            ActSearch.Focus();
            ActSearch.SelectAll();
            e.Handled = true;
        }
    }

    private void OnDetailsSwitch(object sender, RoutedEventArgs e)
    {
        Table.CommitEdit();
        ActDetails.CommitFocusedInput();
        if (_inspectorFullscreen)
        {
            _inspectorFullscreen = false;
            if (ActualWidth < SplitBreakpoint) _narrowDetails = false;
        }
        else if (ActualWidth >= SplitBreakpoint)
        {
            _showDetails = !_showDetails;
            if (!_showDetails) _narrowDetails = false;
            UiSettings.Current.InspectorCollapsed = !_showDetails;
        }
        else
        {
            _narrowDetails = !_narrowDetails;
        }

        UpdateLayoutMode();
        if (DetailsPanel.IsVisible)
            ActDetails.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        else
            ActsGrid.Focus();
    }

    private void OnInspectorDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_split && !_inspectorFullscreen && EditorColumn.ActualWidth >= UiSettings.MinInspectorWidth)
        {
            double normalized = UiSettings.NormalizeInspectorWidth(EditorColumn.ActualWidth);
            UiSettings.Current.InspectorWidth = normalized;
            _appliedInspectorWidth = normalized;
        }
    }

    private void OnOutlineJump(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string name } && Enum.TryParse<AosrSectionId>(name, out var section))
            ActDetails.JumpToSection(section);
    }

    private void OnJumpNextMissing(object sender, RoutedEventArgs e) => ActDetails.JumpToNextMissing();

    private void OnExpandAllSections(object sender, RoutedEventArgs e) => ActDetails.ExpandAll();

    private void OnCollapseAllSections(object sender, RoutedEventArgs e) => ActDetails.CollapseAll();

    private void UpdateLayoutMode()
    {
        var vm = DataContext as ActsViewModel;
        bool hasRow = vm?.CurrentRow is not null && vm.ActEditor is not null;
        if (!hasRow)
        {
            _narrowDetails = false;
            _inspectorFullscreen = false;
        }

        bool wide = ActualWidth >= SplitBreakpoint;
        bool fullEditor = hasRow && (_inspectorFullscreen || (!wide && _narrowDetails));
        bool split = hasRow && wide && _showDetails && !fullEditor;

        bool narrowHeader = ActualWidth < 580 && !fullEditor;
        Grid.SetRow(HeadingActions, narrowHeader ? 1 : 0);
        Grid.SetColumn(HeadingActions, narrowHeader ? 0 : 1);
        Grid.SetColumnSpan(HeadingActions, narrowHeader ? 2 : 1);

        PageTitle.Text = fullEditor ? vm!.ActEditor!.Title : "Акты АОСР";
        BatchButton.Visibility = TableSummary.Visibility = HeaderBadges.Visibility =
            fullEditor ? Visibility.Collapsed : Visibility.Visible;

        double desiredWidth = UiSettings.Current.InspectorWidth;
        if (ActualWidth > 420)
            desiredWidth = Math.Min(desiredWidth, Math.Max(UiSettings.MinInspectorWidth, ActualWidth * 0.56));

        if (fullEditor)
        {
            _split = false;
            TableColumn.Width = new GridLength(0);
            EditorColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        else if (split)
        {
            TableColumn.Width = new GridLength(1, GridUnitType.Star);
            if (!_split || Math.Abs(_appliedInspectorWidth - desiredWidth) > 0.5)
            {
                _split = true;
                _appliedInspectorWidth = desiredWidth;
                EditorColumn.Width = new GridLength(desiredWidth);
            }
        }
        else
        {
            _split = false;
            TableColumn.Width = new GridLength(1, GridUnitType.Star);
            EditorColumn.Width = new GridLength(0);
        }

        Grid.SetColumn(DetailsPanel, split ? 2 : 0);
        Grid.SetColumnSpan(DetailsPanel, split ? 1 : 3);
        DetailsPanel.IsFullscreen = _inspectorFullscreen;
        DetailsSwitch.IsEnabled = hasRow;
        DetailsSwitch.Content = fullEditor ? "К реестру" : split ? "Скрыть карточку" : "Карточка акта";
        DetailsPanel.Visibility = split || fullEditor ? Visibility.Visible : Visibility.Collapsed;
        EditorSplitter.Visibility = split ? Visibility.Visible : Visibility.Collapsed;

        Visibility tableVisibility = fullEditor ? Visibility.Collapsed : Visibility.Visible;
        TableTools.Visibility = TableOverlays.Visibility = ActsGrid.Visibility = tableVisibility;

        bool isEmpty = !fullEditor && vm?.VisibleCount == 0;
        TableEmpty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty && vm is not null)
        {
            if (vm.TotalCount == 0)
            {
                TableEmpty.Title = "В объекте пока нет актов АОСР";
                TableEmpty.Description = "Создайте первый акт — заполнять его можно прямо в таблице или последовательно в правом инспекторе.";
                TableEmpty.ActionText = "+ Добавить первый акт";
                TableEmpty.ActionCommand = vm.AddRowCommand;
            }
            else
            {
                TableEmpty.Title = "По текущим фильтрам акты не найдены";
                TableEmpty.Description = "Измените поисковый запрос или сбросьте активные фильтры реестра.";
                TableEmpty.ActionText = "Сбросить все фильтры";
                TableEmpty.ActionCommand = vm.ClearFiltersCommand;
            }
        }
    }

    /// <summary>Сделать акт текущим (как щелчок по ячейке «Наименование работ») — откроется в редакторе.</summary>
    internal void SelectRow(ActRow row) => Table.FocusCell(row, ColumnKeys.WorkName);

    internal IReadOnlyList<DataGridColumn> VisibleColumnsInDisplayOrder() => Table.VisibleColumnsInDisplayOrder();

    internal void SelectRect(int firstRow, int lastRow, int firstColumn, int lastColumn) => Table.SelectRect(firstRow, lastRow, firstColumn, lastColumn);

    internal void SelectRows(int firstRow, int count) => Table.SelectRows(firstRow, count);

    private void OnEditorDropDownClosed(object? sender, EventArgs e) => Table.OnEditorDropDownClosed();

    private void OnCalendarSelectedDatesChanged(object? sender, SelectionChangedEventArgs e) => ExcelGridController.OnCalendarSelectedDatesChanged(sender);

    private void OnBatchRelease(object sender, RoutedEventArgs e) => OpenBatchReleaseDialog(useMarkedOnly: false);

    private void OnBatchReleaseMarked(object sender, RoutedEventArgs e) => OpenBatchReleaseDialog(useMarkedOnly: true);

    private void OpenBatchReleaseDialog(bool useMarkedOnly)
    {
        ActDetails.CommitFocusedInput();
        if (DataContext is not ActsViewModel { Session: { } session } vm || !vm.Save()) return;
        var visible = ActsGrid.Items.OfType<ActRow>().ToArray();
        var visibleIds = visible.Select(row => row.ActId).ToHashSet();
        var selected = (useMarkedOnly ? vm.MarkedActs() : vm.BatchSelectedActs()).Select(row => row.ActId).ToHashSet();
        if (selected.Count == 0 && vm.CurrentRow is { } current) selected.Add(current.ActId);
        var order = visible.Concat(vm.Editor.Rows.Where(row => !visibleIds.Contains(row.ActId)));
        var selection = new BatchActSelection(order.Select(row => new BatchActChoice(row.ActId,
            $"{row.FinalNumber} · {row.Act.WorkName}", visibleIds.Contains(row.ActId), selected.Contains(row.ActId))));
        var ownerWindow = Window.GetWindow(this);
        var shell = ownerWindow?.DataContext as ShellViewModel;
        new BatchReleaseWindow(session, selection, shell) { Owner = ownerWindow }.ShowDialog();
        vm.RefreshBatchResults();
    }

    private void OnBatchParameters(object sender, RoutedEventArgs e) => OpenBatchParametersDialog(useMarkedOnly: false);

    private void OnBatchParametersMarked(object sender, RoutedEventArgs e) => OpenBatchParametersDialog(useMarkedOnly: true);

    private void OpenBatchParametersDialog(bool useMarkedOnly)
    {
        if (DataContext is not ActsViewModel vm) return;
        var rows = useMarkedOnly ? vm.MarkedActs() : vm.BatchSelectedActs();
        if (rows.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this),
                useMarkedOnly ? "Отметьте флажками акты для пакетной правки." : "Выделите акты для пакетной правки.");
            return;
        }
        var values = FormDialog.Show(Window.GetWindow(this), "Параметры актов",
            $"{(useMarkedOnly ? "Отмечено" : "Выделено")} актов: {rows.Count}. Заполните поля, которые нужно изменить в текущем составе.",
            [new("Copies", "Экземпляров"), new("Suffix", "Суффикс номера"), new("NextWorks", "Последующие работы", Multiline: true)],
            confirmLabel: "Применить");
        if (values is null) return;
        string? Value(string key) => values[key].Length == 0 ? null : values[key];
        vm.ApplyParameters(rows, Value("Copies"), Value("Suffix"), Value("NextWorks"));
    }
}
