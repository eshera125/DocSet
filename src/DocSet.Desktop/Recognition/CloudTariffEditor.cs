using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class CloudTariffEditor
{
    private static readonly (CloudBillingUnit Unit, string Label, int Per)[] Units =
    [
        (CloudBillingUnit.InputToken, "Входные токены (за 1 млн)", 1_000_000),
        (CloudBillingUnit.OutputToken, "Выходные токены (за 1 млн)", 1_000_000),
        (CloudBillingUnit.ReasoningToken, "Reasoning-токены (за 1 млн)", 1_000_000),
        (CloudBillingUnit.Image, "Изображение", 1),
        (CloudBillingUnit.Page, "Страница", 1),
        (CloudBillingUnit.Request, "Запрос", 1),
        (CloudBillingUnit.InputByte, "Объём запроса (за 1 млн байт)", 1_000_000)
    ];

    public static CloudTariff? Show(Window owner, CloudProfileStore store, CloudTariff? prior, string currency)
    {
        string title = $"Тариф по договору ({currency})";
        var window = DialogShell.CreateWindow(owner, title, 640, 720, minWidth: 460, minHeight: 420);
        AutomationProperties.SetAutomationId(window, "CloudTariffEditorWindow");
        var panel = new StackPanel();
        var invariant = CultureInfo.InvariantCulture;
        var source = Field("Ссылка HTTPS на условия тарифа", prior?.Source);
        var expiry = Field("Действует до, UTC (ГГГГ-ММ-ДД)", prior?.ValidUntil.ToString("yyyy-MM-dd", invariant));
        var input = Field("Оценка входных токенов на запрос", prior?.InputTokenLimit?.ToString(invariant));
        var reasoning = Field("Оценка отдельно тарифицируемых reasoning-токенов на запрос", prior?.ReasoningTokenLimit?.ToString(invariant));
        var rates = Units.Select(item =>
        {
            var old = prior?.Rates.FirstOrDefault(rate => rate.Unit == item.Unit);
            return (item.Unit, item.Per, Input: Field(item.Label, old is null ? null : Format(old.Amount * item.Per / old.Per)));
        }).ToArray();
        var extras = prior?.Rates.Where(rate => rate.Unit == CloudBillingUnit.Other)
            .Select(rate => $"{rate.Component}|{Format(rate.Amount / rate.Per)}|{rate.MaximumUnits}").ToArray() ?? [];
        var extra = Field("Дополнительные ставки, по строке «название|цена за единицу|максимум единиц»", string.Join(Environment.NewLine, extras));
        extra.AcceptsReturn = true;
        extra.MinHeight = 56;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        CloudTariff? result = null;
        var applyButton = new Button { Content = "Применить тариф", IsDefault = true };
        applyButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(applyButton, "CloudTariffApplyButton");
        applyButton.Click += (_, _) =>
        {
            try
            {
                if (!DateTimeOffset.TryParseExact(expiry.Text.Trim(), "yyyy-MM-dd", invariant,
                    DateTimeStyles.AssumeUniversal, out var end) || end <= DateTimeOffset.UtcNow)
                    throw new FormatException("Укажите будущую дату окончания тарифа.");
                var entries = rates.Where(rate => !string.IsNullOrWhiteSpace(rate.Input.Text))
                    .Select(rate => new CloudRate(rate.Unit, Amount(rate.Input.Text), rate.Per)).ToList();
                foreach (string line in extra.Text.Split((char)10, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (line.Split('|', StringSplitOptions.TrimEntries) is not [var name, var amount, var maximum] ||
                        name.Length is < 1 or > 80 || name.Any(char.IsControl) || WholeNumber(maximum) is not { } units)
                        throw new FormatException("Проверьте строки дополнительных ставок.");
                    entries.Add(new(CloudBillingUnit.Other, Amount(amount), Component: name, MaximumUnits: units));
                }
                string origin = source.Text.Trim();
                if (store.ReadKnownSecrets().Any(secret => origin.Contains(secret, StringComparison.Ordinal) ||
                    entries.Any(rate => rate.Component?.Contains(secret, StringComparison.Ordinal) == true)))
                    throw new FormatException("Уберите ключ API из сведений о тарифе.");
                int? inputLimit = WholeNumber(input.Text);
                int? reasoningLimit = WholeNumber(reasoning.Text);
                string version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                    new { currency, origin, end, entries, inputLimit, reasoningLimit })));
                if (entries.Count == 0 || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                    uri.Scheme != "https" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
                    throw new FormatException("Укажите источник HTTPS и хотя бы одну ставку.");
                result = new(currency, origin, DateTimeOffset.UtcNow, end, version, entries.ToArray(),
                    inputLimit, reasoningLimit);
                window.DialogResult = true;
            }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error) || error is FormatException)
            { status.Text = error.Message; }
        };
        var cancelButton = new Button { Content = "Отмена", IsCancel = true };
        cancelButton.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        cancelButton.Click += (_, _) => window.Close();

        var scroll = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        window.Content = DialogShell.BuildLayout(
            title,
            "Введите действующие ставки выбранной модели. Пустые поля пропускаются; ручную сумму резерва можно задать в настройках бюджета.",
            scroll,
            [cancelButton, applyButton],
            status);

        return window.ShowDialog() == true ? result : null;

        TextBox Field(string label, string? value)
        {
            panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 1) });
            var field = new TextBox { Text = value ?? "" };
            AutomationProperties.SetName(field, label);
            panel.Children.Add(field);
            return field;
        }

        string Format(decimal amount) => amount.ToString(CultureInfo.CurrentCulture);
        decimal Amount(string text) => decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount) ||
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint, invariant, out amount)
                ? amount : throw new FormatException("Введите цену числом.");

        int? WholeNumber(string text) => string.IsNullOrWhiteSpace(text) ? null :
            int.TryParse(text, NumberStyles.None, invariant, out int count) ? count :
            throw new FormatException("Введите предел целым неотрицательным числом.");
    }
}
