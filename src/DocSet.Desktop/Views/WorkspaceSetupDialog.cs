using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Updates;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

internal static class WorkspaceSetupDialog
{
    internal static string? Show(Window? owner, string proposedRoot, Func<string, bool> accept)
    {
        const string title = "Рабочая папка DocSet";
        var window = DialogShell.CreateWindow(owner, title, 600, 330);
        window.ShowInTaskbar = owner is null;
        AutomationProperties.SetAutomationId(window, "WorkspaceSetupDialog");

        var path = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        path.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        AutomationProperties.SetAutomationId(path, "WorkspaceSetupPath");
        AutomationProperties.SetName(path, "Полный путь рабочей папки");
        var browse = new Button { Content = "Выбрать папку…", HorizontalAlignment = HorizontalAlignment.Left };
        browse.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");

        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        warning.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        var acknowledged = new CheckBox { Content = "Использовать эту папку", Margin = new Thickness(0, 4, 0, 0) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        var confirm = new Button { Content = "Подтвердить", IsDefault = true };
        confirm.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(confirm, "WorkspaceSetupConfirm");

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = "Полный путь рабочей папки" });
        body.Children.Add(path);
        body.Children.Add(browse);
        body.Children.Add(warning);
        body.Children.Add(acknowledged);
        body.Children.Add(error);

        string?[] syncRoots = [Environment.GetEnvironmentVariable("OneDrive"),
            Environment.GetEnvironmentVariable("OneDriveConsumer"), Environment.GetEnvironmentVariable("OneDriveCommercial")];

        void UpdateSelection(string folder)
        {
            path.Text = Path.GetFullPath(folder);
            error.Text = "";
            bool synchronized = WorkspaceStartup.LooksSynchronized(path.Text, syncRoots);
            warning.Text = "Папка может синхронизироваться с облаком. Синхронизация открытой базы SQLite может повредить данные. Выберите локальную папку или подтвердите выбор.";
            warning.Visibility = acknowledged.Visibility = synchronized ? Visibility.Visible : Visibility.Collapsed;
            acknowledged.IsChecked = false;
            confirm.IsEnabled = !synchronized;
        }

        browse.Click += (_, _) =>
        {
            if (Dialogs.PickFolder(window, title, path.Text) is { } folder) UpdateSelection(folder);
        };
        acknowledged.Checked += (_, _) => confirm.IsEnabled = true;
        acknowledged.Unchecked += (_, _) => confirm.IsEnabled = false;
        confirm.Click += (_, _) =>
        {
            try
            {
                WorkspaceStartup.VerifySelection(path.Text, ReleaseUpdates.IsInstallationPath);
                if (accept(path.Text)) window.DialogResult = true;
            }
            catch (Exception failure) when (WorkspaceStartup.IsSelectionError(failure))
            {
                error.Text = failure.Message;
            }
        };
        UpdateSelection(proposedRoot);

        window.Content = DialogShell.BuildLayout(title,
            "Здесь хранятся объекты и общая библиотека. Можно выбрать существующую рабочую папку.",
            new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, [cancel, confirm]);
        return window.ShowDialog() == true ? path.Text : null;
    }
}
