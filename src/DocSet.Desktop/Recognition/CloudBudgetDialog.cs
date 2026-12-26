using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Recognition;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class CloudBudgetDialog
{
    public static void Show(Window owner, CloudProfileStore store, CloudProfile profile)
    {
        var ledger = store.Budget;
        var window = FileCenterUi.Window(owner, "История расходов ИИ и лимиты CLI", 760, 785);
        var panel = new StackPanel { Margin = new Thickness(14) };
        window.Content = new ScrollViewer { Content = panel };
        var endpoint = CloudEndpoints.Validate(profile).AbsoluteUri;
        var model = Field("Модель", profile.Model);
        var currency = Field("Валюта (ISO)", "USD");
        var user = Field("Месячный лимит пользователя");
        var monthly = Field("Месячный лимит профиля");
        var operation = Field("Лимит одной логической операции");
        var batch = Field("Лимит партии");
        var maximum = Field("Расчётный резерв одного запроса");
        var manual = new CheckBox { Content = "Использовать указанный резерв при неизвестной цене" };
        panel.Children.Add(manual);
        var tariffLabel = AddText("Пустое поле оставляет лимит без ограничения. Старые лимиты, включая нулевые, не блокируют режим «Использовать API»; они учитываются в истории и строгом CLI. Месячный период считается по UTC.");
        var buttons = new WrapPanel();
        panel.Children.Add(buttons);
        var tariffInfo = AddText("");
        var status = AddText("");
        var period = Field("Месяц статистики (ГГГГ-ММ)", DateTimeOffset.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        var filter = Field("Модель в статистике");
        var selectedProfile = new CheckBox { Content = "Только текущий профиль" };
        panel.Children.Add(selectedProfile);
        var stats = new ListBox { MinHeight = 75, MaxHeight = 220 };
        AutomationProperties.SetName(stats, "Статистика облачных расходов");
        panel.Children.Add(stats);
        var outstanding = new ComboBox { DisplayMemberPath = nameof(ChargeRow.Label) };
        AutomationProperties.SetName(outstanding, "Запрос для сверки");
        panel.Children.Add(outstanding);
        var actual = Field("Сумма по счёту провайдера для выбранного запроса");
        var basis = new ComboBox
        {
            ItemsSource = new[] { "Счёт провайдера", "История списаний провайдера", "Подтверждённое отсутствие списания" },
            SelectedIndex = 0
        };
        AutomationProperties.SetName(basis, "Основание сверки");
        panel.Children.Add(basis);
        var chargedAt = Field("Дата списания, UTC (ГГГГ-ММ-ДД, если известна)");
        var reportButtons = new WrapPanel();
        panel.Children.Add(reportButtons);
        CloudTariff? tariff = null;
        string? tariffModel = null;
        using var lifetime = new CancellationTokenSource();
        window.Closed += (_, _) => lifetime.Cancel();

        FileCenterUi.Button(buttons, "Загрузить настройки модели", (_, _) => Run(Load));
        FileCenterUi.Button(buttons, "Сохранить лимиты", (_, _) => Run(() =>
        {
            string unit = currency.Text.Trim().ToUpperInvariant();
            string selected = model.Text.Trim();
            store.EnsureModelHasNoSecret(profile with { Model = selected });
            if (tariff is not null && tariffModel != selected)
                throw new FormatException("Загрузите или настройте тариф для выбранной модели.");
            var ceiling = new CloudRequestCeiling(profile.Id, selected, endpoint, unit, OptionalAmount(maximum) ?? 0,
                OptionalAmount(monthly), OptionalAmount(operation), profile.MaxPages, profile.MaxRequestMiB,
                profile.MaxOutputTokens, profile.EnableThinking, OptionalAmount(batch), tariff, manual.IsChecked == true);
            store.EnsureNoSecrets(ceiling);
            ledger.SetOptionalLimits(ceiling, OptionalAmount(user));
            Load();
        }));

        FileCenterUi.Button(buttons, "Тариф по договору…", (_, _) => Run(() =>
        {
            var updated = CloudTariffEditor.Show(window, store, tariff, currency.Text.Trim().ToUpperInvariant());
            if (updated is null) return;
            tariff = updated;
            tariffModel = model.Text.Trim();
            manual.IsChecked = false;
            ShowTariff();
        }));
        FileCenterUi.Button(buttons, "Убрать тариф", (_, _) =>
        {
            tariff = null;
            ShowTariff();
        });
        if (profile.Provider == CloudProviderKind.OpenRouter)
        {
            FileCenterUi.Button(buttons, "Обновить тарифы OpenRouter", async (_, _) =>
            {
                buttons.IsEnabled = false;
                string requestedModel = model.Text.Trim();
                try
                {
                    using var http = store.CreateTransport();
                    var snapshot = await new OpenRouterCatalog(http, store.TestingDirectory).RefreshAsync(lifetime.Token);
                    var listed = snapshot.Models.FirstOrDefault(item => item.Id == requestedModel)?.Tariff;
                    tariffInfo.Text = (snapshot.Notice ?? "Каталог обновлён.") + " " +
                        (listed is null ? "Для модели нет тарифа в каталоге." : FormatTariff(listed) +
                            " Каталожные ставки ориентировочные. Для строгого допуска требуется подтверждённая схема оплаты.");
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
                { tariffInfo.Text = "Каталог тарифов недоступен. " + error.Message; }
                finally { buttons.IsEnabled = true; }
            });
        }
        FileCenterUi.Button(reportButtons, "Обновить статистику", (_, _) => Run(RefreshStats));
        FileCenterUi.Button(reportButtons, "Сверить по счёту", (_, _) => Run(() =>
        {
            if (outstanding.SelectedItem is not ChargeRow row) return;
            decimal amount = Amount(actual);
            string reason = (string)basis.SelectedItem;
            if (basis.SelectedIndex == 2 && amount != 0)
                throw new FormatException("При подтверждённом отсутствии списания укажите нулевую сумму.");
            DateTimeOffset? date = string.IsNullOrWhiteSpace(chargedAt.Text) ? null : Date(chargedAt.Text, "yyyy-MM-dd");
            if (MessageBox.Show(window, $"Зафиксировать по счёту провайдера {amount} {row.Charge.Currency}?",
                "Сверка расходов", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            ledger.Reconcile(row.Charge.Id, amount, reason, date);
            actual.Clear();
            chargedAt.Clear();
            RefreshStats();
        }));
        Run(Load);
        window.ShowDialog();

        TextBlock AddText(string value)
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };
            panel.Children.Add(text);
            return text;
        }

        TextBox Field(string label, string value = "")
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 3, 0, 0) });
            var field = new TextBox { Text = value };
            AutomationProperties.SetName(field, label);
            panel.Children.Add(field);
            return field;
        }

        void Load()
        {
            var data = ledger.Read();
            var ceiling = data.Settings.Ceilings.SingleOrDefault(item =>
                (item.ProfileId, item.Model, item.Endpoint) == (profile.Id, model.Text.Trim(), endpoint));
            if (ceiling is not null) currency.Text = ceiling.Currency;
            var limit = data.Settings.UserLimits.SingleOrDefault(item => item.Currency == currency.Text.Trim().ToUpperInvariant());
            user.Text = Format(limit?.Monthly);
            monthly.Text = Format(ceiling?.Monthly);
            maximum.Text = Format(ceiling?.UpperBound);
            operation.Text = Format(ceiling?.PerOperation);
            batch.Text = Format(ceiling?.PerBatch);
            manual.IsChecked = ceiling?.AllowManualEstimate == true;
            tariff = ceiling?.Tariff;
            tariffModel = ceiling?.Model;
            ShowTariff();
            RefreshStatsCore(data);
        }

        void ShowTariff() => tariffLabel.Text = (tariff is null ? "Тариф по договору не задан." : FormatTariff(tariff)) +
            " Пустое поле оставляет лимит без ограничения. Старые лимиты, включая нулевые, не блокируют режим «Использовать API»; они учитываются в истории и строгом CLI. Месячный период считается по UTC.";

        void RefreshStats() => RefreshStatsCore(null);

        void RefreshStatsCore((CloudBudgetSettings Settings, IReadOnlyList<CloudCharge> Charges)? preloaded)
        {
            var data = preloaded ?? ledger.Read();
            var now = DateTimeOffset.UtcNow;
            var requestedPeriod = Date(period.Text.Trim(), "yyyy-MM");
            var profiles = (store.ReadSettings().Profiles ?? []).ToDictionary(item => item.Id, item => item.Name);
            string unit = currency.Text.Trim().ToUpperInvariant();
            var current = CloudBudgetLedger.Summarize(data.Charges, now, includeCarried: true).Where(row => row.Currency == unit).ToArray();
            decimal confirmed = current.Sum(row => row.Confirmed);
            decimal active = current.Sum(row => row.ActiveReserve);
            decimal unknown = current.Sum(row => row.UnknownReserve);
            decimal carried = current.Sum(row => row.CarriedReserve);
            decimal? limit = data.Settings.UserLimits.SingleOrDefault(item => item.Currency == unit)?.Monthly;
            string available = limit is { } cap
                ? $"{Math.Max(0, cap - confirmed - active - unknown - carried):G} {unit}" : "без лимита";
            status.Text = $"Текущий месяц UTC. Общий лимит {Format(limit)} {unit}, расходы {confirmed:G} {unit}, " +
                $"активные резервы {active:G} {unit}, неизвестные {unknown:G} {unit}, " +
                $"перенос обязательств {carried:G} {unit}. Доступно {available}. " +
                $"Без оценки: {data.Charges.Count(charge => charge.Currency == unit && !charge.HasMonetaryReserve && charge.State == CloudChargeState.Unknown)}.";
            stats.ItemsSource = CloudBudgetLedger.Summarize(data.Charges, requestedPeriod,
                selectedProfile.IsChecked == true ? profile.Id : null, filter.Text.Trim(),
                includeCarried: requestedPeriod.Month == now.Month && requestedPeriod.Year == now.Year)
                .Select(row => $"{profiles.GetValueOrDefault(row.ProfileId, row.ProfileId.ToString("N"))} · {row.Provider?.ToString() ?? "провайдер неизвестен"} · {row.Model}" +
                    $" | списано {row.Confirmed:G} {row.Currency}, резерв {row.ActiveReserve:G} {row.Currency}, " +
                    $"неизвестно {row.UnknownReserve:G} {row.Currency}, перенос {row.CarriedReserve:G} {row.Currency}" +
                    $" | запросов {row.Requests}, успешных {row.Succeeded}, ошибок {row.Failed}, неизвестных {row.Unknown}" +
                    $" | токены {row.InputTokens?.ToString() ?? "—"}/{row.OutputTokens?.ToString() ?? "—"}")
                .ToArray();
            outstanding.ItemsSource = data.Charges.Where(charge => charge.State == CloudChargeState.Unknown)
                .Select(charge => new ChargeRow(charge, $"{charge.Created:u} · {charge.Model} · " +
                    (charge.HasMonetaryReserve ? $"{charge.Reserved:G} {charge.Currency} · " : "сумма неизвестна · ") +
                    (charge.ResponseId ?? charge.AttemptId.ToString("N")))).ToArray();
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error) || error is ArgumentException or FormatException)
            { status.Text = "Не удалось выполнить операцию. " + error.Message; }
        }
    }

    private static DateTimeOffset Date(string value, string format) =>
        DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date :
            throw new FormatException("Укажите дату в указанном формате.");

    private static decimal Amount(TextBox field) =>
        decimal.TryParse(field.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value) ||
        decimal.TryParse(field.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            ? value : throw new FormatException("Введите сумму.");

    private static decimal? OptionalAmount(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null : Amount(field);

    private static string Format(decimal? value) => value?.ToString(CultureInfo.CurrentCulture) ?? "";

    private static string FormatTariff(CloudTariff tariff) =>
        $"Тариф {tariff.Currency}, источник {tariff.Source}. Получен {tariff.RetrievedAt:u}, действует до {tariff.ValidUntil:u}." +
        (tariff.ValidUntil <= DateTimeOffset.UtcNow ? " Устарел." : "") + " " +
        string.Join(", ", tariff.Rates.Select(rate => $"{rate.Component ?? rate.Unit.ToString()} {rate.Amount:G} {tariff.Currency}/{rate.Per}"));

    private sealed record ChargeRow(CloudCharge Charge, string Label);
}
