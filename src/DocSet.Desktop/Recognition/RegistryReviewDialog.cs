using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class RegistryReviewDialog
{
    public static async Task<RegistryCheck?> ShowAsync(Window owner, CertificateRegistryType type, string searched,
        IReadOnlyList<string> variants, CancellationToken token)
    {
        ICertificateRegistryProvider provider = new RosaccreditationRegistry();
        var search = await provider.SearchAsync(new(type, new[] { searched }.Concat(variants).ToArray()), token);
        var window = DialogShell.CreateWindow(owner, "Сверка с Росаккредитацией", 660, 640, minWidth: 460, minHeight: 420);
        AutomationProperties.SetAutomationId(window, "RegistryReviewWindow");
        var content = new StackPanel();
        var instruction = new TextBlock
        {
            Text = "Открытие поиска скопирует выбранный номер. Вставьте его в поле номера на сайте. " +
                   "Проверьте дату записи и изготовителя или продукцию.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        };
        instruction.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        content.Children.Add(instruction);
        var numbers = new ComboBox { IsEditable = false, ItemsSource = search.Numbers, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(numbers, "Номер для поиска");
        content.Children.Add(numbers);
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        content.Children.Add(actions);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var openRegistryBtn = new Button { Content = "Скопировать номер и открыть реестр", Margin = new Thickness(0, 0, 6, 4) };
        openRegistryBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        openRegistryBtn.Click += (_, _) =>
        {
            try
            {
                if (numbers.SelectedItem is not string number) return;
                Clipboard.SetText(number);
                Process.Start(new ProcessStartInfo(search.SearchUrl.AbsoluteUri) { UseShellExecute = true });
                status.Text = "Номер скопирован. Вставьте его в поле номера в браузере.";
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
            { status.Text = error.Message; }
        };
        actions.Children.Add(openRegistryBtn);
        var numberBox = AddField("Номер из записи");
        var url = AddField("Ссылка на карточку");
        var date = AddField("Дата регистрации или выдачи (дд.мм.гггг)");
        var expiration = AddField("Окончание срока (дд.мм.гггг)");
        var manufacturer = AddField("Изготовитель");
        var applicant = AddField("Заявитель");
        var product = AddField("Продукция");
        var validity = AddField("Статус действия в реестре");
        var confirmed = new CheckBox
        {
            Content = "Сверены дата и изготовитель или продукция", Margin = new Thickness(0, 8, 0, 4)
        };
        content.Children.Add(confirmed);
        RegistryCheck? result = null;
        var saveBtn = new Button { Content = "Сохранить результат сверки", IsDefault = true };
        saveBtn.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        saveBtn.Click += (_, _) =>
        {
            if (numbers.SelectedItem is not string number) return;
            try
            {
                if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var recordUrl))
                    throw new ArgumentException("Вставьте ссылку на карточку записи.");
                var record = new CertificateRegistryRecord(numberBox.Text.Trim(), Value(manufacturer), Value(applicant),
                    Value(product), ParseDate(date), ParseDate(expiration), Value(validity), recordUrl);
                result = RosaccreditationRegistry.Record(type, number, record, confirmed.IsChecked == true, DateTimeOffset.Now);
                window.DialogResult = true;
            }
            catch (ArgumentException error) { status.Text = error.Message; }
        };
        var notFoundBtn = new Button { Content = "Запись не найдена" };
        notFoundBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        notFoundBtn.Click += (_, _) =>
        {
            if (numbers.SelectedItem is not string number) return;
            result = RosaccreditationRegistry.Record(type, number, null, false, DateTimeOffset.Now);
            window.DialogResult = true;
        };
        var cancelBtn = new Button { Content = "Отмена", IsCancel = true };
        cancelBtn.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        cancelBtn.Click += (_, _) => window.Close();

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        window.Content = DialogShell.BuildLayout(
            "Сверка с Росаккредитацией",
            "Ручная проверка регистрационного номера в реестре ФСА с сохранением результата в историю импорта.",
            scroll,
            [cancelBtn, notFoundBtn, saveBtn],
            status);
        window.ShowDialog();
        return result;

        TextBox AddField(string label)
        {
            var lbl = new TextBlock { Text = label, Margin = new Thickness(0, 5, 0, 2) };
            lbl.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
            content.Children.Add(lbl);
            var box = new TextBox();
            box.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
            AutomationProperties.SetName(box, label);
            content.Children.Add(box);
            return box;
        }
    }

    private static string? Value(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();

    private static DateOnly? ParseDate(TextBox box)
    {
        string? value = Value(box);
        if (value is null) return null;
        return DateOnly.TryParseExact(value, ["d.M.yyyy", "dd.MM.yyyy"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : throw new ArgumentException("Введите даты в формате дд.мм.гггг.");
    }
}
