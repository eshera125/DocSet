using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace DocSet.Desktop.Controls;

/// <summary>Контекстная панель массовых операций, появляющаяся при отметке одной или нескольких записей.</summary>
[ContentProperty(nameof(ActionsContent))]
public sealed class BatchActionBar : UserControl
{
    public static readonly DependencyProperty SelectionCountProperty = DependencyProperty.Register(
        nameof(SelectionCount), typeof(int), typeof(BatchActionBar),
        new PropertyMetadata(0, OnChanged));

    public static readonly DependencyProperty SelectionLabelProperty = DependencyProperty.Register(
        nameof(SelectionLabel), typeof(string), typeof(BatchActionBar),
        new PropertyMetadata("Отмечено", OnChanged));

    public static readonly DependencyProperty ActionsContentProperty = DependencyProperty.Register(
        nameof(ActionsContent), typeof(object), typeof(BatchActionBar),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty ClearSelectionCommandProperty = DependencyProperty.Register(
        nameof(ClearSelectionCommand), typeof(ICommand), typeof(BatchActionBar),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty ClearSelectionTextProperty = DependencyProperty.Register(
        nameof(ClearSelectionText), typeof(string), typeof(BatchActionBar),
        new PropertyMetadata("Снять отметки", OnChanged));

    private readonly TextBlock _counter;
    private readonly ContentControl _actionsHost;
    private readonly Button _clearButton;

    public BatchActionBar()
    {
        _counter = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        _counter.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _counter.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        _counter.SetResourceReference(TextBlock.ForegroundProperty, "AccentSoftTextBrush");
        AutomationProperties.SetAutomationId(_counter, "BatchSelectionCount");

        _actionsHost = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };

        _clearButton = new Button
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _clearButton.SetResourceReference(StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(_clearButton, "BatchClearSelectionButton");

        var panel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(_counter);
        panel.Children.Add(_actionsHost);
        panel.Children.Add(_clearButton);

        var border = new Border { Child = panel };
        border.SetResourceReference(StyleProperty, "BatchSelectionBorder");
        Content = border;
        UpdateVisuals();
    }

    public int SelectionCount
    {
        get => (int)GetValue(SelectionCountProperty);
        set => SetValue(SelectionCountProperty, value);
    }

    public string SelectionLabel
    {
        get => (string)GetValue(SelectionLabelProperty);
        set => SetValue(SelectionLabelProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }

    public ICommand? ClearSelectionCommand
    {
        get => (ICommand?)GetValue(ClearSelectionCommandProperty);
        set => SetValue(ClearSelectionCommandProperty, value);
    }

    public string ClearSelectionText
    {
        get => (string)GetValue(ClearSelectionTextProperty);
        set => SetValue(ClearSelectionTextProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((BatchActionBar)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        Visibility = SelectionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _counter.Text = $"{SelectionLabel}: {SelectionCount}";
        _actionsHost.Content = ActionsContent;
        _clearButton.Content = ClearSelectionText;
        _clearButton.Command = ClearSelectionCommand;
        _clearButton.Visibility = ClearSelectionCommand is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
