using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>
/// Общая таблица справочника. Колонки строятся из схемы полей модели (ключ = SortMemberPath, значение — индексатор
/// строки «[ключ]», ошибка — «Errors[ключ]»). Поведение таблицы — <see cref="ExcelGridController"/>.
/// </summary>
public partial class RecordGridView : UserControl
{
    public static readonly DependencyProperty ToolbarContentProperty =
        DependencyProperty.Register(nameof(ToolbarContent), typeof(object), typeof(RecordGridView));

    public static readonly DependencyProperty BatchActionsContentProperty =
        DependencyProperty.Register(nameof(BatchActionsContent), typeof(object), typeof(RecordGridView));

    public static readonly DependencyProperty ShowAddButtonProperty =
        DependencyProperty.Register(nameof(ShowAddButton), typeof(bool), typeof(RecordGridView), new PropertyMetadata(true));

    public static readonly DependencyProperty ShowBatchMarksProperty =
        DependencyProperty.Register(nameof(ShowBatchMarks), typeof(bool), typeof(RecordGridView),
            new PropertyMetadata(false, OnBatchMarkLayoutChanged));

    public static readonly DependencyProperty BatchMarkColumnIndexProperty =
        DependencyProperty.Register(nameof(BatchMarkColumnIndex), typeof(int), typeof(RecordGridView),
            new PropertyMetadata(0, OnBatchMarkLayoutChanged));

    public static readonly DependencyProperty EmptyTextProperty =
        DependencyProperty.Register(nameof(EmptyText), typeof(string), typeof(RecordGridView),
            new PropertyMetadata("Нет записей"));

    public RecordGridView()
    {
        InitializeComponent();
        Table = new ExcelGridController(Grid);
        Loaded += (_, _) =>
        {
            UiSettings.Current.AppearanceChanged += OnAppearanceChangedForToolbar;
            UpdateToolbarLabels();
        };
        Unloaded += (_, _) => UiSettings.Current.AppearanceChanged -= OnAppearanceChangedForToolbar;
        SizeChanged += (_, _) => UpdateToolbarLabels();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F && Search.IsKeyboardFocusWithin)
            {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && DataContext is IInlineFindHost { IsFindBarOpen: true } host && InlineFindBar.IsKeyboardFocusWithin)
            {
                host.IsFindBarOpen = false;
                Grid.Focus();
                e.Handled = true;
            }
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is IRecordGridViewModel oldModel)
            {
                oldModel.FindBarRequested -= OnFindBarRequested;
            }

            if (e.NewValue is IRecordGridViewModel model && e.NewValue is IGridViewModel grid)
            {
                model.FindBarRequested += OnFindBarRequested;
                model.ConfirmReplace = (title, message) =>
                    MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
                model.NotifyReplaceRejected = (title, message) =>
                    MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
                BuildColumns(model);
                Table.Attach(grid, "records:" + model.Title);
            }
        };
    }

    /// <summary>Дополнительные кнопки панели инструментов раздела.</summary>
    public object? ToolbarContent
    {
        get => GetValue(ToolbarContentProperty);
        set => SetValue(ToolbarContentProperty, value);
    }

    /// <summary>Кнопки контекстной панели массовых операций (☑) над таблицей.</summary>
    public object? BatchActionsContent
    {
        get => GetValue(BatchActionsContentProperty);
        set => SetValue(BatchActionsContentProperty, value);
    }

    public bool ShowAddButton
    {
        get => (bool)GetValue(ShowAddButtonProperty);
        set => SetValue(ShowAddButtonProperty, value);
    }

    /// <summary>Показывать столбец независимых отметок (☑) для пакетных операций.</summary>
    public bool ShowBatchMarks
    {
        get => (bool)GetValue(ShowBatchMarksProperty);
        set => SetValue(ShowBatchMarksProperty, value);
    }

    /// <summary>Индекс столбца отметок (☑) среди колонок (по умолчанию 0; для общей библиотеки — 1, чтобы не сдвигать Name).</summary>
    public int BatchMarkColumnIndex
    {
        get => (int)GetValue(BatchMarkColumnIndexProperty);
        set => SetValue(BatchMarkColumnIndexProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    internal ExcelGridController Table { get; }

    private static void OnBatchMarkLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RecordGridView view && view.DataContext is IRecordGridViewModel model && view.DataContext is IGridViewModel grid)
        {
            view.BuildColumns(model);
            view.Table.Attach(grid, "records:" + model.Title);
        }
    }

    private void OnFindBarRequested(object? sender, bool replace)
    {
        Dispatcher.BeginInvoke(() => InlineFindBar.FocusQuery(), DispatcherPriority.Input);
    }

    private void OnInlineFindClosedByEscape(object? sender, EventArgs e) => Grid.Focus();

    /// <summary>Ячейка-список: пустое обязательное значение подсвечивается и объясняется подсказкой («Выберите человека»).</summary>
    private Style ChoiceElementStyle(string path)
    {
        var style = new Style(typeof(ComboBox));
        style.Setters.Add(new Setter(TagProperty, new Binding("Errors" + path)));
        var trigger = new DataTrigger { Binding = new Binding("Errors" + path) { Converter = (IValueConverter)FindResource("NotNull") }, Value = true };
        trigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("ErrorSoftBrush")));
        trigger.Setters.Add(new Setter(ToolTipProperty, new Binding("Errors" + path)));
        style.Triggers.Add(trigger);
        return style;
    }

    /// <summary>
    /// Колонка-флажок («Используется на объекте», «Архив»): переключается одним щелчком, значение идёт в модель сразу
    /// (через историю отмены строки). Запрет правки конкретной строки возвращает флажок в прежнее состояние.
    /// </summary>
    private DataGridTemplateColumn CheckBoxColumn(string path, bool editable)
    {
        var factory = new FrameworkElementFactory(typeof(CheckBox));
        factory.SetValue(StyleProperty, (Style)FindResource("CompactCellCheckBox"));
        factory.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path)
        {
            Converter = (IValueConverter)FindResource("YesNoBool"),
            Mode = editable ? BindingMode.TwoWay : BindingMode.OneWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });
        factory.SetValue(IsEnabledProperty, editable);
        factory.SetValue(FocusableProperty, false);
        return new DataGridTemplateColumn { CellTemplate = new DataTemplate { VisualTree = factory } };
    }

    /// <summary>Независимая колонка отметок (☑) для пакетных операций — не участвует в копировании/вставке/поиске.</summary>
    private DataGridTemplateColumn CreateBatchMarkColumn()
    {
        var headerCheck = new CheckBox
        {
            Style = (Style)FindResource("CompactCellCheckBox"),
            ToolTip = "Отметить или снять все видимые строки для пакетных операций",
            Focusable = false,
        };
        headerCheck.Click += (_, _) =>
        {
            if (DataContext is IRecordGridViewModel vm)
                vm.ToggleAllVisibleMarks(headerCheck.IsChecked == true);
        };

        var factory = new FrameworkElementFactory(typeof(CheckBox));
        factory.SetValue(StyleProperty, (Style)FindResource("CompactCellCheckBox"));
        factory.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsBatchMarked")
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });
        factory.SetValue(FocusableProperty, false);
        factory.SetValue(ToolTipProperty, "Отметить для пакетных операций");
        factory.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) =>
        {
            if (DataContext is IRecordGridViewModel vm)
                vm.NotifyBatchMarksChanged();
        }));

        return new DataGridTemplateColumn
        {
            Header = headerCheck,
            Width = 32,
            MinWidth = 28,
            CanUserSort = false,
            CanUserResize = false,
            CanUserReorder = false,
            SortMemberPath = string.Empty,
            CellTemplate = new DataTemplate { VisualTree = factory },
        };
    }

    private void BuildColumns(IRecordGridViewModel model)
    {
        Grid.Columns.Clear();
        foreach (var (column, width) in model.ColumnLayout)
        {
            string path = "[" + column.Key + "]";
            bool right = column.Kind is CellKind.Integer or CellKind.Number;
            var element = new Style(typeof(TextBlock), (Style)FindResource(right ? "CellTextValidatedRight" : "CellTextValidated"));
            element.Setters.Add(new Setter(TagProperty, new Binding("Errors" + path)));
            element.Setters.Add(new Setter(ToolTipProperty, new Binding(path)));
            if (!column.IsEditable)
            {
                element.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("MutedTextBrush")));
            }

            DataGridColumn gridColumn;
            if (column.Kind == CellKind.Bool)
            {
                gridColumn = CheckBoxColumn(path, column.IsEditable);
            }
            else if (column.Kind == CellKind.Choice && column.Choices is { } choices)
            {
                gridColumn = new DataGridComboBoxColumn
                {
                    ItemsSource = choices,
                    SelectedItemBinding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                    ElementStyle = ChoiceElementStyle(path),
                    EditingElementStyle = (Style)FindResource("CellComboBox"),
                };
            }
            else
            {
                gridColumn = new DataGridTextColumn
                {
                    Binding = new Binding(path) { Mode = column.IsEditable ? BindingMode.TwoWay : BindingMode.OneWay },
                    ElementStyle = element,
                    EditingElementStyle = (Style)FindResource(right ? "CellEditorRight" : "CellEditor"),
                };
            }

            gridColumn.SortMemberPath = column.Key;
            gridColumn.Width = width;
            gridColumn.IsReadOnly = !column.IsEditable;
            Grid.Columns.Add(gridColumn);
        }

        if (ShowBatchMarks)
        {
            int insertIndex = Math.Clamp(BatchMarkColumnIndex, 0, Grid.Columns.Count);
            Grid.Columns.Insert(insertIndex, CreateBatchMarkColumn());
        }
    }

    private void OnAppearanceChangedForToolbar(object? sender, EventArgs e) => Dispatcher.InvokeAsync(UpdateToolbarLabels);

    private void UpdateToolbarLabels()
    {
        bool showLabels = UiSettings.Current.ToolbarLabelMode == ToolbarLabelMode.IconAndLabel &&
            (ActualWidth <= 0 || ActualWidth >= 680);
        var visibility = showLabels ? Visibility.Visible : Visibility.Collapsed;
        if (AddButtonLabel is not null) AddButtonLabel.Visibility = visibility;
        if (FindButtonLabel is not null) FindButtonLabel.Visibility = visibility;
        if (ColumnsButtonLabel is not null) ColumnsButtonLabel.Visibility = visibility;
    }
}
