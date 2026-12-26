using System.ComponentModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>
/// UI-техника Excel-подобной таблицы на DataGrid (общая для «Актов» и «Схем»): перевод выделения в координаты вида,
/// клавиатурные сочетания, начало/завершение редактирования шаблонных колонок, видимость колонок,
/// индикаторы сортировки. Логика операций — в <see cref="GridEditor{TRow}"/> (Application) и модели представления.
/// Колонки DataGrid сопоставляются колонкам модели по SortMemberPath.
/// </summary>
public sealed class ExcelGridController : IGridSurface
{
    private readonly DataGrid _grid;
    private IGridViewModel? _vm;
    private bool _selectionInfoPending;
    private string? _layoutKey;
    private List<GridColumnLayout> _defaultLayout = [];
    private DispatcherTimer? _layoutTimer;
    private bool _restoringLayout;
    private bool _autoSizing;
    private bool _fillPending;
    private readonly Dictionary<DataGridColumn, double> _preferredWidths = [];
    private DataGridColumn? _filledColumn;

    public ExcelGridController(DataGrid grid)
    {
        _grid = grid;
        _grid.Sorting += OnSorting;
        _grid.LoadingRow += (_, e) => SetRowNumber(e.Row);
        ((INotifyCollectionChanged)_grid.Items).CollectionChanged += (_, _) =>
            _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateRowNumbers));
        _grid.PreviewKeyDown += OnGridPreviewKeyDown;
        _grid.PreviewTextInput += OnGridPreviewTextInput;
        _grid.PreparingCellForEdit += OnPreparingCellForEdit;
        _grid.CellEditEnding += OnCellEditEnding;
        _grid.SelectedCellsChanged += OnSelectedCellsChanged;
        _grid.PreviewMouseDoubleClick += OnPreviewMouseDoubleClick;
        _grid.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        _grid.PreviewMouseRightButtonUp += OnColumnPasteMenu;
        _grid.ColumnReordered += (_, _) => { ScheduleLayoutSave(); ScheduleFill(); };
        _grid.SizeChanged += (_, _) => ScheduleFill();
        _grid.Loaded += (_, _) =>
        {
            ScheduleFill();
            ApplyOrdinalCornerHeader();
        };
        _grid.CurrentCellChanged += (_, _) =>
        {
            // Щелчок по другой строке меняет текущую ячейку раньше, чем поле редактора рядом с таблицей теряет фокус:
            // без этого набранный, но не подтверждённый текст ушёл бы в новую строку или пропал.
            CommitFocusedFieldOutsideGrid();

            // Элемент текущей ячейки бывает служебным (DisconnectedItem переиспользуемого контейнера виртуализации,
            // заполнитель новой строки): это не «выбор снят», а переход фокуса — модель не трогаем.
            var item = _grid.CurrentCell.Item;
            if (item is null or IGridRow)
            {
                _vm?.OnCurrentRowChanged(item as IGridRow);
            }
        };
    }

    private static void SetRowNumber(DataGridRow row) => row.Header = (row.GetIndex() + 1).ToString();

    private void ApplyOrdinalCornerHeader()
    {
        var corner = FindVisualChildren<Button>(_grid)
            .FirstOrDefault(button => button.Command == DataGrid.SelectAllCommand);
        if (corner is null) return;
        corner.Template = OrdinalCornerTemplate;
        corner.ToolTip = "Выделить все ячейки";
        System.Windows.Automation.AutomationProperties.SetName(corner, "Выделить всю таблицу");
    }

    private static readonly ControlTemplate OrdinalCornerTemplate = CreateOrdinalCornerTemplate();

    private static ControlTemplate CreateOrdinalCornerTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetResourceReference(Border.BackgroundProperty, "HeaderBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
        border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextProperty, "№");
        label.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        border.AppendChild(label);

        template.VisualTree = border;
        template.Seal();
        return template;
    }

    private void UpdateRowNumbers()
    {
        for (int i = 0; i < _grid.Items.Count; i++)
            if (_grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow row)
                SetRowNumber(row);
    }

    private void CommitFocusedFieldOutsideGrid()
    {
        if (Keyboard.FocusedElement is TextBox focused && !IsInsideGrid(focused))
        {
            focused.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }

    public DataGrid Grid => _grid;

    /// <summary>Необязательное действие для двойного щелчка по конкретной ячейке.</summary>
    public Func<IGridRow, string, bool>? OpenCell { get; set; }

    /// <summary>
    /// Подключить модель представления: заголовки с фильтрами, видимость колонок, сообщения об ошибках.
    /// layoutKey — под каким именем запоминать раскладку таблицы (порядок, ширины, скрытие, закрепление).
    /// </summary>
    public void Attach(IGridViewModel vm, string? layoutKey = null)
    {
        _vm = vm;
        _layoutKey = layoutKey;
        vm.AttachSurface(this);
        vm.UserError += (_, message) =>
        {
            if (!vm.SuppressDialogs)
            {
                MessageBox.Show(Window.GetWindow(_grid), message, "DocSet", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        foreach (var column in _grid.Columns)
        {
            if (vm.Headers.TryGetValue(column.SortMemberPath, out var header))
            {
                column.Header = header;
            }
        }

        foreach (var option in vm.ColumnOptions)
        {
            option.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(ColumnOptionViewModel.IsVisible))
                {
                    return;
                }

                var column = _grid.Columns.FirstOrDefault(c => c.SortMemberPath == option.Key);
                if (column is null)
                {
                    return;
                }

                if (!option.IsVisible && VisibleColumnsInDisplayOrder().Count <= 1)
                {
                    option.IsVisible = true; // последнюю видимую колонку не скрываем
                    return;
                }

                CommitEdit();
                column.Visibility = option.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                ScheduleLayoutSave();
                ScheduleFill();
            };
        }

        AddCommonMenuItems();
        if (vm is INotifyPropertyChanged notify)
        {
            notify.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(IGridViewModel.FrozenColumnCount))
                {
                    ScheduleLayoutSave();
                }
            };
        }

        RestoreLayout();
        ResetPreferredWidths();
        ScheduleFill();
    }

    private void ResetPreferredWidths()
    {
        _preferredWidths.Clear();
        foreach (var column in _grid.Columns)
            _preferredWidths[column] = column.Width.IsAbsolute ? column.Width.Value : Math.Max(column.ActualWidth, column.MinWidth);
        _filledColumn = null;
    }

    private void ScheduleFill()
    {
        if (_fillPending || _preferredWidths.Count == 0) return;
        _fillPending = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _fillPending = false;
            FillAvailableWidth();
        }));
    }

    private void FillAvailableWidth()
    {
        var visible = VisibleColumnsInDisplayOrder();
        if (visible.Count == 0 || _grid.ActualWidth <= 0) return;
        var last = visible[^1];
        _autoSizing = true;
        try
        {
            if (_filledColumn is { } old && old != last && _preferredWidths.TryGetValue(old, out var prior))
                old.Width = prior;
            _filledColumn = last;
            double occupied = visible.Where(c => c != last).Sum(c => c.ActualWidth);
            var viewer = FindVisualChild<ScrollViewer>(_grid);
            double scrollbar = viewer?.ComputedVerticalScrollBarVisibility == Visibility.Visible ? SystemParameters.VerticalScrollBarWidth : 0;
            double available = Math.Max(0, _grid.ActualWidth - _grid.RowHeaderWidth - _grid.BorderThickness.Left - _grid.BorderThickness.Right - scrollbar - occupied);
            double preferred = _preferredWidths.GetValueOrDefault(last, last.ActualWidth);
            double target = Math.Max(preferred, available);
            if (Math.Abs(last.ActualWidth - target) > 0.5) last.Width = target;
        }
        finally { _autoSizing = false; }
    }

    // ===== Раскладка таблицы (запоминается для пользователя) =====

    private void RestoreLayout()
    {
        if (_layoutKey is null || _vm is null)
        {
            return;
        }

        _defaultLayout = CaptureLayout().Columns;
        foreach (var column in _grid.Columns)
        {
            DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn)).AddValueChanged(column, (_, _) =>
            {
                if (_autoSizing || _restoringLayout) return;
                if (_preferredWidths.ContainsKey(column) && column.Width.IsAbsolute)
                    _preferredWidths[column] = column.Width.Value;
                ScheduleLayoutSave();
                ScheduleFill();
            });
        }

        if (UiSettings.Current.Layout(_layoutKey) is not { } saved)
        {
            // Legacy identifiers remain in the model; new layouts start with these columns hidden.
            foreach (var option in _vm.ColumnOptions.Where(o => string.Equals(o.Title, "id", StringComparison.OrdinalIgnoreCase)))
                option.IsVisible = false;
            return;
        }

        Apply(saved);
    }

    private void Apply(GridLayout layout)
    {
        _restoringLayout = true;
        try
        {
            var byKey = _grid.Columns.Where(c => !string.IsNullOrEmpty(c.SortMemberPath))
                .ToDictionary(c => c.SortMemberPath, StringComparer.Ordinal);
            foreach (var c in layout.Columns.OrderBy(c => c.DisplayIndex))
            {
                if (!byKey.TryGetValue(c.Key, out var column))
                {
                    continue;
                }

                if (c.DisplayIndex >= 0 && c.DisplayIndex < _grid.Columns.Count)
                {
                    column.DisplayIndex = c.DisplayIndex;
                }

                if (c.Width > 8)
                {
                    column.Width = c.Width;
                }

                column.Visibility = c.Visible ? Visibility.Visible : Visibility.Collapsed;
                if (_vm!.ColumnOptions.FirstOrDefault(o => o.Key == c.Key) is { } option)
                {
                    option.IsVisible = c.Visible;
                }
            }

            _vm!.FrozenColumnCount = layout.FrozenColumnCount;
        }
        finally
        {
            _restoringLayout = false;
        }
    }

    private GridLayout CaptureLayout() => new()
    {
        FrozenColumnCount = _vm?.FrozenColumnCount ?? 0,
        Columns = _grid.Columns.Where(c => !string.IsNullOrEmpty(c.SortMemberPath))
            .Select(c => new GridColumnLayout(c.SortMemberPath, c.DisplayIndex, _preferredWidths.GetValueOrDefault(c, c.ActualWidth > 0 ? c.ActualWidth : c.Width.DisplayValue), c.Visibility == Visibility.Visible)).ToList(),
    };

    private void ScheduleLayoutSave()
    {
        if (_layoutKey is null || _restoringLayout)
        {
            return;
        }

        _layoutTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) =>
        {
            _layoutTimer!.Stop();
            UiSettings.Current.SaveLayout(_layoutKey!, CaptureLayout());
        }, _grid.Dispatcher);
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    private void ResetLayout()
    {
        if (_layoutKey is null)
        {
            return;
        }

        UiSettings.Current.ResetLayout(_layoutKey);
        Apply(new GridLayout { FrozenColumnCount = 0, Columns = _defaultLayout });
        ResetPreferredWidths();
        ScheduleFill();
        UiSettings.Current.ResetLayout(_layoutKey);
    }

    /// <summary>Общие пункты контекстного меню всех таблиц: длинный текст, закрепление колонок, сброс вида.</summary>
    private void AddCommonMenuItems()
    {
        _grid.ContextMenu ??= new ContextMenu();
        var menu = _grid.ContextMenu;
        menu.Items.Add(new Separator());
        var fullText = new MenuItem { Header = "Полный текст ячейки…", InputGestureText = "Shift+F2" };
        fullText.Click += (_, _) => ShowFullText();
        menu.Items.Add(fullText);
        var freeze = new MenuItem { Header = "Закрепить колонки слева до текущей" };
        freeze.Click += (_, _) =>
        {
            if (_grid.CurrentColumn is { } c && _vm is not null)
            {
                _vm.FrozenColumnCount = VisibleColumnsInDisplayOrder().ToList().IndexOf(c) + 1;
            }
        };
        menu.Items.Add(freeze);
        var unfreeze = new MenuItem { Header = "Снять закрепление колонок" };
        unfreeze.Click += (_, _) =>
        {
            if (_vm is not null)
            {
                _vm.FrozenColumnCount = 0;
            }
        };
        menu.Items.Add(unfreeze);
        if (_layoutKey is not null)
        {
            var reset = new MenuItem { Header = "Сбросить вид таблицы (колонки, ширины, закрепление)" };
            reset.Click += (_, _) => ResetLayout();
            menu.Items.Add(reset);
        }
    }

    // ===== Длинный текст =====

    /// <summary>Открыть значение текущей ячейки в многострочном окне (просмотр или правка через историю отмены).</summary>
    public void ShowFullText()
    {
        if (_vm is null || _grid.CurrentCell.Item is not IGridRow row || _grid.CurrentCell.Column is not { } column
            || !_vm.Columns.TryGet(column.SortMemberPath, out var gridColumn) || gridColumn.Kind is CellKind.Bool)
        {
            return;
        }

        CommitEdit();
        var owner = Window.GetWindow(_grid);
        string? rejection = LongTextEditing.Edit(row, gridColumn, column.IsReadOnly, request => TextEditDialog.Show(owner, request));
        if (rejection is not null && !_vm.SuppressDialogs)
        {
            MessageBox.Show(owner, rejection, "DocSet", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        _vm.RefreshCounts();
    }

    /// <summary>Двойной щелчок по длинному тексту (или по нередактируемой ячейке с текстом) — окно полного текста.</summary>
    private void OnPreviewMouseDoubleClick(object? sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is not { IsEditing: false } cell
            || cell.DataContext is not IGridRow row || _vm is null || !_vm.Columns.TryGet(cell.Column.SortMemberPath, out var column)
            || column.Kind is CellKind.Bool or CellKind.Choice or CellKind.Date)
        {
            return;
        }

        if (OpenCell?.Invoke(row, column.Key) == true)
        {
            e.Handled = true;
            return;
        }

        string text = row.GetCellText(column.Key);
        bool longText = text.Length > 60 || text.Contains('\n', StringComparison.Ordinal) || (cell.ActualWidth > 0 && text.Length * 6.5 > cell.ActualWidth);
        if (!longText && (column.IsEditable && !cell.Column.IsReadOnly || text.Length == 0))
        {
            return;
        }

        _grid.CurrentCell = new DataGridCellInfo(row, cell.Column);
        e.Handled = true;
        ShowFullText();
    }

    // ===== Выпадающие списки за один щелчок =====

    /// <summary>
    /// Ячейка-список (человек, организация, вид акта, статус) открывается одним щелчком — без «выделить, затем ещё раз
    /// щёлкнуть». Остальные ячейки ведут себя как в Excel (правка — двойной щелчок или ввод).
    /// </summary>
    private void OnPreviewMouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.ClickCount != 1
            || FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is not { IsEditing: false, IsReadOnly: false } cell
            || !IsChoiceColumn(cell.Column))
        {
            return;
        }

        if (!cell.IsKeyboardFocusWithin)
        {
            cell.Focus();
        }

        _grid.CurrentCell = new DataGridCellInfo(cell.DataContext, cell.Column);
        _grid.SelectedCells.Clear();
        _grid.SelectedCells.Add(_grid.CurrentCell);
        if (_grid.BeginEdit(e))
        {
            e.Handled = true;
        }
    }

    private bool IsChoiceColumn(DataGridColumn column)
        => column is DataGridComboBoxColumn
           || (column is DataGridTemplateColumn t && t.CellEditingTemplate?.LoadContent() is ComboBox)
           || (_vm is not null && _vm.Columns.TryGet(column.SortMemberPath, out var c) && c.Kind == CellKind.Choice);

    // ===== IGridSurface =====

    public void CommitEdit()
    {
        // Поле рядом с таблицей (редактор акта) обновляет значение при потере фокуса; перед сохранением — сразу.
        CommitFocusedFieldOutsideGrid();

        // Завершаем редактирование ячейки и строки: иначе ListCollectionView запрещает Refresh/сортировку.
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_vm?.RowsView is { } view)
        {
            if (view.IsEditingItem)
            {
                view.CommitEdit();
            }

            if (view.IsAddingNew)
            {
                view.CommitNew();
            }
        }
    }

    public GridSelectionSnapshot CaptureSelection()
    {
        var vm = _vm;
        if (vm is null)
        {
            return GridSelectionSnapshot.Empty;
        }

        var visible = VisibleColumnsInDisplayOrder();
        var columnIndex = new Dictionary<DataGridColumn, int>(visible.Count);
        for (int i = 0; i < visible.Count; i++)
        {
            columnIndex[visible[i]] = i;
        }

        var view = vm.RowsView;
        var viewRows = new List<IGridRow>(view.Count);
        var rowIndex = new Dictionary<IGridRow, int>(view.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < view.Count; i++)
        {
            var row = (IGridRow)view.GetItemAt(i);
            viewRows.Add(row);
            rowIndex[row] = i;
        }

        var cells = new List<GridCell>(_grid.SelectedCells.Count);
        var selectedRowSet = new HashSet<IGridRow>(ReferenceEqualityComparer.Instance);
        foreach (var info in _grid.SelectedCells)
        {
            if (info.Item is not IGridRow row || info.Column is null || !rowIndex.TryGetValue(row, out int r))
            {
                continue;
            }

            if (columnIndex.TryGetValue(info.Column, out int c))
            {
                cells.Add(new GridCell(r, c));
            }

            selectedRowSet.Add(row);
        }

        var currentRow = _grid.CurrentCell.Item as IGridRow;
        string? currentKey = _grid.CurrentCell.Column is { SortMemberPath.Length: > 0 } currentCol ? currentCol.SortMemberPath : null;
        if (cells.Count == 0 && currentRow is not null && _grid.CurrentCell.Column is { } currentColumn
            && rowIndex.TryGetValue(currentRow, out int cr) && columnIndex.TryGetValue(currentColumn, out int cc))
        {
            cells.Add(new GridCell(cr, cc));
            selectedRowSet.Add(currentRow);
        }

        var selectedRows = selectedRowSet.OrderBy(r => rowIndex[r]).ToArray();
        return new GridSelectionSnapshot(viewRows, visible.Select(c => c.SortMemberPath).ToArray(), cells, selectedRows, currentRow, currentKey);
    }

    public void ShowSort(IReadOnlyList<ColumnSort> keys)
    {
        foreach (var column in _grid.Columns)
        {
            int i = -1;
            for (int k = 0; k < keys.Count; k++)
            {
                if (keys[k].ColumnKey == column.SortMemberPath)
                {
                    i = k;
                    break;
                }
            }

            column.SortDirection = i < 0 ? null : (keys[i].Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        }
    }

    public void FocusCell(IGridRow row, string columnKey)
    {
        var column = _grid.Columns.FirstOrDefault(c => c.SortMemberPath == columnKey && c.Visibility == Visibility.Visible)
                     ?? VisibleColumnsInDisplayOrder().FirstOrDefault();
        if (column is null)
        {
            return;
        }

        _grid.UpdateLayout();
        _grid.ScrollIntoView(row, column);
        var info = new DataGridCellInfo(row, column);
        _grid.SelectedCells.Clear();
        _grid.CurrentCell = info;
        _grid.SelectedCells.Add(info);
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => GetCell(row, column)?.Focus());
    }

    // ===== Для замеров и сценариев (Bench) =====

    internal IReadOnlyList<DataGridColumn> VisibleColumnsInDisplayOrder()
        => _grid.Columns.Where(c => c.Visibility == Visibility.Visible && !string.IsNullOrEmpty(c.SortMemberPath)).OrderBy(c => c.DisplayIndex).ToList();

    /// <summary>Выделить прямоугольник ячеек (строки и колонки — в координатах вида).</summary>
    internal void SelectRect(int firstRow, int lastRow, int firstColumn, int lastColumn)
    {
        var view = _vm!.RowsView;
        var columns = VisibleColumnsInDisplayOrder();
        _grid.SelectedCells.Clear();
        for (int r = firstRow; r <= lastRow && r < view.Count; r++)
        {
            var item = view.GetItemAt(r);
            for (int c = firstColumn; c <= lastColumn && c < columns.Count; c++)
            {
                _grid.SelectedCells.Add(new DataGridCellInfo(item, columns[c]));
            }
        }

        if (view.Count > firstRow && columns.Count > firstColumn)
        {
            _grid.CurrentCell = new DataGridCellInfo(view.GetItemAt(firstRow), columns[firstColumn]);
        }
    }

    /// <summary>Выделить строки целиком (как щелчком по заголовкам строк).</summary>
    internal void SelectRows(int firstRow, int count)
    {
        var view = _vm!.RowsView;
        _grid.UnselectAllCells();
        for (int r = firstRow; r < firstRow + count && r < view.Count; r++)
        {
            _grid.SelectedItems.Add(view.GetItemAt(r));
        }
    }

    // ===== Обработчики шаблонов ячеек (подключаются из XAML представления) =====

    /// <summary>Выбор в выпадающем списке сразу подтверждает ячейку (как в Excel).</summary>
    public void OnEditorDropDownClosed()
    {
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            if (_grid.CurrentCell.Item is { } row && _grid.CurrentCell.Column is { } column)
            {
                GetCell(row, column)?.Focus();
            }
        });
    }

    public static void OnCalendarSelectedDatesChanged(object? sender)
    {
        if (sender is not Calendar calendar || calendar.SelectedDate is not DateTime date || calendar.Tag is not TextBox editor)
        {
            return;
        }

        editor.Text = CellValueParsers.FormatDate(date);
        DependencyObject? parent = calendar;
        while (parent is not null and not Popup)
        {
            parent = LogicalTreeHelper.GetParent(parent);
        }

        if (parent is Popup popup)
        {
            popup.IsOpen = false;
        }

        Mouse.Capture(null); // Calendar удерживает захват мыши после выбора даты
        editor.Focus();
        editor.CaretIndex = editor.Text.Length;
    }

    // ===== Подписки =====

    private bool IsFlagColumn(DataGridColumn? column)
        => column is not null && _vm is not null && _vm.Columns.TryGet(column.SortMemberPath, out var c) && c.Kind == CellKind.Bool;

    private bool IsInsideGrid(DependencyObject d) => ReferenceEquals(d, _grid) || FindAncestor<DataGrid>(d) is { } g && ReferenceEquals(g, _grid);

    private void OnSorting(object? sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
        bool addLevel = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
        _vm?.ToggleSort(e.Column.SortMemberPath, addLevel);
    }

    /// <summary>
    /// Счётчик выделения пересчитывается один раз после серии изменений (а не на каждое событие):
    /// при программном выделении тысяч ячеек событие приходит на каждую ячейку.
    /// </summary>
    private void OnSelectedCellsChanged(object? sender, SelectedCellsChangedEventArgs e)
    {
        if (_selectionInfoPending)
        {
            return;
        }

        _selectionInfoPending = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _selectionInfoPending = false;
            int cells = _grid.SelectedCells.Count;
            int rows = 0;
            if (cells > 0)
            {
                var distinct = new HashSet<object>(ReferenceEqualityComparer.Instance);
                foreach (var info in _grid.SelectedCells)
                {
                    distinct.Add(info.Item);
                }

                rows = distinct.Count;
            }

            _vm?.UpdateSelectionInfo(cells, rows);
        });
    }

    private void OnGridPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = _vm;
        if (vm is null) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.V && e.OriginalSource is DependencyObject source && source is not TextBox &&
            FindAncestor<DataGridColumnHeader>(source)?.Column is { } headerColumn &&
            (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            vm.PasteAt(headerColumn.SortMemberPath, false);
            e.Handled = true;
            return;
        }
        if (!IsGridKeyboardContext(e.OriginalSource, out bool editing)) return;
        if (key == Key.V && modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && !editing)
        {
            vm.Paste();
            e.Handled = true;
            return;
        }
        if (key == Key.V && modifiers == ModifierKeys.Control && editing && vm.PasteFromEditor())
        {
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control && !editing)
        {
            switch (key)
            {
                case Key.C:
                    vm.Copy();
                    e.Handled = true;
                    return;
                case Key.X:
                    vm.Cut();
                    e.Handled = true;
                    return;
                case Key.V:
                    vm.Paste();
                    e.Handled = true;
                    return;
                case Key.Z:
                    vm.Undo();
                    e.Handled = true;
                    return;
                case Key.Y:
                    vm.Redo();
                    e.Handled = true;
                    return;
                case Key.D:
                    vm.FillDown();
                    e.Handled = true;
                    return;
                case Key.F:
                case Key.H:
                    vm.Find(key == Key.H);
                    e.Handled = true;
                    return;
                case Key.Enter:
                    vm.AddRow();
                    e.Handled = true;
                    return;
            }
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z && !editing)
        {
            vm.Redo();
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Shift && key == Key.F2 && !editing)
        {
            ShowFullText();
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.None && !editing)
        {
            if (key == Key.Delete)
            {
                vm.ClearSelectedCells();
                e.Handled = true;
                return;
            }

            if (key == Key.Space && IsFlagColumn(_grid.CurrentColumn))
            {
                vm.ToggleFlags();
                e.Handled = true;
            }
        }
    }

    private void OnColumnPasteMenu(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { } vm || e.OriginalSource is not DependencyObject source ||
            FindAncestor<DataGridColumnHeader>(source) is not { Column: { } column } header ||
            !vm.Columns.TryGet(column.SortMemberPath, out var field) || !field.IsEditable || !field.AllowPaste) return;
        var first = new MenuItem { Header = "Вставить с начала столбца" };
        var append = new MenuItem { Header = "Вставить в новые строки" };
        first.Click += (_, _) => vm.PasteAt(field.Key, false);
        append.Click += (_, _) => vm.PasteAt(field.Key, true);
        var menu = new ContextMenu { PlacementTarget = header, Items = { first, append } };
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>
    /// Шаблонные колонки DataGrid не начинают редактирование от ввода символа (это делают только
    /// встроенные текстовые/списочные колонки). Начинаем сами и передаём символ в редактор.
    /// </summary>
    private void OnGridPreviewTextInput(object? sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
        {
            return;
        }

        if (_grid.CurrentColumn is not DataGridTemplateColumn column || IsFlagColumn(column))
        {
            return;
        }

        if (!IsGridKeyboardContext(e.OriginalSource, out bool editing) || editing)
        {
            return;
        }

        if (_grid.BeginEdit(e))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Фокус в редактор шаблонной ячейки переводится синхронно: иначе символы, набранные сразу
    /// после первого, приходят в ячейку раньше, чем в поле ввода, и теряются (проверено вручную).
    /// </summary>
    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is ComboBox combo)
        {
            // Встроенная колонка-список: сразу раскрыть (один щелчок — сразу выбор).
            combo.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                combo.Focus();
                combo.IsDropDownOpen = true;
            });
            return;
        }

        if (e.Column is not DataGridTemplateColumn)
        {
            return;
        }

        var editingElement = e.EditingElement;
        string? typed = (e.EditingEventArgs as TextCompositionEventArgs)?.Text;
        if (!TryFocusEditor(editingElement, typed))
        {
            _grid.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TryFocusEditor(editingElement, typed));
        }
    }

    private static bool TryFocusEditor(FrameworkElement editingElement, string? typed)
    {
        editingElement.ApplyTemplate();
        editingElement.UpdateLayout();

        if (FindVisualChild<TextBox>(editingElement) is { } textBox)
        {
            textBox.ApplyTemplate();
            if (!textBox.Focus())
            {
                return false;
            }

            if (typed is not null)
            {
                textBox.Text = typed;
                textBox.CaretIndex = textBox.Text.Length;
            }
            else
            {
                textBox.SelectAll();
            }

            return true;
        }

        if (FindVisualChild<ComboBox>(editingElement) is { } comboBox)
        {
            comboBox.ApplyTemplate();
            if (!comboBox.Focus())
            {
                return false;
            }

            if (typed is not null)
            {
                foreach (var item in comboBox.Items)
                {
                    if (item is string s && s.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase))
                    {
                        comboBox.SelectedItem = item;
                        break;
                    }
                }
            }

            comboBox.IsDropDownOpen = true;
            return true;
        }

        return false;
    }

    /// <summary>Шаблонные редакторы привязаны с UpdateSourceTrigger=Explicit: записываем значение только при подтверждении.</summary>
    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Column is not DataGridTemplateColumn)
        {
            return;
        }

        foreach (var textBox in FindVisualChildren<TextBox>(e.EditingElement))
        {
            textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }

        foreach (var comboBox in FindVisualChildren<ComboBox>(e.EditingElement))
        {
            comboBox.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateSource();
        }
    }

    // ===== Помощники визуального дерева =====

    /// <summary>
    /// Клавиши обрабатываем, только если фокус в ячейке таблицы (не в фильтре заголовка, не во всплывающем окне).
    /// editing — фокус внутри редактора ячейки.
    /// </summary>
    private bool IsGridKeyboardContext(object? source, out bool editing)
    {
        editing = false;
        if (source is not DependencyObject d)
        {
            return false;
        }

        if (ReferenceEquals(d, _grid))
        {
            return true;
        }

        var cell = d as DataGridCell ?? FindAncestor<DataGridCell>(d);
        if (cell is null)
        {
            return false;
        }

        editing = cell.IsEditing && !ReferenceEquals(d, cell);
        return true;
    }

    private static DataGridCell? GetCell(object item, DataGridColumn column)
    {
        var content = column.GetCellContent(item);
        return content?.Parent as DataGridCell ?? (content is null ? null : FindAncestor<DataGridCell>(content));
    }

    internal static T? FindAncestor<T>(DependencyObject? d)
        where T : DependencyObject
    {
        while (d is not null)
        {
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            if (d is T found)
            {
                return found;
            }
        }

        return null;
    }

    internal static T? FindVisualChild<T>(DependencyObject? root)
        where T : DependencyObject
    {
        return FindVisualChildren<T>(root).FirstOrDefault();
    }

    internal static IEnumerable<T> FindVisualChildren<T>(DependencyObject? root)
        where T : DependencyObject
    {
        if (root is null)
        {
            yield break;
        }

        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is T match && !ReferenceEquals(current, root))
            {
                yield return match;
            }

            if (current is not (Visual or System.Windows.Media.Media3D.Visual3D))
            {
                continue;
            }

            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = count - 1; i >= 0; i--)
            {
                stack.Push(VisualTreeHelper.GetChild(current, i));
            }
        }
    }
}
