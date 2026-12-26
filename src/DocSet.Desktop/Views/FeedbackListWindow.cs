using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using DocSet.Desktop.Feedback;
using DocSet.Desktop.Controls;

namespace DocSet.Desktop.Views;

internal static class FeedbackListWindow
{
    internal static void Show(Window owner)
    {
        var window = DialogShell.CreateWindow(owner, "Мои обращения", 850, 500, minWidth: 600, minHeight: 320);
        var store = new FeedbackStore();
        var reports = store.List().ToList();
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, Margin = new Thickness(12) };
        grid.Columns.Add(new DataGridTextColumn { Header = "Идентификатор", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.DisplayId)), Width = 170 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Название", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Тип", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.Kind)), Width = 120 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Версия", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.AppVersion)), Width = 110 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Создано", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.CreatedAt)) { StringFormat = "g" }, Width = 130 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Статус", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.Status)), Width = 110 });
        grid.Columns.Add(new DataGridTextColumn { Header = "GitHub Issue", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.IssueUrl)), Width = 180 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Рассмотрение", Binding = new System.Windows.Data.Binding(nameof(FeedbackReport.IssueState)), Width = 110 });
        grid.ItemsSource = reports;
        var root = new DockPanel();
        if (reports.Count == 0)
            root.Children.Add(new TextBlock { Text = "Пока нет сохранённых обращений.", Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center });
        else
        {
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
            DockPanel.SetDock(actions, Dock.Bottom);
            var retry = new Button { Content = "Повторить отправку…", Margin = new Thickness(4) };
            var refresh = new Button { Content = "Обновить статус Issue", Margin = new Thickness(4) };
            var open = new Button { Content = "Открыть GitHub Issue", Margin = new Thickness(4) };
            actions.Children.Add(retry); actions.Children.Add(refresh); actions.Children.Add(open);
            root.Children.Add(actions); root.Children.Add(grid);
            void SelectActions()
            {
                retry.IsEnabled = grid.SelectedItem is FeedbackReport { Status: FeedbackStatus.Failed or FeedbackStatus.Pending };
                bool hasIssue = grid.SelectedItem is FeedbackReport { IssueUrl: not null };
                refresh.IsEnabled = hasIssue; open.IsEnabled = hasIssue;
            }
            grid.SelectionChanged += (_, _) => SelectActions();
            retry.Click += (_, _) =>
            {
                if (grid.SelectedItem is not FeedbackReport report) return;
                var delivery = FeedbackDeliveryWindow.Start(window, report.Id);
                delivery.Closed += (_, _) => Reload();
            };
            open.Click += (_, _) =>
            {
                if (grid.SelectedItem is FeedbackReport { IssueUrl: { } url }) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            };
            refresh.Click += async (_, _) =>
            {
                if (grid.SelectedItem is not FeedbackReport { IssueUrl: not null } report) return;
                refresh.IsEnabled = false;
                try
                {
                    var relay = new RelayFeedbackClient(RelayFeedbackClient.ResolveBaseUrl(credentials: new FeedbackCredentialStore()));
                    string? state = await relay.GetIssueStateAsync(report.Id, CancellationToken.None);
                    store.Update(report.Id, current => current with { IssueState = state });
                    Reload();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
                { MessageBox.Show(window, ex.Message, "Статус GitHub Issue", MessageBoxButton.OK, MessageBoxImage.Warning); }
                finally { SelectActions(); }
            };
            void Reload()
            {
                reports.Clear(); reports.AddRange(store.List()); grid.Items.Refresh(); SelectActions();
            }
            SelectActions();
        }
        window.Content = root;
        window.ShowDialog();
    }
}
