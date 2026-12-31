using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Shapes;

namespace DocSet.Desktop.Controls;

/// <summary>Единая нижняя строка состояния оболочки с раскрываемой панелью фоновых задач.</summary>
[ContentProperty(nameof(TasksContent))]
public sealed class ShellStatusBar : UserControl
{
    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty HasUnsavedChangesProperty = DependencyProperty.Register(
        nameof(HasUnsavedChanges), typeof(bool), typeof(ShellStatusBar),
        new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty DraftStatusTextProperty = DependencyProperty.Register(
        nameof(DraftStatusText), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty HasRecoveryIssuesProperty = DependencyProperty.Register(
        nameof(HasRecoveryIssues), typeof(bool), typeof(ShellStatusBar),
        new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty RecoveryToolTipProperty = DependencyProperty.Register(
        nameof(RecoveryToolTip), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty AppearanceSummaryProperty = DependencyProperty.Register(
        nameof(AppearanceSummary), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty StartupInfoProperty = DependencyProperty.Register(
        nameof(StartupInfo), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty ActiveTaskCountProperty = DependencyProperty.Register(
        nameof(ActiveTaskCount), typeof(int), typeof(ShellStatusBar),
        new PropertyMetadata(0, OnChanged));

    public static readonly DependencyProperty ActiveTaskSummaryProperty = DependencyProperty.Register(
        nameof(ActiveTaskSummary), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty ActiveTaskDetailsProperty = DependencyProperty.Register(
        nameof(ActiveTaskDetails), typeof(string), typeof(ShellStatusBar),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty IsTasksDrawerOpenProperty = DependencyProperty.Register(
        nameof(IsTasksDrawerOpen), typeof(bool), typeof(ShellStatusBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnChanged));

    public static readonly DependencyProperty TasksContentProperty = DependencyProperty.Register(
        nameof(TasksContent), typeof(object), typeof(ShellStatusBar),
        new PropertyMetadata(null, OnChanged));

    private readonly Border _drawerBorder;
    private readonly ContentPresenter _tasksHost;
    private readonly Ellipse _dirtyDot;
    private readonly TextBlock _statusLabel;
    private readonly TextBlock _draftLabel;
    private readonly TextBlock _recoveryLabel;
    private readonly TextBlock _appearanceLabel;
    private readonly TextBlock _startupLabel;
    private readonly ToggleButton _tasksToggle;
    private readonly TextBlock _tasksToggleLabel;
    private readonly TextBlock _tasksChevron;

    public ShellStatusBar()
    {
        AutomationProperties.SetAutomationId(this, "ShellStatusBar");

        // Раскрываемая панель фоновых задач над строкой состояния
        var drawerHeaderTitle = new TextBlock
        {
            Text = "Фоновые задачи",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        drawerHeaderTitle.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        drawerHeaderTitle.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        drawerHeaderTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        var drawerClose = new Button
        {
            Content = "Скрыть",
            Padding = new Thickness(6, 1, 6, 1),
            MinHeight = 20,
        };
        drawerClose.SetResourceReference(StyleProperty, "ToolbarButton");
        drawerClose.Click += (_, _) => IsTasksDrawerOpen = false;
        AutomationProperties.SetAutomationId(drawerClose, "CloseBackgroundTasksButton");

        var drawerHeaderDock = new DockPanel();
        DockPanel.SetDock(drawerClose, Dock.Right);
        drawerHeaderDock.Children.Add(drawerClose);
        drawerHeaderDock.Children.Add(drawerHeaderTitle);

        var drawerHeader = new Border
        {
            Padding = new Thickness(10, 4, 8, 4),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = drawerHeaderDock,
        };
        drawerHeader.SetResourceReference(Border.BackgroundProperty, "HeaderBrush");
        drawerHeader.SetResourceReference(Border.BorderBrushProperty, "SubtleLineBrush");

        _tasksHost = new ContentPresenter();
        var drawerScroll = new ScrollViewer
        {
            MaxHeight = 148,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 6, 10, 8),
            Content = _tasksHost,
        };

        var drawerStack = new DockPanel();
        DockPanel.SetDock(drawerHeader, Dock.Top);
        drawerStack.Children.Add(drawerHeader);
        drawerStack.Children.Add(drawerScroll);

        _drawerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = drawerStack,
        };
        _drawerBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _drawerBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        AutomationProperties.SetAutomationId(_drawerBorder, "BackgroundTasksDrawer");

        // Строка состояния
        _dirtyDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _dirtyDot.SetResourceReference(Shape.FillProperty, "WarningDotBrush");

        _statusLabel = CreateItemText();
        _draftLabel = CreateItemText(marginLeft: 10);
        AutomationProperties.SetAutomationId(_draftLabel, "DraftStatus");

        _recoveryLabel = new TextBlock
        {
            Text = "Журнал требует проверки",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _recoveryLabel.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _recoveryLabel.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        _recoveryLabel.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");

        _appearanceLabel = CreateItemText(marginLeft: 10);
        _startupLabel = CreateItemText(marginLeft: 10);

        _tasksToggleLabel = CreateItemText();
        _tasksChevron = new TextBlock
        {
            FontSize = 9,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _tasksChevron.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        var toggleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        toggleStack.Children.Add(_tasksToggleLabel);
        toggleStack.Children.Add(_tasksChevron);

        _tasksToggle = new ToggleButton
        {
            Content = toggleStack,
            Padding = new Thickness(7, 1, 7, 1),
            MinHeight = 20,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Показать или скрыть панель фоновых задач",
        };
        _tasksToggle.SetResourceReference(StyleProperty, "CompactToggleButton");
        AutomationProperties.SetAutomationId(_tasksToggle, "BackgroundTasksToggle");
        AutomationProperties.SetName(_tasksToggle, "Фоновые задачи");
        _tasksToggle.Checked += (_, _) => IsTasksDrawerOpen = true;
        _tasksToggle.Unchecked += (_, _) => IsTasksDrawerOpen = false;

        var leftPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftPanel.Children.Add(_dirtyDot);
        leftPanel.Children.Add(_statusLabel);
        leftPanel.Children.Add(_draftLabel);
        leftPanel.Children.Add(_recoveryLabel);
        leftPanel.Children.Add(_appearanceLabel);
        leftPanel.Children.Add(_startupLabel);

        var barDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_tasksToggle, Dock.Right);
        barDock.Children.Add(_tasksToggle);
        barDock.Children.Add(leftPanel);

        var barBorder = new Border { Child = barDock };
        barBorder.SetResourceReference(StyleProperty, "StatusBarBorder");

        var root = new StackPanel();
        root.Children.Add(_drawerBorder);
        root.Children.Add(barBorder);
        Content = root;
        UpdateVisuals();
    }

    private static TextBlock CreateItemText(double marginLeft = 0)
    {
        var text = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(marginLeft, 0, 0, 0),
        };
        text.SetResourceReference(StyleProperty, "CaptionText");
        return text;
    }

    public string StatusText
    {
        get => (string)GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    public bool HasUnsavedChanges
    {
        get => (bool)GetValue(HasUnsavedChangesProperty);
        set => SetValue(HasUnsavedChangesProperty, value);
    }

    public string DraftStatusText
    {
        get => (string)GetValue(DraftStatusTextProperty);
        set => SetValue(DraftStatusTextProperty, value);
    }

    public bool HasRecoveryIssues
    {
        get => (bool)GetValue(HasRecoveryIssuesProperty);
        set => SetValue(HasRecoveryIssuesProperty, value);
    }

    public string RecoveryToolTip
    {
        get => (string)GetValue(RecoveryToolTipProperty);
        set => SetValue(RecoveryToolTipProperty, value);
    }

    public string AppearanceSummary
    {
        get => (string)GetValue(AppearanceSummaryProperty);
        set => SetValue(AppearanceSummaryProperty, value);
    }

    public string StartupInfo
    {
        get => (string)GetValue(StartupInfoProperty);
        set => SetValue(StartupInfoProperty, value);
    }

    public int ActiveTaskCount
    {
        get => (int)GetValue(ActiveTaskCountProperty);
        set => SetValue(ActiveTaskCountProperty, value);
    }

    public string ActiveTaskSummary
    {
        get => (string)GetValue(ActiveTaskSummaryProperty);
        set => SetValue(ActiveTaskSummaryProperty, value);
    }

    public string ActiveTaskDetails
    {
        get => (string)GetValue(ActiveTaskDetailsProperty);
        set => SetValue(ActiveTaskDetailsProperty, value);
    }

    public bool IsTasksDrawerOpen
    {
        get => (bool)GetValue(IsTasksDrawerOpenProperty);
        set => SetValue(IsTasksDrawerOpenProperty, value);
    }

    public object? TasksContent
    {
        get => GetValue(TasksContentProperty);
        set => SetValue(TasksContentProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((ShellStatusBar)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        _dirtyDot.Visibility = HasUnsavedChanges ? Visibility.Visible : Visibility.Collapsed;
        bool hideEmptyObjectHint = string.Equals(StatusText, "Объект не открыт", StringComparison.Ordinal);
        _statusLabel.Text = hideEmptyObjectHint ? "" : (StatusText ?? "");
        _statusLabel.Visibility = string.IsNullOrWhiteSpace(_statusLabel.Text) ? Visibility.Collapsed : Visibility.Visible;

        _draftLabel.Text = DraftStatusText ?? "";
        _draftLabel.ToolTip = DraftStatusText;
        _draftLabel.Visibility = string.IsNullOrWhiteSpace(DraftStatusText) ? Visibility.Collapsed : Visibility.Visible;

        _recoveryLabel.Visibility = HasRecoveryIssues ? Visibility.Visible : Visibility.Collapsed;
        _recoveryLabel.ToolTip = RecoveryToolTip;

        // Технические сведения (плотность/DIP/время запуска) не показываем обычному пользователю в нижней строке.
        _appearanceLabel.Text = "";
        _appearanceLabel.Visibility = Visibility.Collapsed;
        _startupLabel.Text = "";
        _startupLabel.Visibility = Visibility.Collapsed;

        _tasksToggle.IsChecked = IsTasksDrawerOpen;
        bool showTasks = ActiveTaskCount > 0 || IsTasksDrawerOpen;
        _tasksToggle.Visibility = showTasks ? Visibility.Visible : Visibility.Collapsed;
        if (ActiveTaskCount > 0)
        {
            string summary = string.IsNullOrWhiteSpace(ActiveTaskSummary)
                ? $"Выполняется задач: {ActiveTaskCount}"
                : ActiveTaskSummary;
            _tasksToggleLabel.Text = summary.Length > 48 ? summary[..47] + "…" : summary;
            string details = string.IsNullOrWhiteSpace(ActiveTaskDetails) ? summary : ActiveTaskDetails;
            _tasksToggle.ToolTip = details + "\nНажмите, чтобы показать или остановить фоновые задачи.";
        }
        else
        {
            _tasksToggleLabel.Text = "Фоновые задачи";
            _tasksToggle.ToolTip = "Показать или скрыть панель фоновых задач";
        }
        _tasksChevron.Text = IsTasksDrawerOpen ? "▾" : "▴";
        _drawerBorder.Visibility = IsTasksDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
        _tasksHost.Content = TasksContent;
    }
}
