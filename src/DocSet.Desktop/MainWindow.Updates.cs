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
    private Window? _updateProgressWindow;
    private TextBlock? _updateProgressStatus;
    private ProgressBar? _updateProgressBar;
    private TextBlock? _updateProgressDetail;

    private void ShowUpdateProgress(string status, int? percent = null, string? detail = null)
    {
        if (_updateProgressWindow is null || !_updateProgressWindow.IsLoaded)
        {
            var body = new StackPanel { Margin = new Thickness(16) };
            _updateProgressStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            _updateProgressBar = new ProgressBar { Height = 16, Minimum = 0, Maximum = 100, IsIndeterminate = true };
            _updateProgressDetail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.8 };
            body.Children.Add(_updateProgressStatus);
            body.Children.Add(_updateProgressBar);
            body.Children.Add(_updateProgressDetail);
            _updateProgressWindow = new Window
            {
                Title = "Обновление DocSet",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 420,
                Height = 165,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Content = body,
            };
            _updateProgressWindow.Closed += (_, _) =>
            {
                _updateProgressWindow = null;
                _updateProgressStatus = null;
                _updateProgressBar = null;
                _updateProgressDetail = null;
            };
            _updateProgressWindow.Show();
        }
        else if (!_updateProgressWindow.IsVisible)
        {
            _updateProgressWindow.Show();
        }

        if (_updateProgressStatus is not null) _updateProgressStatus.Text = status;
        if (_updateProgressBar is not null)
        {
            _updateProgressBar.IsIndeterminate = percent is null;
            if (percent is int value) _updateProgressBar.Value = Math.Clamp(value, 0, 100);
        }
        if (_updateProgressDetail is not null) _updateProgressDetail.Text = detail ?? "";
    }

    private void CloseUpdateProgress()
    {
        if (_updateProgressWindow is { IsLoaded: true } window)
            window.Close();
    }

    internal async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_updateBusy)
        {
            if (interactive)
            {
                if (_updateProgressWindow is { IsLoaded: true } active)
                    active.Activate();
                else
                    ShowUpdateProgress("Проверка или загрузка обновления выполняется…", detail: "Подождите завершения текущей операции.");
            }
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
                    UpdateMessage($"Установленная версия: {ReleaseUpdates.BuildVersion}\n\nОбновления доступны для DocSet, установленного из Setup.exe.");
                return;
            }

            if (interactive) ShowUpdateProgress("Проверка наличия обновлений…");
            var update = await manager.CheckForUpdatesAsync().WaitAsync(closing);
            var asset = update?.TargetFullRelease;
            if (asset is not null && (!string.Equals(asset.PackageId, manager.AppId, StringComparison.Ordinal) ||
                                     string.IsNullOrWhiteSpace(asset.SHA256)))
                throw new InvalidDataException("Источник вернул пакет другого приложения или без SHA-256.");
            MenuCheckUpdates.Header = asset is null ? "Проверить обновления…" : $"Проверить обновления… ({asset.Version})";
            if (!interactive) return;

            CloseUpdateProgress();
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
            ShowUpdateProgress($"Загрузка DocSet {asset.Version}…", 0, "0%");
            using var download = CancellationTokenSource.CreateLinkedTokenSource(closing);
            download.CancelAfter(TimeSpan.FromMinutes(10));
            await manager.DownloadUpdatesAsync(
                update!,
                progress: percent => Dispatcher.BeginInvoke(() =>
                    ShowUpdateProgress($"Загрузка DocSet {asset.Version}…", percent, $"{percent}%")),
                cancelToken: download.Token);
            ShowUpdateProgress($"Обновление DocSet {asset.Version} загружено", 100, "Готово к установке.");
            MenuCheckUpdates.Header = $"Проверить обновления… ({asset.Version})";
            CloseUpdateProgress();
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
                CloseUpdateProgress();
                MenuCheckUpdates.Header = "Проверить обновления…";
                if (interactive)
                    UpdateMessage($"Установленная версия: {ReleaseUpdates.BuildVersion}\n\n" +
                        "Обновление недоступно. Проверьте подключение к интернету и повторите проверку.");
            }
        }
        finally
        {
            CloseUpdateProgress();
            _updateBusy = false;
        }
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

    private void UpdateMessage(string message) => MessageBox.Show(this, message, "Обновление DocSet");
}
