using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using DocSet.Desktop.Controls;

namespace DocSet.Desktop.Views;

internal static class FileCenterUi
{
    public static Window Window(Window owner, string title, double width = 920, double height = 610) =>
        DialogShell.CreateWindow(owner, title, width, height, minWidth: 420, minHeight: 330);

    public static void SetContent(Window window, UIElement body)
    {
        var close = new Button { Content = "Закрыть", IsCancel = true };
        close.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(close, "CloseFileCenter");
        window.Content = DialogShell.BuildLayout(window.Title, null, body, [close]);
    }

    public static DataGrid Table(string name)
    {
        var table = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, EnableColumnVirtualization = true,
            EnableRowVirtualization = true, CanUserAddRows = false, SelectionUnit = DataGridSelectionUnit.FullRow,
            SelectionMode = DataGridSelectionMode.Extended
        };
        VirtualizingPanel.SetVirtualizationMode(table, VirtualizationMode.Recycling);
        table.SetResourceReference(FrameworkElement.StyleProperty, "ActsDataGrid");
        AutomationProperties.SetName(table, name);
        return table;
    }

    public static void Column(DataGrid table, string title, string property, double width, string? format = null)
    {
        table.Columns.Add(new DataGridTextColumn
        {
            Header = title, Binding = new Binding(property) { StringFormat = format }, SortMemberPath = property, Width = width,
            ElementStyle = (Style)table.FindResource("CellText"),
        });
    }

    public static Button Button(Panel parent, string label, RoutedEventHandler? action = null)
    {
        var button = new Button { Content = label };
        button.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        if (action is not null) button.Click += action;
        parent.Children.Add(button);
        return button;
    }

    public static void Place(DockPanel layout, UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        layout.Children.Add(element);
    }

    public static bool IsOperationError(Exception error) => error is IOException or UnauthorizedAccessException
        or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or System.Data.Common.DbException;

    public static T? Run<T>(Window owner, string title, Func<CancellationToken, IProgress<double>, T> operation,
        bool cancellable = true) where T : class
    {
        var window = Window(owner, title, 460, 338);
        var panel = new StackPanel();
        var metrics = new ProgressBar { Height = 10, Minimum = 0, Maximum = 100, IsIndeterminate = true };
        AutomationProperties.SetName(metrics, title);
        var status = new TextBlock { Text = "Выполняется…", Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        panel.Children.Add(metrics);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var cancel = new Button { Content = "Отменить" };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        cancel.Click += (_, _) => cancellation.Cancel();
        cancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        window.Content = DialogShell.BuildLayout(title, null, panel, [cancel]);
        T? result = null;
        string? error = null;
        bool finished = false;
        window.Closing += (_, args) =>
        {
            if (finished) return;
            args.Cancel = true;
            if (cancellable) cancellation.Cancel();
        };
        window.Loaded += async (_, _) =>
        {
            var progress = new Progress<double>(value => { metrics.IsIndeterminate = false; metrics.Value = value; });
            try { result = await Task.Run(() => operation(token, progress), token); }
            catch (OperationCanceledException) { }
            catch (Exception failure) when (IsOperationError(failure)) { error = failure.Message; }
            finally { finished = true; window.Close(); }
        };
        window.ShowDialog();
        if (error is not null) MessageBox.Show(owner, error, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return result;
    }
}
