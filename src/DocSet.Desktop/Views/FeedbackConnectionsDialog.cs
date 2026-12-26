using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Views;

internal static class FeedbackConnectionsDialog
{
    internal static void Show(Window owner)
    {
        var credentials = new FeedbackCredentialStore();
        var settings = credentials.ReadSettings();
        var window = DialogShell.CreateWindow(owner, "Обратная связь · подключения", 640, 470, minWidth: 500, minHeight: 400);
        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var save = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 100, Margin = new Thickness(4) };
        var close = new Button { Content = "Закрыть", IsCancel = true, MinWidth = 90, Margin = new Thickness(4) };
        buttons.Children.Add(save); buttons.Children.Add(close); root.Children.Add(buttons);
        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        void AddLabel(string text) => body.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 3) });
        AddLabel("Google OAuth Client ID (Desktop app)");
        var clientId = new TextBox { Text = settings.GoogleClientId ?? "", MaxLength = 256, Height = 30 };
        AutomationProperties.SetAutomationId(clientId, "FeedbackGoogleClientId"); body.Children.Add(clientId);
        AddLabel("Google OAuth Client Secret (необязательно)");
        var googleSecret = new PasswordBox { MaxLength = 512, Height = 30 };
        AutomationProperties.SetAutomationId(googleSecret, "FeedbackGoogleClientSecret"); body.Children.Add(googleSecret);
        var googleSecretStatus = new TextBlock
        {
            Text = credentials.HasGoogleClientSecret ? "Client secret сохранён под DPAPI" : "Client secret не сохранён; для Desktop app обычно не требуется.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2),
        };
        body.Children.Add(googleSecretStatus);
        var removeGoogleSecret = new Button { Content = "Удалить сохранённый Google client secret" };
        removeGoogleSecret.Click += (_, _) =>
        {
            credentials.RemoveGoogleClientSecret();
            googleSecret.Clear();
            googleSecretStatus.Text = "Client secret не сохранён; для Desktop app обычно не требуется.";
        };
        body.Children.Add(removeGoogleSecret);
        AddLabel("Идентификатор приватной папки Google Drive");
        var folderId = new TextBox { Text = settings.DriveFolderId ?? "", MaxLength = 256, Height = 30 };
        AutomationProperties.SetAutomationId(folderId, "FeedbackDriveFolderId"); body.Children.Add(folderId);
        body.Children.Add(new TextBlock
        {
            Text = "Оставьте поле пустым и нажмите «Создать или проверить целевую папку», чтобы использовать приватную папку DocSet. " +
                "Для уже существующей папки приложению должен быть предоставлен доступ в Google Drive.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        var driveStatus = new TextBlock { Text = credentials.HasDriveRefreshToken ? "Google Drive: сохранён защищённый refresh token" : "Google Drive не подключён", Margin = new Thickness(0, 5, 0, 10) };
        body.Children.Add(driveStatus);
        AddLabel("Отдельный GitHub Personal Access Token для Issues");
        var token = new PasswordBox { MaxLength = 256, Height = 30 };
        AutomationProperties.SetAutomationId(token, "FeedbackGitHubIssuesToken"); body.Children.Add(token);
        var githubStatus = new TextBlock { Text = credentials.HasIssuesToken ? "Токен GitHub Issues защищён DPAPI" : "GitHub Issues не подключён", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 10) };
        body.Children.Add(new TextBlock { Text = "Нужны права Issues read/write только для приватного репозитория DocSet. Не используйте токен Velopack.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 2) });
        body.Children.Add(githubStatus);
        var githubActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var checkGitHub = new Button { Content = "Проверить GitHub Issues", Margin = new Thickness(0, 0, 6, 0) };
        var removeGitHub = new Button { Content = "Удалить сохранённый PAT" };
        githubActions.Children.Add(checkGitHub); githubActions.Children.Add(removeGitHub); body.Children.Add(githubActions);
        checkGitHub.Click += async (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(token.Password)) FeedbackCredentialStore.ValidateIssuesToken(token.Password);
                credentials.SaveConnection(new FeedbackConnectionSettings(EmptyToNull(clientId.Text), EmptyToNull(folderId.Text)), token.Password);
                await new GitHubIssuesClient(credentials).CheckConnectionAsync(CancellationToken.None);
                githubStatus.Text = "Доступ к GitHub Issues проверен.";
                status.Text = "Приватный репозиторий доступен.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or System.Security.Cryptography.CryptographicException)
            { MessageBox.Show(window, ex.Message, "GitHub Issues", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        removeGitHub.Click += (_, _) =>
        {
            if (MessageBox.Show(window, "Удалить только локально сохранённый GitHub PAT? Владелец может отозвать его отдельно в GitHub.", "GitHub Issues", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            credentials.RemoveIssuesToken();
            token.Clear();
            githubStatus.Text = "GitHub Issues не подключён";
        };
        body.Children.Add(new TextBlock { Text = "Refresh token и GitHub token сохраняются отдельно от настроек UI под DPAPI текущего пользователя. Drive запрашивает только scope drive.file; доступ к папке не открывается публично.", TextWrapping = TextWrapping.Wrap });
        var driveActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var connectDrive = new Button { Content = "Подключить Google Drive…", Margin = new Thickness(0, 0, 6, 0) };
        var checkDrive = new Button { Content = "Проверить подключение", Margin = new Thickness(0, 0, 6, 0) };
        var createFolder = new Button { Content = "Создать или проверить целевую папку" };
        driveActions.Children.Add(connectDrive); driveActions.Children.Add(checkDrive); driveActions.Children.Add(createFolder); body.Children.Add(driveActions);
        body.Children.Add(status);
        connectDrive.Click += async (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(token.Password)) FeedbackCredentialStore.ValidateIssuesToken(token.Password);
                SaveGoogleSecretIfEntered();
                credentials.SaveConnection(new FeedbackConnectionSettings(EmptyToNull(clientId.Text), EmptyToNull(folderId.Text)), token.Password);
                connectDrive.IsEnabled = false;
                var api = new GoogleDriveApi(credentials);
                await api.ConnectAsync(CancellationToken.None);
                await api.CheckConnectionAsync(CancellationToken.None);
                driveStatus.Text = "Google Drive: подключение проверено";
                status.Text = "Google Drive подключён через OAuth scope drive.file. Refresh token сохранён под DPAPI.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException or InvalidOperationException or HttpRequestException or TimeoutException)
            { MessageBox.Show(window, ex.Message, "Google Drive", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { connectDrive.IsEnabled = true; }
        };
        checkDrive.Click += async (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(token.Password)) FeedbackCredentialStore.ValidateIssuesToken(token.Password);
                SaveGoogleSecretIfEntered();
                credentials.SaveConnection(new FeedbackConnectionSettings(EmptyToNull(clientId.Text), EmptyToNull(folderId.Text)), token.Password);
                var api = new GoogleDriveApi(credentials);
                await api.CheckConnectionAsync(CancellationToken.None);
                status.Text = "Подключение Google Drive проверено.";
                driveStatus.Text = "Google Drive: подключение проверено";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException or System.Security.Cryptography.CryptographicException)
            { MessageBox.Show(window, ex.Message, "Google Drive", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        createFolder.Click += async (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(token.Password)) FeedbackCredentialStore.ValidateIssuesToken(token.Password);
                SaveGoogleSecretIfEntered();
                credentials.SaveConnection(new FeedbackConnectionSettings(EmptyToNull(clientId.Text), EmptyToNull(folderId.Text)), token.Password);
                var folder = await new GoogleDriveApi(credentials).EnsureRootFolderAsync(CancellationToken.None);
                folderId.Text = folder.Id;
                status.Text = "Папка доступна и приватна. Ссылка: " + folder.WebLink;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException or System.Security.Cryptography.CryptographicException)
            { MessageBox.Show(window, ex.Message, "Google Drive", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        save.Click += (_, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(token.Password)) FeedbackCredentialStore.ValidateIssuesToken(token.Password);
                SaveGoogleSecretIfEntered();
                credentials.SaveConnection(new FeedbackConnectionSettings(EmptyToNull(clientId.Text), EmptyToNull(folderId.Text)), token.Password);
                window.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
            { MessageBox.Show(window, ex.Message, "Настройки обратной связи", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        void SaveGoogleSecretIfEntered()
        {
            if (string.IsNullOrWhiteSpace(googleSecret.Password)) return;
            credentials.SaveGoogleClientSecret(googleSecret.Password);
            googleSecret.Clear();
            googleSecretStatus.Text = "Client secret сохранён под DPAPI";
        }
        window.Content = root;
        window.ShowDialog();
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
