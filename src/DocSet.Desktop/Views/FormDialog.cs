using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using DocSet.Desktop.Controls;

namespace DocSet.Desktop.Views;

/// <summary>Поле простой формы: текст, многострочный текст или список (с вводом своего значения).</summary>
public sealed record FormField(string Key, string Label, string Value = "", bool Multiline = false, IReadOnlyList<string>? Choices = null, bool Required = false, string? Hint = null, bool BrowseFile = false, bool ExistingChoiceOnly = false);

/// <summary>
/// Небольшая форма «создать запись из текущего контекста» (организация, представитель) без перехода в другой раздел.
/// Возвращает значения полей по ключу или null (отмена).
/// </summary>
public static class FormDialog
{
    public static IReadOnlyDictionary<string, string>? Show(Window? owner, string title, string intro, IReadOnlyList<FormField> fields,
        Action<string, string, Func<string, Control?>>? onChanged = null,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, string confirmLabel = "Создать")
    {
        var app = System.Windows.Application.Current;
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        var controls = new Dictionary<string, Control>();
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = f.Label + (f.Required ? " *" : string.Empty), Margin = new Thickness(0, 6, 10, 0), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(label, i * 2);
            grid.Children.Add(label);
            Control input;
            if (f.Choices is { } choices)
            {
                var combo = new ComboBox { ItemsSource = choices, IsEditable = !f.ExistingChoiceOnly, Text = f.Value, Margin = new Thickness(0, 3, 0, 3), IsTextSearchEnabled = true };
                if (f.ExistingChoiceOnly) combo.SelectedItem = f.Value;
                combo.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => onChanged?.Invoke(f.Key, combo.Text, k => controls.GetValueOrDefault(k))));
                combo.SelectionChanged += (_, _) => combo.Dispatcher.BeginInvoke(() => onChanged?.Invoke(f.Key, combo.Text, k => controls.GetValueOrDefault(k)));
                input = combo;
            }
            else
            {
                var box = new TextBox
                {
                    Text = f.Value,
                    Margin = new Thickness(0, 3, 0, 3),
                    Padding = new Thickness(4, 3, 4, 3),
                    TextWrapping = f.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    AcceptsReturn = f.Multiline,
                    MinHeight = f.Multiline ? 70 : 0,
                    VerticalScrollBarVisibility = f.Multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                };
                box.TextChanged += (_, _) => onChanged?.Invoke(f.Key, box.Text, k => controls.GetValueOrDefault(k));
                input = box;
            }

            if (f.Hint is not null)
            {
                input.ToolTip = f.Hint;
            }
            input.SetResourceReference(FrameworkElement.StyleProperty, input is ComboBox ? "CompactComboBox" : "FieldBox");
            AutomationProperties.SetLabeledBy(input, label);
            AutomationProperties.SetAutomationId(input, f.Key);
            AutomationProperties.SetIsRequiredForForm(input, f.Required);

            FrameworkElement editor = input;
            if (f.BrowseFile && input is TextBox path)
            {
                var browse = new Button { Content = "Выбрать…", Margin = new Thickness(6, 3, 0, 3) };
                browse.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
                browse.Click += (_, _) =>
                {
                    if (Dialogs.PickFile(Window.GetWindow(browse), f.Label) is { } selected) path.Text = selected;
                };
                var panel = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                panel.Children.Add(browse);
                panel.Children.Add(path);
                editor = panel;
            }
            Grid.SetRow(editor, i * 2 + 1);
            grid.Children.Add(editor);
            controls[f.Key] = input;
        }

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        var ok = new Button { Content = confirmLabel, IsDefault = true, MinWidth = 90, Style = (Style)app.FindResource("PrimaryButton") };
        AutomationProperties.SetAutomationId(ok, "ConfirmForm");
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 90, Style = (Style)app.FindResource("ToolbarButton") };
        var root = new DockPanel();
        DockPanel.SetDock(error, Dock.Bottom);
        root.Children.Add(error);
        root.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var window = DialogShell.CreateWindow(owner, title, 500, 420, resizeable: false);
        window.SizeToContent = SizeToContent.Height;
        window.Content = DialogShell.BuildLayout(title, intro, root, [cancel, ok]);

        string ValueOf(string key) => controls[key] switch
        {
            ComboBox { IsEditable: false } c => c.SelectedItem as string ?? string.Empty,
            ComboBox c => c.Text.Trim(),
            TextBox t => t.Text.Trim(),
            _ => string.Empty,
        };

        ok.Click += (_, _) =>
        {
            var missing = fields.Where(f => f.Required && ValueOf(f.Key).Length == 0).Select(f => f.Label).ToList();
            if (missing.Count > 0)
            {
                error.Text = "Заполните: " + string.Join(", ", missing);
                controls[fields.First(f => f.Required && ValueOf(f.Key).Length == 0).Key].Focus();
                return;
            }

            if (validate?.Invoke(fields.ToDictionary(f => f.Key, f => ValueOf(f.Key))) is { } invalid)
            {
                error.Text = invalid;
                return;
            }
            window.DialogResult = true;
        };
        window.Loaded += (_, _) => controls.Values.FirstOrDefault()?.Focus();
        return window.ShowDialog() == true ? fields.ToDictionary(f => f.Key, f => ValueOf(f.Key)) : null;
    }
}
