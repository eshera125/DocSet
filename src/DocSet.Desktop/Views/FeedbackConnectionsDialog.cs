using System.IO;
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
        var window = DialogShell.CreateWindow(owner, "Сервер обратной связи", 540, 250, minWidth: 440, minHeight: 220);
        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var save = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 100, Margin = new Thickness(4) };
        var close = new Button { Content = "Закрыть", IsCancel = true, MinWidth = 90, Margin = new Thickness(4) };
        buttons.Children.Add(save); buttons.Children.Add(close); root.Children.Add(buttons);

        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = "Обращения отправляются напрямую на сервер поддержки DocSet — токены и вход в Google не требуются.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        body.Children.Add(new TextBlock
        {
            Text = "Адрес сервера (необязательно, по умолчанию " + RelayFeedbackClient.DefaultBaseUrl + ")",
            Margin = new Thickness(0, 4, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        });
        var relayUrl = new TextBox { Text = settings.RelayUrl ?? "", MaxLength = 256, Height = 30 };
        AutomationProperties.SetAutomationId(relayUrl, "FeedbackRelayUrl");
        body.Children.Add(relayUrl);
        body.Children.Add(new TextBlock
        {
            Text = "Оставьте поле пустым, чтобы использовать основной сервер. Также поддерживается переменная окружения " + RelayFeedbackClient.BaseUrlEnvVar + ".",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Opacity = 0.8,
        });
        root.Children.Add(body);

        save.Click += (_, _) =>
        {
            try
            {
                string? url = string.IsNullOrWhiteSpace(relayUrl.Text) ? null : relayUrl.Text.Trim();
                if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
                    throw new ArgumentException("Укажите корректный URL сервера (https://…).");
                credentials.SaveSettings(settings with { RelayUrl = url });
                window.DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { MessageBox.Show(window, ex.Message, "Сервер обратной связи", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };

        window.Content = root;
        window.ShowDialog();
    }
}
