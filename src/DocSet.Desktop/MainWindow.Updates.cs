using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Updates;
using DocSet.Desktop.ViewModels;
using Velopack;

namespace DocSet.Desktop;

public partial class MainWindow
{
    private readonly ReleaseUpdates _releaseUpdates = new();
    private readonly CancellationTokenSource _updateLifetime = new();
    private bool _updateBusy;
    private (UpdateManager Manager, VelopackAsset Asset)? _approvedUpdate;

    internal async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_updateBusy)
        {
            if (interactive) UpdateMessage("Проверка или загрузка обновления уже выполняется.");
            return;
        }

        _updateBusy = true;
        CancellationToken closing = _updateLifetime.Token;
        try
        {
            var manager = _releaseUpdates.OpenManager();
            if (manager is null)
            {
                if (interactive)
                    UpdateMessage($"Установленная версия: {ReleaseUpdates.BuildVersion}\n\n" +
                        (new UpdateManager(ReleaseUpdates.Repository).AppId == ReleaseUpdates.ProductionId
                            ? "Добавьте токен в меню «Справка → Доступ к обновлениям»."
                            : "Обновления доступны для DocSet, установленного из Setup.exe."));
                return;
            }

            var update = await manager.CheckForUpdatesAsync().WaitAsync(closing);
            var asset = update?.TargetFullRelease;
            if (asset is not null && (!string.Equals(asset.PackageId, manager.AppId, StringComparison.Ordinal) ||
                                     string.IsNullOrWhiteSpace(asset.SHA256)))
                throw new InvalidDataException("Источник вернул пакет другого приложения или без SHA-256.");
            MenuCheckUpdates.Header = asset is null ? "Проверить обновления…" : $"Проверить обновления… ({asset.Version})";
            if (!interactive) return;

            string version = $"Установленная версия: {manager.CurrentVersion}";
            if (asset is null)
            {
                UpdateMessage($"{version}\nДоступная версия: {manager.CurrentVersion}\n\nОбновлений нет.");
                return;
            }
            if (!ShowUpdateNotes(version, asset)) return;
            if (!CanInstallUpdate(out string reason))
            {
                UpdateMessage(reason);
                return;
            }

            MenuCheckUpdates.Header = $"Загрузка обновления {asset.Version}…";
            using var download = CancellationTokenSource.CreateLinkedTokenSource(closing);
            download.CancelAfter(TimeSpan.FromMinutes(10));
            await manager.DownloadUpdatesAsync(update!, cancelToken: download.Token);
            MenuCheckUpdates.Header = $"Проверить обновления… ({asset.Version})";
            if (!CanInstallUpdate(out reason))
            {
                UpdateMessage(reason);
                return;
            }
            if (MessageBox.Show(this, $"Установить DocSet {asset.Version} и перезапустить программу?",
                    "Обновление DocSet", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            _approvedUpdate = (manager, asset);
            Close();
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or
                                      CryptographicException or OperationCanceledException or Velopack.Exceptions.ChecksumFailedException or
                                      Velopack.Exceptions.AcquireLockFailedException or InvalidOperationException or
                                      ArgumentException or System.Text.Json.JsonException)
        {
            if (!closing.IsCancellationRequested)
            {
                MenuCheckUpdates.Header = "Проверить обновления…";
                if (interactive)
                    UpdateMessage($"Установленная версия: {ReleaseUpdates.BuildVersion}\n\n" +
                        "Обновление недоступно. Проверьте сеть и доступ токена к приватному репозиторию, затем повторите проверку.");
            }
        }
        finally { _updateBusy = false; }
    }

    private bool CanInstallUpdate(out string reason)
    {
        if (DataContext is not ShellViewModel shell ||
            System.Windows.Application.Current.Windows.OfType<Window>().Any(window => window != this && window.IsVisible) ||
            _recognitionRetention.Any(task => !task.IsCompleted))
        {
            reason = "Закройте открытые диалоги и дождитесь завершения операций перед обновлением.";
            return false;
        }
        reason = shell.UpdateBlockReason() ?? "";
        return reason.Length == 0;
    }

    private bool ShowUpdateNotes(string installedVersion, VelopackAsset asset)
    {
        var panel = new DockPanel { Margin = new Thickness(16) };
        var versions = new TextBlock { Text = $"{installedVersion}\nДоступная версия: {asset.Version}", Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(versions, Dock.Top);
        panel.Children.Add(versions);
        var download = new Button { Content = "Загрузить обновление", IsDefault = true, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(download, "DownloadUpdateButton");
        DockPanel.SetDock(download, Dock.Bottom);
        panel.Children.Add(download);
        panel.Children.Add(new TextBox
        {
            Text = string.IsNullOrWhiteSpace(asset.NotesMarkdown) ? "Описание изменений отсутствует." : asset.NotesMarkdown,
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        var dialog = new Window
        {
            Title = "Изменения в обновлении DocSet", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560, Height = 350, Content = panel, ShowInTaskbar = false
        };
        download.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true;
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(interactive: true);

    private void OnUpdateAccess(object sender, RoutedEventArgs e)
    {
        if (ReleaseUpdates.IsTestInstallation)
        {
            UpdateMessage("Тестовый канал использует локальный источник обновлений.");
            return;
        }
        if (_updateBusy)
        {
            UpdateMessage("Дождитесь завершения проверки или загрузки обновления.");
            return;
        }
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Целевой репозиторий: eshera125/DocSet\nFine-grained token: Contents → Read-only.\n" +
                (_releaseUpdates.HasToken ? "Токен сохранён для этого пользователя Windows." : "Токен отсутствует."),
            Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
        });
        var token = new PasswordBox();
        AutomationProperties.SetName(token, "Fine-grained token GitHub");
        panel.Children.Add(token);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var remove = new Button { Content = "Удалить токен", IsEnabled = _releaseUpdates.HasToken, Margin = new Thickness(0, 8, 8, 0) };
        var save = new Button { Content = "Сохранить", IsDefault = true, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(remove);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Доступ к обновлениям DocSet", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 485, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Content = panel
        };
        save.Click += (_, _) => ChangeToken(() => _releaseUpdates.SaveToken(token.Password));
        remove.Click += (_, _) => ChangeToken(_releaseUpdates.RemoveToken);
        dialog.ShowDialog();

        void ChangeToken(Action action)
        {
            try
            {
                action();
                token.Clear();
                MenuCheckUpdates.Header = "Проверить обновления…";
                dialog.Close();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
            {
                MessageBox.Show(dialog, "Не удалось изменить токен. Проверьте формат fine-grained token и доступ к профилю Windows.", "DocSet");
            }
        }
    }

    private void UpdateMessage(string message) => MessageBox.Show(this, message, "Обновление DocSet");
}
