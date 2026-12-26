using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Views;

internal static class FeedbackDeliveryWindow
{
    internal static Window Start(Window owner, Guid reportId)
    {
        var window = DialogShell.CreateWindow(owner, "Отправка обращения", 520, 270, minWidth: 420, minHeight: 220);
        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(footer, Dock.Bottom);
        var cancel = new Button { Content = "Отменить отправку", MinWidth = 130, Margin = new Thickness(4) };
        var close = new Button { Content = "Закрыть", IsCancel = true, MinWidth = 90, Margin = new Thickness(4), IsEnabled = false };
        var issue = new Button { Content = "Открыть GitHub Issue", MinWidth = 150, Margin = new Thickness(4), Visibility = Visibility.Collapsed };
        footer.Children.Add(issue); footer.Children.Add(cancel); footer.Children.Add(close); root.Children.Add(footer);
        var body = new StackPanel();
        var status = new TextBlock { Text = "Подготавливаем защищённую отправку…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        var progress = new ProgressBar { Height = 16, Minimum = 0, Maximum = 100, IsIndeterminate = true };
        var detail = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        body.Children.Add(status); body.Children.Add(progress); body.Children.Add(detail); root.Children.Add(body);
        window.Content = root;
        var cancellation = new CancellationTokenSource();
        bool finished = false;
        cancel.Click += (_, _) => { cancel.IsEnabled = false; status.Text = "Отменяем. Локальные копии остаются в очереди…"; cancellation.Cancel(); };
        close.Click += (_, _) => window.Close();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && finished)
            {
                e.Handled = true;
                window.Close();
            }
        };
        close.IsEnabled = false;
        issue.Click += (_, _) =>
        {
            if (issue.Tag is string url) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        };
        window.Closed += (_, _) => { if (!finished) cancellation.Cancel(); };
        window.Loaded += (_, _) => _ = RunDelivery();
        window.Show();
        return window;

        async Task RunDelivery()
        {
            var reporter = new Progress<FeedbackUploadProgress>(item =>
            {
                status.Text = "Загружается: " + item.FileName;
                progress.IsIndeterminate = item.Total == 0;
                progress.Value = item.Total == 0 ? 0 : item.Uploaded * 100d / item.Total;
                detail.Text = $"{item.Uploaded / 1024d / 1024d:0.0} из {item.Total / 1024d / 1024d:0.0} МБ";
            });
            try
            {
                var store = new FeedbackStore();
                var credentials = new FeedbackCredentialStore();
                var report = await Task.Run(async () => await new FeedbackDeliveryService(store, credentials)
                    .SendAsync(reportId, reporter, cancellation.Token).ConfigureAwait(false), cancellation.Token);
                status.Text = $"Обращение {report.DisplayId} отправлено.";
                detail.Text = report.IssueUrl ?? "GitHub Issue зарегистрирован.";
                issue.Tag = report.IssueUrl;
                issue.Visibility = string.IsNullOrWhiteSpace(report.IssueUrl) ? Visibility.Collapsed : Visibility.Visible;
                progress.IsIndeterminate = false; progress.Value = 100;
            }
            catch (OperationCanceledException)
            { status.Text = "Отправка отменена. Обращение сохранено для повтора."; }
            catch (Exception ex)
            { status.Text = "Не удалось завершить отправку. Обращение осталось в локальной очереди."; detail.Text = ex.Message; }
            finally
            {
                finished = true;
                cancellation.Dispose();
                cancel.IsEnabled = false;
                close.IsEnabled = true;
            }
        }
    }
}
