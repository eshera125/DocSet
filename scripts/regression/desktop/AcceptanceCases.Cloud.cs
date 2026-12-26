using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Automation;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public void CloudBudget(string scenario)
    {
        string directory = Path.Combine(root, "offline-ai");
        var profile = new CloudProfile(Guid.NewGuid(), "Synthetic profile", CloudProviderKind.OpenRouter,
            CloudEndpoints.OpenRouter, "fixture/model");
        var clock = new FinanceClock(DateTimeOffset.UtcNow);
        if (scenario == "period") clock.Now = clock.Now.AddMonths(-1);
        var ledger = scenario == "period"
            ? new CloudBudgetLedger(directory, clock, (_, tariff, _) => tariff.Version == "synthetic")
            : new CloudBudgetLedger(directory, clock);
        var ceiling = new CloudRequestCeiling(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri,
            "USD", 1m, 20m, 20m, AllowManualEstimate: true);
        decimal limit = scenario switch { "exhausted" => 0m, "concurrent" => 1m, _ => 20m };
        if (scenario == "period")
            ceiling = ceiling with { AllowManualEstimate = false, Tariff = new("USD", "https://example.com/fixture",
                clock.Now.AddHours(-1), clock.Now.AddDays(1), "synthetic",
                [new(CloudBillingUnit.Page, .2m), new(CloudBillingUnit.Request, .1m)], ContractBound: true) };
        ledger.SetLimit(new("USD", limit), ceiling);
        using var handler = new FinanceHandler { OmitCost = scenario == "repeat" };
        using var http = new CloudVisionHttp(new FinanceKeys(), handler, budget: ledger, requireFinancialApproval: true);
        var provider = new OpenRouterVisionProvider(http);
        switch (scenario)
        {
            case "concurrent":
                var outcomes = Task.WhenAll(Task.Run(() => TryPost(1)), Task.Run(() => TryPost(2))).GetAwaiter().GetResult();
                Require(outcomes.Count(failure => failure is null) == 1 && outcomes.Contains(CloudFailure.BudgetExceeded) &&
                    handler.Posts == 1, "Exactly one concurrent operation must reach the transport.");
                break;
            case "exhausted":
                Require(TryPost(1) == CloudFailure.BudgetExceeded && handler.Posts == 0 &&
                    ledger.Read().Charges.Count == 0, "Exhausted budget reached the transport.");
                break;
            case "period":
                Require(ledger.Quote(profile, 1)!.Approval?.Maximum == .3m && ledger.Quote(profile, 3)!.Approval?.Maximum == .7m,
                    "The page-based quote did not scale.");
                using (var reserved = ledger.Reserve(profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048)))
                    reserved.MarkSending();
                var original = ledger.Read().Charges.Single();
                clock.Now = clock.Now.AddMonths(1);
                ledger.Reconcile(original.Id, .25m, "Synthetic invoice");
                var charge = ledger.Read().Charges.Single();
                Require(CloudBudgetLedger.InMonth(charge, original.Created) && charge.Actual == .25m &&
                    charge.Reserved == .3m && charge.ReconciledAt == clock.Now, "Late settlement changed the financial month.");
                break;
            case "repeat":
                Require(TryPost(1) is null && ledger.Read().Charges.Single().State == CloudChargeState.Unknown,
                    "A response without cost must retain its reserve.");
                Require(TryPost(1) == CloudFailure.AutomaticAttemptExists && handler.Posts == 1, "Unknown charge was repeated.");
                handler.OmitCost = false;
                Require(TryPost(1, (prior, _) => Task.FromResult(!prior.PreviousCostKnown && prior.Maximum == 1m)) is null,
                    "Scoped repeat was not admitted.");
                Require(TryPost(1) == CloudFailure.AutomaticAttemptExists && handler.Posts == 2, "Confirmed charge was repeated.");
                break;
        }

        File.WriteAllText(Path.Combine(directory, "profiles.json"), JsonSerializer.Serialize(new
        {
            Settings = new CloudSettings(true, profile.Id, Profiles: [profile]),
            Keys = new Dictionary<Guid, byte[]>()
        }));
        var (process, main) = Start();
        Invoke(main, "AppMenuButton");
        Expand("MenuCategorySettings");
        Expand("MenuSettingsAi");
        Invoke(InProcessById(process, "MenuSettingsAiAdvanced", ControlType.MenuItem));
        var settingsWindow = Window(process, "Настройки");
        string expected = scenario switch
        {
            "concurrent" => "подтверждено 1 USD",
            "exhausted" => "Доступно для CLI 0 USD",
            "period" => "https://example.com/fixture",
            _ => "неизвестно 1 USD"
        };
        Until("financial state visible in the Release UI", () => Text(settingsWindow).Contains(expected, StringComparison.Ordinal));
        if (scenario == "exhausted")
        {
            Value(settingsWindow, "SettingsSearchBox", "лимит пользователя");
            var field = Find(settingsWindow, "SettingsAiFinanceUserLimitBox", pattern: ValuePattern.Pattern);
            Until("legacy monthly limit visible in settings", () => Value(field) == "0", 15);
            ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue("2");
            Invoke(settingsWindow, "SettingsAiFinanceSaveButton");
            Until("saved budget", () => ledger.Read().Settings.UserLimits.Single().Monthly == 2m);
            Require(TryPost(1) is null && handler.Posts == 1, "Updating the budget did not admit the test call.");
        }
        CloseDialog(settingsWindow);
        if (scenario == "period")
        {
            var settings = ledger.Read().Settings;
            foreach (int count in new[] { 100, 1_000, 10_000 })
            {
                var history = Enumerable.Range(0, count).Select(i => new CloudCharge(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                    profile.Id, profile.Model, "USD", DateTimeOffset.UtcNow, .3m, CloudChargeState.Confirmed,
                    1m, i, 40, Provider: CloudProviderKind.OpenRouter)).ToArray();
                string journal = Path.Combine(directory, "budget.json");
                File.WriteAllText(journal, JsonSerializer.Serialize(new { Version = 2, Settings = settings, Charges = history }));
                string spend = $"подтверждено {count} USD";
                var timer = Stopwatch.StartNew();
                Invoke(main, "AppMenuButton");
                Expand("MenuCategorySettings");
                Expand("MenuSettingsAi");
                Invoke(InProcessById(process, "MenuSettingsAiAdvanced", ControlType.MenuItem));
                settingsWindow = Window(process, "Настройки");
                Until("statistics rendered for " + count, () => Text(settingsWindow).Contains(spend, StringComparison.Ordinal));
                driver.Trace($"Settings budget section {count} entries: {timer.Elapsed.TotalMilliseconds:F1} ms");
                CloseDialog(settingsWindow);
            }
        }
        Close(process, main);

        void Expand(string automationId)
        {
            var item = InProcessById(process, automationId, ControlType.MenuItem, seconds: 30);
            ((ExpandCollapsePattern)item.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        }

        CloudFailure? TryPost(byte marker, Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirm = null)
        {
            var request = new CloudRequest(CloudRecognitionMode.DirectVision, RecognizedKind.Other, [new(1, [255, 216, marker], null)],
                StillApproved: () => true, FinancialApproval: ledger.Quote(profile)?.Approval, ConfirmAdditionalCharge: confirm);
            try { provider.ExtractAsync(profile, request, default).GetAwaiter().GetResult(); return null; }
            catch (CloudRequestException error) { return error.Failure; }
        }
    }

    private sealed class FinanceKeys : ICloudKeys
    {
        public string Read(CloudProfile profile) => "synthetic-acceptance-credential";
    }

    private sealed class FinanceHandler : HttpMessageHandler
    {
        private int _posts;
        public int Posts => _posts;
        public bool OmitCost { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _posts);
            string cost = OmitCost ? "{}" : """{"cost":1}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":""" + cost + "}")
            });
        }
    }

    private sealed class FinanceClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
