using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DocSet.Application.Grid;

namespace DocSet.Desktop.Views;

internal static class GridFindWindow
{
    internal sealed record Preview(GridBulkSummary Summary, IReadOnlyList<string> Samples, Func<bool> Apply);

    public static void Show(Window owner, bool replace, IReadOnlyList<string> columns, int currentColumn, bool hasSelection,
        Func<GridSearchQuery, IReadOnlySet<int>, bool, IReadOnlyList<GridCell>> find, Action<GridCell> focus,
        Func<GridSearchQuery, string, IReadOnlyList<GridCell>, Preview> preview)
    {
        var window = new Window
        {
            Title = replace ? "Найти и заменить" : "Найти в таблице",
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 570, SizeToContent = SizeToContent.Height, MaxHeight = 760, ShowInTaskbar = false,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var text = AddText("Найти");
        var replacement = replace ? AddText("Заменить на") : null;
        AutomationProperties.SetAutomationId(text, "GridFindText");
        if (replacement is not null) AutomationProperties.SetAutomationId(replacement, "GridReplaceText");
        var caseMatch = new CheckBox { Content = "Учитывать регистр", Margin = new Thickness(0, 6, 0, 4) };
        var whole = new CheckBox { Content = "Значение целиком", Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(caseMatch);
        panel.Children.Add(whole);
        var scope = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        scope.Items.Add("Видимая таблица");
        scope.Items.Add(new ComboBoxItem { Content = "Текущий столбец", IsEnabled = currentColumn >= 0 });
        scope.Items.Add(new ComboBoxItem { Content = "Выделенные ячейки", IsEnabled = hasSelection });
        scope.Items.Add("Выбранные столбцы");
        scope.SelectedIndex = 0;
        panel.Children.Add(scope);
        var columnList = new ListBox
        {
            ItemsSource = columns, SelectionMode = SelectionMode.Extended, MaxHeight = 125,
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8),
        };
        panel.Children.Add(columnList);
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(result);
        var buttons = new WrapPanel();
        panel.Children.Add(buttons);
        IReadOnlyList<GridCell> hits = [];
        int index = -1;
        AddButton("Предыдущее", () => Navigate(-1));
        AddButton("Следующее", () => Navigate(1));
        if (replace)
        {
            AddButton("Просмотр замены", () => Replace(false));
            AddButton("Просмотр всех замен", () => Replace(true));
        }
        var close = AddButton("Закрыть", window.Close);
        close.IsCancel = true;

        GridSearchQuery Query() => new(text.Text, caseMatch.IsChecked == true, whole.IsChecked == true);
        text.TextChanged += (_, _) => Refresh();
        caseMatch.Click += (_, _) => Refresh();
        whole.Click += (_, _) => Refresh();
        scope.SelectionChanged += (_, _) =>
        {
            columnList.Visibility = scope.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
        };
        columnList.SelectionChanged += (_, _) => Refresh();
        text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Navigate(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        };
        window.Loaded += (_, _) => text.Focus();
        Refresh();
        window.ShowDialog();

        TextBox AddText(string label)
        {
            var box = new TextBox { Margin = new Thickness(0, 0, 0, 6), MinHeight = 26 };
            panel.Children.Add(new Label { Content = label, Target = box });
            panel.Children.Add(box);
            return box;
        }

        Button AddButton(string label, Action click)
        {
            var button = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => click();
            buttons.Children.Add(button);
            return button;
        }

        void Refresh()
        {
            var indexes = scope.SelectedIndex switch
            {
                1 => new[] { currentColumn }.Where(i => i >= 0).ToHashSet(),
                3 => Enumerable.Range(0, columns.Count).Where(i =>
                    columnList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem { IsSelected: true }).ToHashSet(),
                _ => Enumerable.Range(0, columns.Count).ToHashSet(),
            };
            hits = find(Query(), indexes, scope.SelectedIndex == 2);
            index = -1;
            result.Text = $"Совпадений: {hits.Count:N0}";
        }

        void Navigate(int direction)
        {
            if (hits.Count == 0) return;
            index = index < 0 ? (direction > 0 ? 0 : hits.Count - 1) : (index + direction + hits.Count) % hits.Count;
            focus(hits[index]);
            result.Text = $"Совпадение {index + 1:N0} из {hits.Count:N0}";
        }

        void Replace(bool all)
        {
            if (hits.Count == 0) return;
            if (index < 0 && !all) Navigate(1);
            var plan = preview(Query(), replacement!.Text, all ? hits : [hits[index]]);
            var summary = plan.Summary;
            string totals = $"Строк: {summary.ChangedRows:N0}. Ячеек: {summary.ChangedCells:N0}.\n" +
                $"Корректных: {summary.Valid:N0}. Ошибок: {summary.Invalid:N0}. Пропусков: {summary.Skipped:N0}. " +
                $"Защищённых: {summary.Protected:N0}. Конфликтов: {summary.Conflicts:N0}.\n\n";
            string message = totals + string.Join("\n", summary.Messages.Concat(plan.Samples).Take(14));
            if (!summary.CanApply)
            {
                MessageBox.Show(window, message, "Замена отклонена", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (summary.ChangedCells == 0) return;
            if (MessageBox.Show(window, message, "Применить замену?", MessageBoxButton.OKCancel, MessageBoxImage.Question,
                    MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            if (!plan.Apply())
            {
                MessageBox.Show(window, "Данные изменились. Постройте предпросмотр заново.", "Замена отклонена");
                return;
            }
            Refresh();
            result.Text = $"Изменено ячеек: {summary.ChangedCells:N0}. {result.Text}";
        }
    }
}
