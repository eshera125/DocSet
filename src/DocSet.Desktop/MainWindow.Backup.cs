using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop;

public partial class MainWindow
{
    internal static WorkspaceBackup RecoveryService()
    {
        var assembly = typeof(MainWindow).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "unknown";
        return new(version, version.Split('+', 2) is [_, var sha] && sha.Length == 40 ? sha : null);
    }

    private async void OnBackupWorkspace(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell) return;
        if (!shell.CanBackupWorkspace)
        {
            MessageBox.Show(this, "Закройте объект и дождитесь завершения фоновых операций.", "Резервная копия");
            return;
        }
        if (PickRecoveryDestination("Резервная копия DocSet", "DocSet-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss")) is not { } target)
            return;
        var external = MessageBox.Show(this, "Если к области подключены внешние рабочие базы, включить их в копию? " +
            "При исключении внешних баз архив будет отмечен как неполный.", "Внешние рабочие базы",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (external == MessageBoxResult.Cancel) return;
        await RunWorkspaceRecovery("Резервная копия", target, progress => RecoveryService().Create(shell.WorkspaceRoot, target,
            external == MessageBoxResult.Yes ? ExternalDatabaseBackup.Include : ExternalDatabaseBackup.Exclude, progress));
    }

    private async void OnRestoreWorkspace(object sender, RoutedEventArgs e)
    {
        if (Dialogs.PickFolder(this, "Папка резервной копии DocSet с манифестом") is not { } source ||
            PickRecoveryDestination("Восстановленная область DocSet", "DocSet-восстановлено-" + DateTime.Now.ToString("yyyy-MM-dd")) is not { } target)
            return;
        await RunWorkspaceRecovery("Восстановление", target, progress => RecoveryService().Restore(source, target, progress));
    }

    private string? PickRecoveryDestination(string title, string suggested)
    {
        if (Dialogs.PickFolder(this, "Родительская папка назначения") is not { } parent ||
            NewObjectDialog.AskName(this, title, suggested) is not { } name)
            return null;
        if (Application.Objects.StoragePath.IsWindowsSegment(name))
        {
            string target = Path.Combine(parent, name);
            if (!Updates.ReleaseUpdates.IsInstallationPath(target)) return target;
            MessageBox.Show(this, "Выберите папку за пределами каталога программы.", title);
            return null;
        }
        MessageBox.Show(this, "Укажите допустимое имя новой папки.", title);
        return null;
    }

    private async Task RunWorkspaceRecovery(string title, string target, Func<IProgress<string>, WorkspaceBackupManifest> operation)
    {
        var step = new TextBlock { Text = "Проверка состава области…", Margin = new Thickness(15), TextWrapping = TextWrapping.Wrap };
        var status = new Window
        {
            Owner = this, Title = title, Width = 460, SizeToContent = SizeToContent.Height,
            Content = step, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        bool running = true;
        status.Closing += (_, args) => args.Cancel = running;
        IsEnabled = false;
        status.Show();
        var shell = DataContext as ShellViewModel;
        var bgTask = shell?.StartBackgroundTask("Хранение", title, "Проверка состава области…", isModal: true);
        var progress = new Progress<string>(text =>
        {
            step.Text = text;
            if (bgTask is not null) shell?.UpdateBackgroundTask(bgTask, text);
        });
        string message;
        var finalState = BackgroundTaskState.Completed;
        string finalDetail = "Готово.";
        try
        {
            var manifest = await Task.Run(() => operation(progress));
            message = $"Проверка завершена. Папка готова:\n{target}\n\n" +
                $"Рабочих баз: {manifest.Objects.Length}, строительств: {manifest.Constructions.Length}.";
            if (manifest.ExternalDatabases.Length > 0)
                message += "\n" + string.Join("\n", manifest.ExternalDatabases.Select(item =>
                    item.Name + (item.IncludedFolder is null ? " — исключена" : " — включена")));
            if (!manifest.Complete) message += "\n\nКопия неполная. Подробности в манифесте.";
            finalState = manifest.Complete ? BackgroundTaskState.Completed : BackgroundTaskState.Warning;
            finalDetail = $"Баз: {manifest.Objects.Length}, строительств: {manifest.Constructions.Length}" +
                (manifest.Complete ? "" : " (неполная копия)");
        }
        catch (Exception error) when (Application.Objects.StorageRecovery.IsRecoveryError(error) ||
                                      error is ArgumentException or InvalidDataException or FormatException or NotSupportedException)
        {
            message = error.Message;
            finalState = BackgroundTaskState.Failed;
            finalDetail = error.Message;
        }
        finally
        {
            if (bgTask is not null) shell?.FinishBackgroundTask(bgTask, finalState, finalDetail);
            running = false;
            status.Close();
            IsEnabled = true;
        }
        MessageBox.Show(this, message, title);
    }
}
