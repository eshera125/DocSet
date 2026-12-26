using System.Net;
using System.Net.Http.Json;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

public sealed class FoundationF3Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-f3-" + Guid.NewGuid().ToString("N"));
    private readonly CloudProfile _profile = new(Guid.NewGuid(), "Fixture", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "fixture/model");
    private const string Secret = "fixture-f3-credential";
    private CloudBudgetLedger Ledger => new(_root);

    [Theory]
    [InlineData(CloudProcessingMode.LocalOnly, false, false, CloudFailure.ConsentRevoked)]
    [InlineData(CloudProcessingMode.Strict, false, false, CloudFailure.UnknownPrice)]
    [InlineData(CloudProcessingMode.Controlled, false, false, null)]
    [InlineData(CloudProcessingMode.Controlled, true, false, null)]
    [InlineData(CloudProcessingMode.Controlled, true, true, null)]
    public async Task Paid_paths_use_processing_mode_and_keep_an_unpriced_charge(CloudProcessingMode mode,
        bool automatic, bool batched, CloudFailure? expected)
    {
        using var handler = new Handler(_ => Task.FromResult(Reply()));
        using var http = new CloudVisionHttp(new Keys(), handler, budget: Ledger, mode: mode, requireFinancialApproval: true);
        var provider = new OpenRouterVisionProvider(http);
        var request = Request(1, batched ? Guid.NewGuid() : null);
        Task<CloudReply> Send() => automatic ? provider.ExtractRequisitesAsync(_profile, request, default) :
            provider.ExtractAsync(_profile, request, default);
        if (expected is { } failure)
        {
            Assert.Equal(failure, (await Assert.ThrowsAsync<CloudRequestException>(Send)).Failure);
            Assert.Equal(0, handler.Posts);
            Assert.Empty(Ledger.Read().Charges);
            return;
        }
        await Send();
        var charge = Assert.Single(Ledger.Read().Charges);
        Assert.Equal(CloudChargeState.Unknown, charge.State);
        Assert.Null(charge.Actual);
        Assert.False(charge.HasMonetaryReserve);
        Assert.False(charge.HasMonetaryLimit);
        Assert.Equal(mode, charge.ProcessingMode);
        var protectedRetry = await Assert.ThrowsAsync<CloudRequestException>(Send);
        Assert.Equal(CloudFailure.AutomaticAttemptExists, protectedRetry.Failure);
        Assert.Null(protectedRetry.RepeatApproval!.PreviousHeld);
        Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("profile")]
    [InlineData("operation")]
    [InlineData("batch")]
    public async Task Zero_limit_blocks_paid_dispatch_in_each_scope(string scope)
    {
        Ledger.SetOptionalLimits(Ceiling() with { Monthly = scope == "profile" ? 0 : null,
            PerOperation = scope == "operation" ? 0 : null, PerBatch = scope == "batch" ? 0 : null },
            scope == "user" ? 0 : null);
        using var handler = new Handler(_ => Task.FromResult(Reply()));
        using var http = new CloudVisionHttp(new Keys(), handler, budget: Ledger, mode: CloudProcessingMode.Controlled);
        var request = Request(1, Guid.NewGuid());
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractRequisitesAsync(_profile, request, default));
        Assert.Equal(CloudFailure.BudgetExceeded, error.Failure);
        Assert.Equal(0, handler.Posts);
    }

    [Theory]
    [InlineData("user", false, false)]
    [InlineData("profile", true, false)]
    [InlineData("operation", true, true)]
    [InlineData("batch", true, true)]
    public async Task ProviderManaged_succeeds_across_all_zero_limit_scopes_and_paths(string scope, bool automatic, bool batched)
    {
        Ledger.SetOptionalLimits(Ceiling() with { Monthly = scope == "profile" ? 0 : null,
            PerOperation = scope == "operation" ? 0 : null, PerBatch = scope == "batch" ? 0 : null },
            scope == "user" ? 0 : null);
        using var handler = new Handler(_ => Task.FromResult(Reply()));
        using var http = CloudVisionHttp.CreateProviderManagedForTest(new Keys(), handler, Ledger, policyRevision: Guid.NewGuid());
        var provider = new OpenRouterVisionProvider(http);
        var request = Request(1, batched ? Guid.NewGuid() : null);
        if (automatic) await provider.ExtractRequisitesAsync(_profile, request, default);
        else await provider.ExtractAsync(_profile, request, default);

        Assert.Equal(1, handler.Posts);
        var charge = Assert.Single(Ledger.Read().Charges);
        Assert.Equal(0m, charge.Reserved);
        Assert.False(charge.HasMonetaryReserve);
        Assert.False(charge.HasMonetaryLimit);
        Assert.Null(charge.ProcessingMode);
        Assert.Equal(CloudAdmissionStrategy.ProviderManaged, charge.AdmissionStrategy);
        Assert.Null(charge.Actual);
        Assert.Equal(CloudChargeState.Unknown, charge.State);
    }

    [Fact]
    public async Task Controlled_group_checks_reserve_and_accounts_for_larger_actual_charge()
    {
        var ledger = Ledger;
        ledger.SetOptionalLimits(Ceiling() with { PerBatch = .80m }, null);
        using var handler = new Handler(_ => Task.FromResult(Reply(.75m)));
        using var http = new CloudVisionHttp(new Keys(), handler, budget: ledger, mode: CloudProcessingMode.Controlled);
        var provider = new OpenRouterVisionProvider(http);
        Guid group = Guid.NewGuid();
        var blocked = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractRequisitesAsync(_profile, Request(1, group), default));
        Assert.Equal(CloudFailure.UnknownPrice, blocked.Failure);
        ledger.SetOptionalLimits(Ceiling() with { UpperBound = .20m, AllowManualEstimate = true, PerBatch = .80m }, null);
        await provider.ExtractRequisitesAsync(_profile, Request(1, group), default);
        Assert.Equal(CloudFailure.BudgetExceeded, (await Assert.ThrowsAsync<CloudRequestException>(() =>
            provider.ExtractRequisitesAsync(_profile, Request(2, group), default))).Failure);
        var entry = Assert.Single(ledger.Read().Charges);
        Assert.Equal(.75m, entry.Actual);
        Assert.Equal(.20m, entry.Reserved);
        Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData(CloudProcessingMode.Controlled)]
    [InlineData(CloudProcessingMode.Strict)]
    public async Task A_new_user_limit_requires_reconciliation_even_after_switching_profiles(CloudProcessingMode mode)
    {
        var ledger = new CloudBudgetLedger(_root, null, (_, tariff, _) => tariff.Version == "fixture-bound");
        using var unpricedHandler = new Handler(_ => Task.FromResult(Reply()));
        using var controlled = new CloudVisionHttp(new Keys(), unpricedHandler, budget: ledger, mode: CloudProcessingMode.Controlled);
        await new OpenRouterVisionProvider(controlled).ExtractRequisitesAsync(_profile, Request(1), default);
        var unknown = Assert.Single(ledger.Read().Charges);
        Assert.Equal(CloudChargeState.Unknown, unknown.State);
        Assert.False(unknown.HasMonetaryReserve);

        var other = _profile with { Id = Guid.NewGuid(), Model = "fixture/other" };
        var now = DateTimeOffset.UtcNow;
        ledger.SetOptionalLimits(Ceiling() with { ProfileId = other.Id, Model = other.Model, UpperBound = .20m,
            Monthly = 1m, PerOperation = 1m, Tariff = new("USD", "https://example.com/fixture", now.AddHours(-1),
                now.AddHours(1), "fixture-bound", [new(CloudBillingUnit.Request, .20m)], ContractBound: true) }, 1m);
        using var pricedHandler = new Handler(_ => Task.FromResult(Reply(.20m)));
        using var transport = new CloudVisionHttp(new Keys(), pricedHandler, budget: ledger, mode: mode);
        var provider = new OpenRouterVisionProvider(transport);

        var blocked = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractRequisitesAsync(other, Request(2), default));
        Assert.Equal(CloudFailure.UnknownPrice, blocked.Failure);
        Assert.Equal(0, pricedHandler.Posts);
        Assert.Equal(unknown, Assert.Single(ledger.Read().Charges));

        ledger.Reconcile(unknown.Id, .70m);
        await provider.ExtractRequisitesAsync(other, Request(2), default);
        var exhausted = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractRequisitesAsync(other, Request(3), default));
        Assert.Equal(CloudFailure.BudgetExceeded, exhausted.Failure);
        Assert.Equal(1, pricedHandler.Posts);
        var charges = ledger.Read().Charges;
        Assert.Equal(2, charges.Count);
        Assert.Equal(.70m, charges.Single(charge => charge.Id == unknown.Id).Actual);
        Assert.Equal(.20m, charges.Single(charge => charge.ProfileId == other.Id).Actual);
    }

    [Fact]
    public async Task A_limit_in_another_currency_does_not_expand_a_profile_limit_to_other_profiles()
    {
        var ledger = Ledger;
        using var unpricedHandler = new Handler(_ => Task.FromResult(Reply()));
        using var unpriced = new CloudVisionHttp(new Keys(), unpricedHandler, budget: ledger, mode: CloudProcessingMode.Controlled);
        await new OpenRouterVisionProvider(unpriced).ExtractRequisitesAsync(_profile, Request(1), default);

        var other = _profile with { Id = Guid.NewGuid(), Model = "fixture/other" };
        ledger.Configure(new([new("EUR", 1m)], [Ceiling() with { ProfileId = other.Id, Model = other.Model,
            UpperBound = .20m, Monthly = 1m, AllowManualEstimate = true }]));
        using var pricedHandler = new Handler(_ => Task.FromResult(Reply(.20m)));
        using var priced = new CloudVisionHttp(new Keys(), pricedHandler, budget: ledger, mode: CloudProcessingMode.Controlled);
        await new OpenRouterVisionProvider(priced).ExtractRequisitesAsync(other, Request(2), default);

        Assert.Equal(1, pricedHandler.Posts);
        var charges = ledger.Read().Charges;
        Assert.Equal(CloudChargeState.Unknown, charges.Single(charge => charge.ProfileId == _profile.Id).State);
        Assert.Equal(.20m, charges.Single(charge => charge.ProfileId == other.Id).Actual);
    }

    [Fact]
    public async Task A_profile_monthly_limit_applies_to_another_model_without_its_own_price()
    {
        var ledger = Ledger;
        var otherModel = _profile with { Model = "fixture/other" };
        ledger.Configure(new([], [Ceiling() with { Monthly = 1m }, Ceiling() with { Model = otherModel.Model }]));
        using var handler = new Handler(_ => Task.FromResult(Reply()));
        using var transport = new CloudVisionHttp(new Keys(), handler, budget: ledger, mode: CloudProcessingMode.Controlled);
        var provider = new OpenRouterVisionProvider(transport);

        var blocked = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractRequisitesAsync(otherModel, Request(1), default));
        Assert.Equal(CloudFailure.UnknownPrice, blocked.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Empty(ledger.Read().Charges);
    }

    [Fact]
    public async Task Active_revocation_cancels_transport_and_preserves_possible_charge()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allow = new CancellationTokenSource();
        using var handler = new Handler(async cancellation =>
        {
            started.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(20), cancellation);
            return Reply();
        });
        using var http = new CloudVisionHttp(new Keys(), handler, budget: Ledger, mode: CloudProcessingMode.Controlled,
            consentIsCurrent: (_, _) => !allow.IsCancellationRequested);
        var provider = new OpenRouterVisionProvider(http);
        var pending = provider.ExtractRequisitesAsync(_profile, Request(1), default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await allow.CancelAsync();
        Assert.Equal(CloudFailure.ConsentRevoked, (await Assert.ThrowsAsync<CloudRequestException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5)))).Failure);
        Assert.Equal(CloudFailure.ConsentRevoked, (await Assert.ThrowsAsync<CloudRequestException>(
            () => provider.ExtractRequisitesAsync(_profile, Request(2), default))).Failure);
        Assert.Equal(1, handler.Posts);
        Assert.Equal(CloudChargeState.Unknown, Assert.Single(Ledger.Read().Charges).State);
        allow.Dispose();
    }

    [Fact]
    public async Task Echoed_secret_in_provider_envelope_does_not_reach_capture_or_ledger()
    {
        var capture = new Capture();
        using var handler = new Handler(_ => Task.FromResult(Reply(echo: Secret)));
        using var http = new CloudVisionHttp(new Keys(), handler, capture: capture, budget: Ledger, mode: CloudProcessingMode.Controlled);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractRequisitesAsync(_profile, Request(1) with { AttemptId = Guid.NewGuid() }, default));
        Assert.Equal(CloudResponseIssue.SecretInResponse, error.ResponseIssue);
        Assert.Equal(0, capture.Writes);
        Assert.DoesNotContain(Secret, File.ReadAllText(Path.Combine(_root, "budget.json")));
    }

    [Fact]
    public void Cleanup_compacts_only_fully_imported_inactive_results_and_preserves_evidence()
    {
        var store = new JsonRecognitionStore(_root);
        var hash = new string('A', 64);
        Guid document = Guid.NewGuid();
        Guid material = Guid.NewGuid();
        var confirmed = Job();
        var unreviewed = Job();
        store.Save(confirmed);
        store.Save(unreviewed);
        store.RecordImport(new(document, material, hash, [new(confirmed.Id, "source.pdf", hash, 1, 1)], DateTimeOffset.UtcNow));
        var committed = new Dictionary<Guid, string> { [document] = hash };
        using (var owner = store.TryOwnJob(confirmed.Id))
        {
            Assert.NotNull(owner);
            Assert.Equal(0, store.CleanupDetails(null, committed).Compacted);
        }
        Assert.Equal(0, store.CleanupDetails(DateTimeOffset.UtcNow.AddDays(-30), committed).Compacted);
        var result = store.CleanupDetails(null, committed);
        Assert.Equal(1, result.Compacted);
        Assert.True(result.RemovedBytes > 0);
        Assert.Empty(store.ReadJob(confirmed.Id).Result!.Pages[0].Blocks);
        Assert.Equal(confirmed.Result!.Fields[0], store.ReadJob(confirmed.Id).Result!.Fields[0]);
        Assert.Single(store.ReadJob(unreviewed.Id).Result!.Pages[0].Blocks);
        Assert.Single(Directory.GetFiles(_root, "import-*.json"));

        RecognitionJob Job()
        {
            var id = Guid.NewGuid();
            var source = new RecognitionSource(Path.Combine(_root, "source.pdf"), "source.pdf", hash, 123);
            var result = new RecognitionResult(id, source, RecognizedKind.Passport,
                [new(1, RecognitionProvider.LocalPdfText, [new(new string('T', 4096))])],
                [new(Requisite.Number, "P-42", ValueState.Found, Verification.FormatValid, new(1, 0, "P-42"))], [], [], new());
            return new(id, source.Path, new(), RecognitionJobState.Ready, result, Sha256: hash);
        }
    }

    [Fact]
    public void Cleanup_reports_a_locked_snapshot_and_continues_with_other_records()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new JsonRecognitionStore(_root);
        var hash = new string('A', 64);
        var material = Guid.NewGuid();
        var committed = new Dictionary<Guid, string>();
        RecognitionJob CreateReviewed()
        {
            var job = Guid.NewGuid();
            var document = Guid.NewGuid();
            var source = new RecognitionSource(Path.Combine(_root, "sample.pdf"), "sample.pdf", hash, 10);
            var result = new RecognitionResult(job, source, RecognizedKind.Passport,
                [new(1, RecognitionProvider.LocalPdfText, [new("Detailed page text")])], [], [], [], new());
            var record = new RecognitionJob(job, source.Path, new(), RecognitionJobState.Ready, result, Sha256: hash);
            store.Save(record);
            store.RecordImport(new(document, material, hash, [new(job, "sample.pdf", hash, 1, 1)], DateTimeOffset.UtcNow));
            committed.Add(document, hash);
            return record;
        }

        var locked = CreateReviewed();
        var free = CreateReviewed();
        using (File.Open(Path.Combine(_root, $"job-{locked.Id:N}.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var outcome = store.CleanupDetails(null, committed);
            Assert.Equal(1, outcome.Failed);
            Assert.Equal(1, outcome.Compacted);
            Assert.True(store.ReadJob(free.Id).Result!.DetailsRemoved);
        }
        Assert.False(store.ReadJob(locked.Id).Result!.DetailsRemoved);
        Assert.Equal(1, store.CleanupDetails(null, committed).Compacted);
    }

    private CloudRequestCeiling Ceiling() => new(_profile.Id, _profile.Model, CloudEndpoints.Validate(_profile).AbsoluteUri,
        "USD", 0, null, null);

    private static CloudRequest Request(byte marker, Guid? batch = null) =>
        new(CloudRecognitionMode.DirectVision, RecognizedKind.Passport, [new(1, [marker], null)],
            StillApproved: () => true, BudgetGroupId: batch);

    private static HttpResponseMessage Reply(decimal? cost = null, string? echo = null) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "stop",
            message = new { content = "{}" } } }, usage = new { cost }, extra = echo })
    };

    private sealed class Keys : ICloudKeys { public string Read(CloudProfile profile) => Secret; }

    private sealed class Capture : IAutomaticResponseCapture
    {
        public int Writes { get; private set; }
        public bool SaveIfEnabled(Guid attemptId, string content) { Writes++; return true; }
    }

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Posts { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Posts++;
            return send(cancellationToken);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
