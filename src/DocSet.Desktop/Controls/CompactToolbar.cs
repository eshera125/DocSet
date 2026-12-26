using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

namespace DocSet.Desktop.Controls;

/// <summary>Компактная панель инструментов таблицы с областью основных команд и меню дополнительных действий (⋯).</summary>
[ContentProperty(nameof(PrimaryContent))]
public sealed class CompactToolbar : UserControl
{
    public static readonly DependencyProperty PrimaryContentProperty = DependencyProperty.Register(
        nameof(PrimaryContent), typeof(object), typeof(CompactToolbar),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty TrailingContentProperty = DependencyProperty.Register(
        nameof(TrailingContent), typeof(object), typeof(CompactToolbar),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty OverflowMenuProperty = DependencyProperty.Register(
        nameof(OverflowMenu), typeof(ContextMenu), typeof(CompactToolbar),
        new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty OverflowToolTipProperty = DependencyProperty.Register(
        nameof(OverflowToolTip), typeof(string), typeof(CompactToolbar),
        new PropertyMetadata("Дополнительные действия", OnChanged));

    private readonly ContentControl _primaryHost;
    private readonly ContentControl _trailingHost;
    private readonly Button _overflowButton;

    public CompactToolbar()
    {
        _primaryHost = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _trailingHost = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };

        _overflowButton = new Button
        {
            Content = "⋯",
            Width = 26,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        _overflowButton.SetResourceReference(StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(_overflowButton, "ToolbarOverflowButton");
        AutomationProperties.SetName(_overflowButton, "Дополнительные действия");
        _overflowButton.Click += (_, _) =>
        {
            if (OverflowMenu is not { } menu) return;
            menu.PlacementTarget = _overflowButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_overflowButton, Dock.Right);
        dock.Children.Add(_overflowButton);
        DockPanel.SetDock(_trailingHost, Dock.Right);
        dock.Children.Add(_trailingHost);
        dock.Children.Add(_primaryHost);

        var border = new Border { Child = dock };
        border.SetResourceReference(StyleProperty, "TableToolbarBorder");
        Content = border;
        UpdateVisuals();
    }

    public object? PrimaryContent
    {
        get => GetValue(PrimaryContentProperty);
        set => SetValue(PrimaryContentProperty, value);
    }

    public object? TrailingContent
    {
        get => GetValue(TrailingContentProperty);
        set => SetValue(TrailingContentProperty, value);
    }

    public ContextMenu? OverflowMenu
    {
        get => (ContextMenu?)GetValue(OverflowMenuProperty);
        set => SetValue(OverflowMenuProperty, value);
    }

    public string OverflowToolTip
    {
        get => (string)GetValue(OverflowToolTipProperty);
        set => SetValue(OverflowToolTipProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((CompactToolbar)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        _primaryHost.Content = PrimaryContent;
        _trailingHost.Content = TrailingContent;
        _trailingHost.Visibility = TrailingContent is null ? Visibility.Collapsed : Visibility.Visible;
        _overflowButton.ContextMenu = OverflowMenu;
        _overflowButton.ToolTip = OverflowToolTip;
        _overflowButton.Visibility = OverflowMenu is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
