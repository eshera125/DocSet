using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocSet.Desktop.Views;

namespace DocSet.Desktop.Controls;

/// <summary>Общий шаблон модального диалогового окна DocSet в едином стиле Compact (шапка, тело, нижняя панель действий).</summary>
public static class DialogShell
{
    public static Window CreateWindow(Window? owner, string title, double width, double height,
        double minWidth = 380, double minHeight = 240, bool resizeable = true)
    {
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Width = width,
            Height = height,
            MinWidth = minWidth,
            MinHeight = minHeight,
            ShowInTaskbar = false,
            ResizeMode = resizeable ? ResizeMode.CanResize : ResizeMode.NoResize,
            WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        window.SetResourceReference(FrameworkElement.StyleProperty, "WindowSurface");
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };
        Dialogs.FitToWorkArea(window);
        return window;
    }

    public static DockPanel BuildLayout(string heading, string? subtitle, UIElement body,
        IEnumerable<UIElement> footerButtons, UIElement? footerLeft = null)
    {
        var layout = new DockPanel { LastChildFill = true };
        layout.SetResourceReference(Panel.BackgroundProperty, "AppBackgroundBrush");

        var titleStack = new StackPanel();
        var titleBlock = new TextBlock { Text = heading, TextTrimming = TextTrimming.CharacterEllipsis };
        titleBlock.SetResourceReference(FrameworkElement.StyleProperty, "SectionHeadingText");
        titleStack.Children.Add(titleBlock);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subtitleBlock = new TextBlock
            {
                Text = subtitle,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            };
            subtitleBlock.SetResourceReference(FrameworkElement.StyleProperty, "SubtitleText");
            titleStack.Children.Add(subtitleBlock);
        }

        var header = new Border { Child = titleStack };
        header.SetResourceReference(FrameworkElement.StyleProperty, "DialogHeaderBorder");
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var footerDock = new DockPanel { LastChildFill = true };
        var rightButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        foreach (var button in footerButtons)
        {
            if (button is FrameworkElement fe && fe.Margin == default)
                fe.Margin = new Thickness(6, 0, 0, 0);
            rightButtons.Children.Add(button);
        }
        DockPanel.SetDock(rightButtons, Dock.Right);
        footerDock.Children.Add(rightButtons);
        if (footerLeft is not null)
            footerDock.Children.Add(footerLeft);

        var footer = new Border { Child = footerDock };
        footer.SetResourceReference(FrameworkElement.StyleProperty, "DialogFooterBorder");
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);

        var contentHost = new Border { Padding = new Thickness(12), Child = body };
        layout.Children.Add(contentHost);
        return layout;
    }
}
