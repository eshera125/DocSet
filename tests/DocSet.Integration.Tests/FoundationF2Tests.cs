using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

public sealed class FoundationF2Tests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DocSet-F2-" + Guid.NewGuid().ToString("N"));
    private readonly CloudProfile _profile = new(Guid.NewGuid(), "Fixture", CloudProviderKind.OpenRouter,
        CloudEndpoints.OpenRouter, "fixture/model");
    private readonly FixedClock _clock = new(new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
    private static readonly CloudBillableRequest OnePage = new(1, 1, 1000, 400, 2048);

    [Theory]
    [InlineData("incomplete")]
    [InlineData("small-input")]
    [InlineData("other-fee")]
    [InlineData("unverified")]
    public async Task Operator_tariff_without_verified_maximum_cannot_send_automatically(string variant)
    {
        var tariff = variant switch
        {
            "incomplete" => Tariff() with { Rates = [new(CloudBillingUnit.Page, .03m)] },
            "small-input" => Tariff() with { InputTokenLimit = 1 },
            "other-fee" => Tariff() with { Rates = [.. Tariff().Rates, new(CloudBillingUnit.Other, .1m, Component: "service", MaximumUnits: 1)] },
            _ => Tariff()
        };
        var ledger = Ledger(Ceiling() with { Tariff = tariff });
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var input = Request() with { Mode = CloudRecognitionMode.TextAndVision, Pages = [new(1, [1, 2, 3], new string('x', 6000))] };
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractRequisitesAsync(_profile, input, default));
        Assert.Equal(CloudFailure.UnknownPrice, error.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Null(ledger.Quote(_profile, automatic: true)!.Approval);
        Assert.Empty(ledger.Read().Charges);
    }

    [Fact]
    public async Task Manual_reserve_allows_one_approved_send_but_never_a_batch()
    {
        var ledger = Ledger(Ceiling() with { Tariff = Tariff() with { ContractBound = false }, AllowManualEstimate = true });
        var quote = ledger.Quote(_profile)!;
        var request = Request() with { FinancialApproval = quote.Approval };
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger, requireFinancialApproval: true);
        var provider = new OpenRouterVisionProvider(http);
        var blocked = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile,
            request with { BudgetGroupId = Guid.NewGuid(), AuthorizedBatchMaximum = 4m }, default));
        Assert.Equal(CloudFailure.UnknownPrice, blocked.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.True(quote.Cost.IsManual);
        Assert.Null(quote.Cost.UpperBound);
        Assert.Null(quote.Cost.Indicative);
        Assert.NotNull(quote.Approval);
        await provider.ExtractAsync(_profile, request, default);
        Assert.Equal(1, handler.Posts);
        Assert.Equal(1m, Assert.Single(ledger.Read().Charges).Reserved);
    }

    [Fact]
    public async Task Repeat_approval_cannot_send_changed_payload_with_same_operation_and_attempt()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        var operation = Guid.NewGuid();
        await provider.ExtractAsync(_profile, Request() with { OperationId = operation }, default);
        var pending = Request() with { OperationId = operation };
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, pending, default));
        var repeat = Assert.IsType<CloudRepeatApproval>(error.RepeatApproval);
        var changed = pending with { Pages = Request(2).Pages, RepeatApproval = repeat };

        var rejected = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, changed, default));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, rejected.Failure);
        Assert.Equal(1, handler.Posts);
        Assert.Single(ledger.Read().Charges);
        await provider.ExtractAsync(_profile, pending with { RepeatApproval = repeat }, default);
        Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public async Task Reconciliation_between_reserve_and_send_invalidates_repeat_confirmation()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        using var handler = new CountingHandler { Reply = """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}""" };
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        await provider.ExtractAsync(_profile, Request(), default);
        var previous = Assert.Single(ledger.Read().Charges);
        int checks = 0;
        var repeat = Request() with
        {
            StillApproved = () =>
            {
                if (++checks == 2) ledger.Reconcile(previous.Id, .5m);
                return true;
            },
            ConfirmAdditionalCharge = (approval, _) => Task.FromResult(approval.PreviousHeld == 1m && !approval.PreviousCostKnown)
        };
        var changed = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, repeat, default));
        Assert.Equal(CloudFailure.PriceChanged, changed.Failure);
        Assert.Equal(1, handler.Posts);
        var charges = ledger.Read().Charges;
        Assert.Equal(.5m, charges[0].Actual);
        Assert.Equal(CloudChargeState.NotSent, charges[1].State);
    }

    [Fact]
    public async Task Model_and_processing_mode_define_separate_logical_operations_and_requests()
    {
        var ceiling = Ceiling() with { AllowManualEstimate = true };
        var ledger = Ledger(ceiling);
        var alternate = _profile with { Model = "fixture/alternate" };
        ledger.Configure(new([new("USD", 20m)], [ceiling, ceiling with { Model = alternate.Model }]));
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        var direct = Request() with { Pages = [new(1, [1, 2, 3], "synthetic OCR text")] };
        await provider.ExtractAsync(_profile, direct, default);
        await provider.ExtractAsync(alternate, direct with { AttemptId = Guid.NewGuid() }, default);
        await provider.ExtractAsync(_profile, direct with { Mode = CloudRecognitionMode.TextAndVision, AttemptId = Guid.NewGuid() }, default);
        var charges = ledger.Read().Charges;
        Assert.Equal(3, handler.Posts);
        Assert.Equal(3, charges.Select(charge => charge.OperationId).Distinct().Count());
        Assert.Equal(3, charges.Select(charge => charge.RequestFingerprint).Distinct().Count());
        Assert.All(charges, charge => Assert.Null(charge.RepeatOf));
    }

    [Theory]
    [InlineData("duplicate-attempt")]
    [InlineData("orphan-repeat")]
    [InlineData("self-repeat")]
    [InlineData("unrelated-repeat")]
    [InlineData("negative-actual")]
    [InlineData("negative-reported")]
    [InlineData("missing-actual")]
    [InlineData("missing-reserve")]
    [InlineData("bad-currency")]
    [InlineData("bad-reported-currency")]
    [InlineData("bad-charge-date")]
    [InlineData("early-confirmation")]
    [InlineData("future-at-month-boundary")]
    [InlineData("empty-group")]
    [InlineData("sent-with-response-on-reserve")]
    public async Task Semantically_corrupt_journal_keeps_original_bytes_and_blocks_transport(string fault)
    {
        var ceiling = Ceiling() with { AllowManualEstimate = true };
        if (fault == "future-at-month-boundary") _clock.Now = new(2026, 12, 31, 23, 59, 0, TimeSpan.Zero);
        var ledger = Ledger(ceiling);
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        await provider.ExtractAsync(_profile, Request(1), default);
        await provider.ExtractAsync(_profile, Request(2), default);
        var path = Path.Combine(_root, "budget.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var first = node["Charges"]![0]!.AsObject();
        var last = node["Charges"]![1]!.AsObject();
        switch (fault)
        {
            case "duplicate-attempt": last["AttemptId"] = first["AttemptId"]!.DeepClone(); break;
            case "orphan-repeat": last["RepeatOf"] = Guid.NewGuid(); break;
            case "self-repeat": last["RepeatOf"] = last["Id"]!.DeepClone(); break;
            case "unrelated-repeat": last["RepeatOf"] = first["Id"]!.DeepClone(); break;
            case "negative-actual": last["State"] = (int)CloudChargeState.Unknown; last["Actual"] = -1m; break;
            case "negative-reported": last["ReportedAmount"] = -1m; break;
            case "missing-actual": last.Remove("Actual"); break;
            case "missing-reserve": last.Remove("Reserved"); break;
            case "bad-currency": last["Currency"] = "usd"; break;
            case "bad-reported-currency": last["ReportedCurrency"] = "EU"; break;
            case "bad-charge-date": last["ChargedAt"] = DateTimeOffset.MinValue; break;
            case "early-confirmation": last["ConfirmedAt"] = _clock.Now.AddDays(-1); break;
            case "future-at-month-boundary":
                last["Created"] = _clock.Now.AddMinutes(1);
                last["ConfirmedAt"] = _clock.Now.AddMinutes(1);
                break;
            case "empty-group": last["GroupId"] = Guid.Empty; break;
            case "sent-with-response-on-reserve": last["State"] = (int)CloudChargeState.Reserved; last["Actual"] = null; break;
        }
        byte[] damaged = JsonSerializer.SerializeToUtf8Bytes(node);
        File.WriteAllBytes(path, damaged);

        var error = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, Request(3), default));
        Assert.Equal(CloudFailure.BudgetUnavailable, error.Failure);
        Assert.Equal(2, handler.Posts);
        Assert.Throws<InvalidDataException>(() => ledger.SetLimit(new("USD", 20m), ceiling));
        Assert.Equal(damaged, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(CloudProviderKind.Gemini)]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    public async Task Usage_counts_reasoning_once_and_preserves_provider_total(CloudProviderKind kind)
    {
        var profile = _profile with { Provider = kind, Model = "fixture", Endpoint = kind switch
        {
            CloudProviderKind.Gemini => CloudEndpoints.Gemini,
            CloudProviderKind.OpenAiCompatible => CloudEndpoints.OpenAi,
            _ => CloudEndpoints.OpenRouter
        } };
        var ledger = Ledger(Ceiling() with { Model = profile.Model, Endpoint = CloudEndpoints.Validate(profile).AbsoluteUri,
            AllowManualEstimate = true });
        using var handler = new CountingHandler { Reply = kind == CloudProviderKind.Gemini
            ? """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{}"}]}}],"usageMetadata":{"promptTokenCount":100,"candidatesTokenCount":20,"thoughtsTokenCount":7,"totalTokenCount":127}}"""
            : """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":100,"completion_tokens":27,"total_tokens":127,"cost":0.125,"completion_tokens_details":{"reasoning_tokens":7}}}""" };
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        ICloudVisionProvider provider = kind switch
        {
            CloudProviderKind.Gemini => new GeminiVisionProvider(http),
            CloudProviderKind.OpenAiCompatible => new OpenAiCompatibleVisionProvider(http),
            _ => new OpenRouterVisionProvider(http)
        };
        var usage = (await provider.ExtractAsync(profile, Request(), default)).Usage;
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(27, usage.OutputTokens);
        Assert.Equal(7, usage.ReasoningTokens);
        Assert.Equal(127, usage.TotalTokens);
        Assert.Equal(kind == CloudProviderKind.Gemini ? 20 : (int?)null, usage.VisibleOutputTokens);
        Assert.Null(usage.EstimatedUsd);
        Assert.Equal(1, handler.Posts);
        var charge = Assert.Single(ledger.Read().Charges);
        Assert.Equal(27, charge.OutputTokens);
        Assert.Equal(7, charge.ReasoningTokens);
        Assert.Equal(kind == CloudProviderKind.OpenRouter ? .125m : (decimal?)null, charge.Actual);
        Assert.Equal(kind == CloudProviderKind.OpenRouter ? CloudChargeState.Confirmed : CloudChargeState.Unknown, charge.State);
    }

    [Fact]
    public void Contract_tariff_reserves_input_output_images_pages_reasoning_and_additional_units()
    {
        var ledger = Ledger(Ceiling() with { Tariff = Tariff() }, verifyFixtureTariff: true);
        using var a = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage, automatic: true);
        using var b = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage with
        { Pages = 3, Images = 3, TextBytes = 1200, PayloadBytes = 3000 }, automatic: true);
        var charges = ledger.Read().Charges;
        Assert.Equal(.112396m, charges[0].Reserved);
        Assert.Equal(.212396m, charges[1].Reserved);
        Assert.Equal(.104496m, charges[0].Indicative);
        Assert.Equal("fixture-v1", charges[1].TariffVersion);
        Assert.Equal(3, charges[1].Images);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("unbounded")]
    [InlineData("manual")]
    public async Task Automatic_without_a_current_upper_bound_never_reaches_transport(string variant)
    {
        var tariff = variant switch
        {
            "stale" => Tariff() with { RetrievedAt = _clock.Now.AddDays(-2), ValidUntil = _clock.Now },
            "unbounded" => Tariff() with { ReasoningTokenLimit = null },
            _ => null
        };
        var ledger = Ledger(Ceiling() with { Tariff = tariff, AllowManualEstimate = variant == "manual" });
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            provider.ExtractRequisitesAsync(_profile, Request(), default));
        Assert.Equal(CloudFailure.UnknownPrice, error.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Empty(ledger.Read().Charges);
    }

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    [InlineData(CloudProviderKind.Gemini)]
    public async Task Every_provider_blocks_without_applicable_approval_and_at_zero_monthly_limit(CloudProviderKind kind)
    {
        var profile = _profile with { Provider = kind, Endpoint = kind switch
        {
            CloudProviderKind.OpenRouter => CloudEndpoints.OpenRouter,
            CloudProviderKind.OpenAiCompatible => CloudEndpoints.OpenAi,
            _ => CloudEndpoints.Gemini
        }, Model = "fixture" };
        var ceiling = Ceiling() with { Model = profile.Model, Endpoint = CloudEndpoints.Validate(profile).AbsoluteUri,
            AllowManualEstimate = true };
        var ledger = Ledger(ceiling, userBudget: 0);
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger, requireFinancialApproval: true);
        ICloudVisionProvider provider = kind switch
        {
            CloudProviderKind.OpenRouter => new OpenRouterVisionProvider(http),
            CloudProviderKind.OpenAiCompatible => new OpenAiCompatibleVisionProvider(http),
            _ => new GeminiVisionProvider(http)
        };
        var noApproval = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(profile, Request(), default));
        Assert.Equal(CloudFailure.PriceChanged, noApproval.Failure);
        var request = Request() with { FinancialApproval = ledger.Quote(profile)!.Approval };
        var noBudget = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(profile, request, default));
        Assert.Equal(CloudFailure.BudgetExceeded, noBudget.Failure);
        Assert.Equal(0, handler.Posts);
    }

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter)]
    [InlineData(CloudProviderKind.OpenAiCompatible)]
    [InlineData(CloudProviderKind.Gemini)]
    public async Task ProviderManaged_succeeds_for_every_provider_without_price_and_with_zero_monthly_limit(CloudProviderKind kind)
    {
        var profile = _profile with { Provider = kind, Endpoint = kind switch
        {
            CloudProviderKind.OpenRouter => CloudEndpoints.OpenRouter,
            CloudProviderKind.OpenAiCompatible => CloudEndpoints.OpenAi,
            _ => CloudEndpoints.Gemini
        }, Model = "fixture" };
        var ceiling = Ceiling() with { Model = profile.Model, Endpoint = CloudEndpoints.Validate(profile).AbsoluteUri,
            Monthly = 0m, PerOperation = 0m, PerBatch = 0m };
        var ledger = Ledger(ceiling, userBudget: 0m);
        using var handler = new CountingHandler { Reply = kind == CloudProviderKind.Gemini
            ? """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":"{}"}]}}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":5,"totalTokenCount":15}}"""
            : """{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""" };
        using var http = CloudVisionHttp.CreateProviderManagedForTest(new SyntheticKeys(), handler, ledger, policyRevision: Guid.NewGuid());
        ICloudVisionProvider provider = kind switch
        {
            CloudProviderKind.OpenRouter => new OpenRouterVisionProvider(http),
            CloudProviderKind.OpenAiCompatible => new OpenAiCompatibleVisionProvider(http),
            _ => new GeminiVisionProvider(http)
        };
        await provider.ExtractAsync(profile, Request(), default);
        Assert.Equal(1, handler.Posts);
        var charge = Assert.Single(ledger.Read().Charges);
        Assert.Equal(0m, charge.Reserved);
        Assert.False(charge.HasMonetaryReserve);
        Assert.False(charge.HasMonetaryLimit);
        Assert.Equal(CloudAdmissionStrategy.ProviderManaged, charge.AdmissionStrategy);
        Assert.Null(charge.Actual);
        Assert.Equal(CloudChargeState.Unknown, charge.State);
    }

    [Fact]
    public async Task Legacy_v2_journal_rejects_ProviderManaged_enum_and_blocks_transport()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        var path = Path.Combine(_root, "budget.json");
        var badCharge = new CloudCharge(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), _profile.Id, _profile.Model,
            "USD", _clock.Now.AddMinutes(-5), 0m, CloudChargeState.Unknown,
            HasMonetaryLimit: false, HasMonetaryReserve: false, AdmissionStrategy: CloudAdmissionStrategy.ProviderManaged);
        string damaged = JsonSerializer.Serialize(new { Version = 2, Settings = ledger.Read().Settings, Charges = new[] { badCharge } });
        File.WriteAllText(path, damaged);

        using var handler = new CountingHandler();
        using var http = CloudVisionHttp.CreateProviderManagedForTest(new SyntheticKeys(), handler, ledger);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractAsync(_profile, Request(), default));
        Assert.Equal(CloudFailure.BudgetUnavailable, error.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Equal(damaged, File.ReadAllText(path));
    }

    [Fact]
    public async Task Changed_quote_between_reservation_and_send_cannot_reach_transport()
    {
        var ceiling = Ceiling() with { AllowManualEstimate = true };
        var ledger = Ledger(ceiling);
        int checks = 0;
        var request = Request() with
        {
            FinancialApproval = ledger.Quote(_profile)!.Approval,
            StillApproved = () =>
            {
                if (++checks == 2) ledger.SetLimit(new("USD", 20m), ceiling with { UpperBound = 2m });
                return true;
            }
        };
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger, requireFinancialApproval: true);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractAsync(_profile, request, default));
        Assert.Equal(CloudFailure.PriceChanged, error.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Equal(CloudChargeState.NotSent, Assert.Single(ledger.Read().Charges).State);
    }

    [Fact]
    public async Task Failed_http_and_other_currency_are_unknown_and_keep_the_original_reserve()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true, Currency = "EUR" });
        using var handler = new CountingHandler((int)HttpStatusCode.BadGateway);
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, Request(), default));
        Assert.Equal(1, handler.Posts);
        var first = Assert.Single(ledger.Read().Charges);
        Assert.Equal(CloudChargeState.Unknown, first.State);
        Assert.Equal(502, first.HttpStatus);
        Assert.Equal(1m, CloudBudgetLedger.Held(first));
        Assert.Null(first.Actual);

        using var success = new CountingHandler();
        using var second = new CloudVisionHttp(new SyntheticKeys(), success, budget: ledger);
        await new OpenRouterVisionProvider(second).ExtractAsync(_profile, Request(2), default);
        var other = ledger.Read().Charges[1];
        Assert.Equal(CloudChargeState.Unknown, other.State);
        Assert.Equal("USD", other.ReportedCurrency);
        Assert.Equal(.1m, other.ReportedAmount);
        Assert.Null(other.Actual);
    }

    [Fact]
    public async Task Repeat_is_bound_to_attempt_and_expires_and_cannot_be_replayed()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        await provider.ExtractAsync(_profile, Request(), default);
        var pending = Request();
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, pending, default));
        var repeat = Assert.IsType<CloudRepeatApproval>(error.RepeatApproval);
        await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile,
            Request() with { RepeatApproval = repeat }, default));
        _clock.Now = _clock.Now.AddMinutes(6);
        await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile,
            pending with { RepeatApproval = repeat }, default));
        Assert.Equal(1, handler.Posts);
        await provider.ExtractAsync(_profile, pending with { ConfirmAdditionalCharge = (_, _) => Task.FromResult(true) }, default);
        Assert.Equal(2, handler.Posts);
        await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile,
            pending with { ConfirmAdditionalCharge = (_, _) => Task.FromResult(true) }, default));
        Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public void Profile_budget_spans_models_and_batch_limit_spans_operations()
    {
        var ceiling = Ceiling() with { AllowManualEstimate = true, Monthly = 2m, PerBatch = 1m };
        var ledger = Ledger(ceiling);
        var other = _profile with { Model = "fixture/alternate" };
        ledger.Configure(new([new("USD", 20m)], [ceiling, ceiling with { Model = other.Model, Monthly = 10m }]));
        var batch = Guid.NewGuid();
        using var a = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage, groupId: batch);
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(other, Guid.NewGuid(), Guid.NewGuid(), OnePage, groupId: batch)).Failure);
        using var b = ledger.Reserve(other, Guid.NewGuid(), Guid.NewGuid(), OnePage);
        b.MarkSending();
        b.Complete(new(1, 1, 1m), new(200));
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(other, Guid.NewGuid(), Guid.NewGuid(), OnePage)).Failure);
    }

    [Fact]
    public void Actual_overrun_consumes_the_authorized_batch_amount_even_after_completion()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        var batch = Guid.NewGuid();
        using var first = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage, groupId: batch,
            authorizedBatchMaximum: 2m);
        first.MarkSending();
        first.Complete(new(2, 3, 1.5m), new(200));
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage, groupId: batch)).Failure);
        Assert.Equal(1.5m, Assert.Single(ledger.Read().Charges).Actual);
    }

    [Fact]
    public async Task Corrupt_legacy_journal_cannot_be_replaced_or_allow_new_requests()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true });
        string path = Path.Combine(_root, "budget.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        node.Remove("Version");
        Assert.True(node["Settings"]!["Ceilings"]![0]!.AsObject().Remove("UpperBound"));
        string damaged = node.ToJsonString();
        File.WriteAllText(path, damaged);
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractAsync(_profile, Request(), default));
        Assert.Equal(CloudFailure.BudgetUnavailable, error.Failure);
        Assert.Equal(0, handler.Posts);
        Assert.Throws<InvalidDataException>(() => ledger.SetLimit(new("USD", 20m), Ceiling()));
        Assert.Equal(damaged, File.ReadAllText(path));
    }

    [Fact]
    public async Task Legacy_history_blocks_an_unmapped_paid_send_until_a_model_scoped_decision()
    {
        var ceiling = Ceiling();
        var ledger = Ledger(ceiling);
        var old = new CloudCharge(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), _profile.Id, _profile.Model,
            "USD", _clock.Now.AddDays(-1), .5m, CloudChargeState.Confirmed, Actual: .3m);
        var originalSettings = ledger.Read().Settings;
        File.WriteAllText(Path.Combine(_root, "budget.json"), JsonSerializer.Serialize(new
        {
            Settings = new
            {
                originalSettings.UserLimits,
                Ceilings = new[] { new { ceiling.ProfileId, ceiling.Model, ceiling.Endpoint, ceiling.Currency,
                    ceiling.UpperBound, ceiling.Monthly, ceiling.PerOperation, ceiling.MaxPages, ceiling.MaxRequestMiB,
                    ceiling.MaxOutputTokens, ceiling.EnableThinking } }
            },
            Charges = new[] { old }
        }));
        Assert.Null(ledger.Quote(_profile)!.Approval);
        ledger.SetLimit(new("USD", 20m), ceiling with { AllowManualEstimate = true });
        Assert.Equal(old, Assert.Single(ledger.Read().Charges));

        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => provider.ExtractAsync(_profile, Request(), default));
        Assert.True(error.RepeatApproval?.LegacyUnmapped);
        Assert.Equal(0, handler.Posts);
        await provider.ExtractAsync(_profile, Request() with { ConfirmAdditionalCharge =
            (prior, _) => Task.FromResult(prior.LegacyUnmapped && prior.PreviousReservationId == old.Id) }, default);
        Assert.Equal(1, handler.Posts);
        Assert.Equal(old, ledger.Read().Charges[0]);
    }

    [Fact]
    public void Reconciliation_with_a_verified_charge_date_uses_that_month_and_keeps_carry_history()
    {
        var ledger = Ledger(Ceiling() with { AllowManualEstimate = true }, userBudget: 1m);
        using (var pending = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage)) pending.MarkSending();
        _clock.Now = _clock.Now.AddDays(2);
        var unknown = Assert.Single(ledger.Read().Charges);
        var carry = Assert.Single(CloudBudgetLedger.Summarize([unknown], _clock.Now, includeCarried: true));
        Assert.Equal(1m, carry.CarriedReserve);
        Assert.Equal(0m, carry.Confirmed);
        DateTimeOffset effective = _clock.Now.AddDays(-1);
        ledger.Reconcile(unknown.Id, 1.2m, "Synthetic invoice", effective);
        var charge = Assert.Single(ledger.Read().Charges);
        Assert.Equal(1.2m, Assert.Single(CloudBudgetLedger.Summarize([charge], effective)).Confirmed);
        Assert.Equal(effective, charge.ChargedAt);
        Assert.Equal(_clock.Now, charge.ReconciledAt);
        Assert.Equal(1m, charge.Reserved);
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage)).Failure);
    }

    [Fact]
    public async Task Catalog_refresh_uses_get_and_preserves_a_known_tariff_when_data_degrades()
    {
        Directory.CreateDirectory(_root);
        using var handler = new CountingHandler();
        using var http = new CloudVisionHttp(new SyntheticKeys(), handler);
        var catalog = new OpenRouterCatalog(http, _root);
        handler.Metadata = """{"data":[{"id":"fixture/model","context_length":8000,"pricing":{"prompt":"0.000002","completion":"0.00001","image":"0.02","request":"0.003"}}]}""";
        var first = Assert.Single((await catalog.RefreshAsync(default)).Models).Tariff;
        Assert.NotNull(first);
        Assert.False(first.ContractBound);
        handler.Metadata = """{"data":[{"id":"fixture/model","pricing":{"prompt":"not-a-rate","completion":"0"}}]}""";
        var retained = Assert.Single((await catalog.RefreshAsync(default)).Models).Tariff;
        Assert.Equal(first.Version, retained?.Version);
        Assert.Equal(first.RetrievedAt, retained?.RetrievedAt);
        handler.Metadata = null;
        Assert.True((await catalog.RefreshAsync(default)).Cached);
        Assert.Equal(0, handler.Posts);
        Assert.Equal(3, handler.Gets);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(10000)]
    public async Task Measure_local_ledger_with_growing_synthetic_history(int count)
    {
        var ceiling = Ceiling() with { AllowManualEstimate = true, UpperBound = .1m };
        var ledger = Ledger(ceiling);
        var charges = Enumerable.Range(0, count).Select(i => new CloudCharge(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            _profile.Id, _profile.Model, "USD", _clock.Now.AddMonths(-1), .1m, CloudChargeState.Confirmed,
            .05m, i, 40, Provider: CloudProviderKind.OpenRouter)).ToArray();
        string path = Path.Combine(_root, "budget.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { Version = 2, Settings = ledger.Read().Settings, Charges = charges }));
        long bytes = new FileInfo(path).Length;
        var timer = Stopwatch.StartNew();
        var read = ledger.Read();
        double readMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var summary = CloudBudgetLedger.Summarize(read.Charges, _clock.Now.AddMonths(-1));
        double statsMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        Assert.NotNull(ledger.Quote(_profile));
        double quoteMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        using var reserve = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage);
        double reserveMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        reserve.MarkSending();
        reserve.Complete(new(3, 5, .15m), new(200));
        double completeMs = timer.Elapsed.TotalMilliseconds;
        reserve.Dispose();
        timer.Restart();
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            using var parallel = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), OnePage);
        })));
        double concurrentMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var unfinished = charges[0] with { State = CloudChargeState.Sending, Actual = null, InputTokens = null, OutputTokens = null };
        File.WriteAllText(path, JsonSerializer.Serialize(new { Version = 2, Settings = read.Settings,
            Charges = charges.Skip(1).Append(unfinished) }));
        timer.Restart();
        Assert.Equal(CloudChargeState.Unknown, ledger.Read().Charges[^1].State);
        double recoverMs = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(count, Assert.Single(summary).Requests);
        output.WriteLine($"{count} entries, {bytes} bytes; read={readMs:F1} ms; statistics={statsMs:F1} ms; quote={quoteMs:F1} ms; " +
            $"reserve={reserveMs:F1} ms; send+finish={completeMs:F1} ms; parallel={concurrentMs:F1} ms; recovery={recoverMs:F1} ms");
    }

    private CloudBudgetLedger Ledger(CloudRequestCeiling ceiling, decimal userBudget = 20m, bool verifyFixtureTariff = false)
    {
        var ledger = verifyFixtureTariff
            ? new CloudBudgetLedger(_root, _clock, (_, tariff, request) => tariff.Version == "fixture-v1" && request.Images <= 3)
            : new CloudBudgetLedger(_root, _clock);
        ledger.Configure(new([new(ceiling.Currency, userBudget)], [ceiling]));
        return ledger;
    }

    private CloudRequestCeiling Ceiling() => new(_profile.Id, _profile.Model, CloudEndpoints.Validate(_profile).AbsoluteUri,
        "USD", 1m, 20m, 20m);

    private CloudTariff Tariff() => new("USD", "https://example.com/fixture", _clock.Now.AddHours(-1), _clock.Now.AddHours(1),
        "fixture-v1", [new(CloudBillingUnit.InputToken, 1m, 1_000_000), new(CloudBillingUnit.OutputToken, 2m, 1_000_000),
            new(CloudBillingUnit.Image, .02m), new(CloudBillingUnit.Page, .03m), new(CloudBillingUnit.Request, .01m),
            new(CloudBillingUnit.ReasoningToken, 3m, 1_000_000), new(CloudBillingUnit.Other, .01m, Component: "fixture-fee", MaximumUnits: 4)],
        InputTokenLimit: 8000, ReasoningTokenLimit: 100, ContractBound: true);

    private static CloudRequest Request(byte marker = 1) => new(CloudRecognitionMode.DirectVision, RecognizedKind.Passport,
        [new(1, [0xff, 0xd8, marker], null)], AttemptId: Guid.NewGuid(), StillApproved: () => true);

    private sealed class CountingHandler(int status = 200) : HttpMessageHandler
    {
        public int Posts { get; private set; }
        public int Gets { get; private set; }
        public string? Metadata { get; set; }
        public string Reply { get; init; } = """{"id":"gen-test","choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"cost":0.1}}""";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Gets++;
                if (Metadata is null) throw new HttpRequestException("offline");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Metadata) });
            }
            Posts++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(Reply)
            });
        }
    }

    private sealed class SyntheticKeys : ICloudKeys
    {
        public string Read(CloudProfile profile) => "synthetic-f2-key";
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
