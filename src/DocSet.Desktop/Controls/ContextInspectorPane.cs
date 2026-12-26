using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace DocSet.Desktop.Controls;

/// <summary>
/// Переиспользуемая панель правого контекстного инспектора (шапка, действия, лента переходов, прокручиваемое тело,
/// полноэкранное раскрытие и закрытие).
/// </summary>
[ContentProperty(nameof(BodyContent))]
public sealed class ContextInspectorPane : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ContextInspectorPane),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(ContextInspectorPane),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty StatusContentProperty = DependencyProperty.Register(
        nameof(StatusContent), typeof(object), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty HeaderActionsProperty = DependencyProperty.Register(
        nameof(HeaderActions), typeof(object), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty NavigationStripProperty = DependencyProperty.Register(
        nameof(NavigationStrip), typeof(object), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty BodyContentProperty = DependencyProperty.Register(
        nameof(BodyContent), typeof(object), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty IsFullscreenProperty = DependencyProperty.Register(
        nameof(IsFullscreen), typeof(bool), typeof(ContextInspectorPane),
        new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty ToggleFullscreenCommandProperty = DependencyProperty.Register(
        nameof(ToggleFullscreenCommand), typeof(ICommand), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(ContextInspectorPane),
        new PropertyMetadata(null, OnChanged));

    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly ContentControl _statusHost;
    private readonly ContentControl _actionsHost;
    private readonly Border _navStripBorder;
    private readonly ContentControl _navStripHost;
    private readonly ContentControl _bodyHost;
    private readonly Button _fullscreenButton;
    private readonly TextBlock _fullscreenIcon;
    private readonly Button _closeButton;

    public ContextInspectorPane()
    {
        _titleText = new TextBlock
        {
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleText.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _titleText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSection");
        _titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        _statusHost = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

        _fullscreenIcon = new TextBlock { Text = "\uE740" };
        _fullscreenIcon.SetResourceReference(StyleProperty, "IconText");
        _fullscreenButton = new Button { Content = _fullscreenIcon };
        _fullscreenButton.SetResourceReference(StyleProperty, "IconButton");
        AutomationProperties.SetAutomationId(_fullscreenButton, "InspectorFullscreenButton");
        AutomationProperties.SetName(_fullscreenButton, "Развернуть инспектор на всю ширину");

        var closeIcon = new TextBlock { Text = "\uE711" };
        closeIcon.SetResourceReference(StyleProperty, "IconText");
        _closeButton = new Button { Content = closeIcon, ToolTip = "Скрыть инспектор" };
        _closeButton.SetResourceReference(StyleProperty, "IconButton");
        AutomationProperties.SetAutomationId(_closeButton, "InspectorCloseButton");
        AutomationProperties.SetName(_closeButton, "Скрыть инспектор");

        var titleDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_closeButton, Dock.Right);
        titleDock.Children.Add(_closeButton);
        DockPanel.SetDock(_fullscreenButton, Dock.Right);
        titleDock.Children.Add(_fullscreenButton);

        var titleStack = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_statusHost, Dock.Right);
        titleStack.Children.Add(_statusHost);
        titleStack.Children.Add(_titleText);
        titleDock.Children.Add(titleStack);

        _subtitleText = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        };
        _subtitleText.SetResourceReference(StyleProperty, "SubtitleText");

        _actionsHost = new ContentControl { Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 5, 0, 0) };

        var headerStack = new StackPanel();
        headerStack.Children.Add(titleDock);
        headerStack.Children.Add(_subtitleText);
        headerStack.Children.Add(_actionsHost);

        var headerBorder = new Border
        {
            Padding = new Thickness(9, 6, 9, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerStack,
        };
        headerBorder.SetResourceReference(Border.BackgroundProperty, "HeaderBrush");
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        _navStripHost = new ContentControl { Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _navStripBorder = new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = _navStripHost,
        };
        _navStripBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        _navStripBorder.SetResourceReference(Border.BorderBrushProperty, "SubtleLineBrush");

        _bodyHost = new ContentControl { Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8, 6, 8, 10),
            Content = _bodyHost,
        };

        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, Dock.Top);
        layout.Children.Add(headerBorder);
        DockPanel.SetDock(_navStripBorder, Dock.Top);
        layout.Children.Add(_navStripBorder);
        layout.Children.Add(bodyScroll);

        var outer = new Border { Child = layout };
        outer.SetResourceReference(StyleProperty, "InspectorPanelBorder");
        Content = outer;
        UpdateVisuals();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public object? StatusContent
    {
        get => GetValue(StatusContentProperty);
        set => SetValue(StatusContentProperty, value);
    }

    public object? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    public object? NavigationStrip
    {
        get => GetValue(NavigationStripProperty);
        set => SetValue(NavigationStripProperty, value);
    }

    public object? BodyContent
    {
        get => GetValue(BodyContentProperty);
        set => SetValue(BodyContentProperty, value);
    }

    public bool IsFullscreen
    {
        get => (bool)GetValue(IsFullscreenProperty);
        set => SetValue(IsFullscreenProperty, value);
    }

    public ICommand? ToggleFullscreenCommand
    {
        get => (ICommand?)GetValue(ToggleFullscreenCommandProperty);
        set => SetValue(ToggleFullscreenCommandProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((ContextInspectorPane)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        _titleText.Text = Title ?? "";
        _subtitleText.Text = Subtitle ?? "";
        _subtitleText.Visibility = string.IsNullOrWhiteSpace(Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        _statusHost.Content = StatusContent;
        _statusHost.Visibility = StatusContent is null ? Visibility.Collapsed : Visibility.Visible;
        _actionsHost.Content = HeaderActions;
        _actionsHost.Visibility = HeaderActions is null ? Visibility.Collapsed : Visibility.Visible;
        _navStripHost.Content = NavigationStrip;
        _navStripBorder.Visibility = NavigationStrip is null ? Visibility.Collapsed : Visibility.Visible;
        _bodyHost.Content = BodyContent;

        _fullscreenIcon.Text = IsFullscreen ? "\uE73F" : "\uE740";
        _fullscreenButton.ToolTip = IsFullscreen ? "Вернуть ширину инспектора" : "Развернуть инспектор на всю ширину";
        _fullscreenButton.Command = ToggleFullscreenCommand;
        _fullscreenButton.Visibility = ToggleFullscreenCommand is null ? Visibility.Collapsed : Visibility.Visible;

        _closeButton.Command = CloseCommand;
        _closeButton.Visibility = CloseCommand is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
