using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Integration.Tests;

public sealed class AutomaticVisionTests
{
    [Fact]
    public async Task Saved_manual_response_loads_in_both_paths_with_automatic_application_still_guarded()
    {
        const string saved = """
            {"type":"passport","type_source":{"page":1,"quote":"Паспорт изделия"},
             "number":{"page":1,"quote":"Номер паспорта: П-02","value":"П-02"},
             "issued":{"page":1,"quote":"Дата оформления: 05.04.2026","value":"05.04.2026"},
             "expires":null,"manufacturer":null,"product":null,"models":null}
            """;
        using var source = new SourceFile();
        var manual = CloudRequisiteSchema.Parse(saved, new HashSet<int> { 1 }, 1, RecognitionProvider.OpenRouterVision);
        Assert.Equal("П-02", manual.Fields.Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal("05.04.2026", manual.Fields.Single(field => field.Field == Requisite.Date).Value);
        Assert.Equal(DocumentDateMeaning.Preparation, manual.Fields.Single(field => field.Field == Requisite.Date).DateMeaning);
        var automatic = await Run(source, new Handler((_, _) => Task.FromResult(Reply(saved))),
            dateEvidence: "Дата оформления: 05.04.2026");
        Assert.Equal("П-02", automatic.Fields.Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal("05.04.2026", automatic.Fields.Single(field => field.Field == Requisite.Date).Value);
        Assert.True(automatic.Ambiguous);
    }

    [Fact]
    public async Task Same_captured_answer_uses_one_decoder_and_keeps_siblings_in_both_workflows()
    {
        using var source = new SourceFile();
        string content = "```json\r\n" + Simple.Replace("\"page\":1,\"quote\":\"Дата оформления",
            "\"page\":9,\"quote\":\"Дата оформления", StringComparison.Ordinal) + "\r\n```";
        var capture = new Capture();
        var mockedAutomatic = new Handler((_, _) => Task.FromResult(Reply(content)));
        var automatic = await Run(source, mockedAutomatic, capture: capture);
        string saved = Assert.Single(capture.Items).Text;
        var fixture = new FixturePages(false, false, false);
        var mockedManual = new Handler((_, _) => Task.FromResult(Reply(saved)));
        using var http = new CloudVisionHttp(new Keys(), mockedManual);
        var cloud = new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http)]);
        var plan = await cloud.PrepareAsync(source.Path, CloudRecognitionMode.DirectVision, default);
        var manual = await cloud.ReadAsync(plan.Approve(Profile, plan.Kind, [1]), default);
        foreach (var result in new[] { automatic, manual })
        {
            Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).Value);
            var issue = new CloudResponseProblem(CloudResponseStage.Structure, CloudResponseIssue.InvalidPage, "$.date.page");
            Assert.Contains(issue, result.Cloud!.Problems!);
            Assert.True(result.Cloud.ModelJsonParsed);
        }

        var replay = CloudRecognition.ReplayRequisiteResponse(saved, [1], 1);
        Assert.Equal(manual.Cloud!.Problems, replay.Manual.Problems);
        Assert.Equal(automatic.Cloud!.Problems, replay.Automatic.Problems);
        Assert.Equal(1, mockedAutomatic.Calls);
        Assert.Equal(1, mockedManual.Calls);
    }

    private static readonly CloudProfile Profile = new(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter,
        CloudEndpoints.OpenRouter, "manual-profile-model", CloudOutputFormat.JsonObject);
    private const string Simple = """
        {"type":"passport","type_source":{"page":1,"quote":"Паспорт изделия"},
         "number":{"page":1,"quote":"Паспорт № П-02","value":"П-02","meaning":"document"},
         "date":{"page":1,"quote":"Дата оформления: март 2026","value":"2026-03","meaning":"preparation"},
         "valid_from":null,"expiration":null,"ambiguous":false}
        """;
    private const string Missing = """
        {"type":"passport","type_source":{"page":1,"quote":"Паспорт изделия"},
         "number":null,"date":null,"valid_from":null,"expiration":null,"ambiguous":false}
        """;

    [Theory]
    [InlineData("{\"state\":\"not_stated\"}")]
    [InlineData("{\"page\":1,\"quote\":\"Дата оформления: март 2026\",\"state\":\"not_stated\"}")]
    public async Task Unsupported_absence_is_unknown_and_never_a_certified_validity_state(string absent)
    {
        using var source = new SourceFile();
        string content = Simple.Replace("\"valid_from\":null", "\"valid_from\":" + absent, StringComparison.Ordinal)
            .Replace("\"expiration\":null", "\"expiration\":" + absent, StringComparison.Ordinal);
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(content))));

        Assert.All(result.Fields.Where(field => field.Field is Requisite.ValidFrom or Requisite.Expiration), field =>
        {
            Assert.Equal(ValueState.NotFound, field.State);
            Assert.Equal(Verification.Review, field.Verification);
            Assert.Equal("not_stated", field.RawValue);
            Assert.Null(field.StructuredDate);
        });
        Assert.Equal(Verification.FormatValid, result.Fields.Single(field => field.Field == Requisite.Date).Verification);
    }

    [Fact]
    public void Conflicting_date_aliases_block_only_the_date_in_both_replays()
    {
        string content = Simple.Replace("\"valid_from\":null",
            """
            "issued":{"page":1,"quote":"Дата оформления: 05.04.2026","value":"05.04.2026"},"valid_from":null
            """, StringComparison.Ordinal);
        var replay = CloudRecognition.ReplayRequisiteResponse(content, [1], 1);
        foreach (var path in new[] { replay.Automatic, replay.Manual })
        {
            Assert.Equal("П-02", path.Fields.Single(field => field.Field == Requisite.Number).Value);
            var date = path.Fields.Single(field => field.Field == Requisite.Date);
            Assert.Equal(Verification.Invalid, date.Verification);
            Assert.True(date.StructuredDate?.NeedsReview);
            Assert.Contains(new(CloudResponseStage.Structure, CloudResponseIssue.InvalidFieldFormat, "$.date"), path.Problems);
        }
    }

    [Fact]
    public async Task OpenRouter_sends_one_requisite_payload_with_selected_model_and_mode()
    {
        using var source = new SourceFile();
        var mock = new Handler(async (request, token) =>
        {
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);
            var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement;
            Assert.Equal("manual-profile-model", json.GetProperty("model").GetString());
            var routing = json.GetProperty("provider");
            Assert.True(routing.GetProperty("zdr").GetBoolean());
            Assert.False(routing.GetProperty("allow_fallbacks").GetBoolean());
            Assert.False(routing.TryGetProperty("only", out _));
            Assert.Equal("json_object", json.GetProperty("response_format").GetProperty("type").GetString());
            Assert.Equal(2048, json.GetProperty("max_tokens").GetInt32());
            var messages = json.GetProperty("messages");
            Assert.DoesNotContain("manufacturer", messages[0].GetProperty("content").GetString());
            var parts = messages[1].GetProperty("content");
            Assert.Equal(2, parts.GetArrayLength());
            Assert.Contains("Паспорт", parts[0].GetProperty("text").GetString());
            return Reply(Simple);
        });
        var result = await Run(source, mock);
        Assert.Equal(1, mock.Calls);
        Assert.Equal(CloudRecognitionMode.TextAndVision, result.Cloud!.Mode);
        Assert.Empty(result.Cloud.Problems!);
        Assert.Equal("gen-fixture-01", result.Cloud.Response!.ResponseId);
        Assert.Equal("stop", result.Cloud.Response.FinishReason);
        Assert.Equal(3614, result.Cloud.Usage!.TotalTokens);
        Assert.Equal(11, result.Cloud.Usage.ReasoningTokens);
        Assert.False(result.Ambiguous);
        Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).Value);
        var date = result.Fields.Single(field => field.Field == Requisite.Date);
        Assert.Equal("03.2026", date.Value);
        Assert.Equal(DocumentDateMeaning.Preparation, date.DateMeaning);
        Assert.Equal(DocumentDatePrecision.Month, date.DatePrecision);
        Assert.Equal(1, date.Source!.Page);
    }

    [Fact]
    public async Task Unavailable_ocr_uses_direct_vision_once_and_leaves_missing_fields_empty()
    {
        using var source = new SourceFile();
        var mock = new Handler(async (request, token) =>
        {
            var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)).RootElement;
            string label = json.GetProperty("messages")[1].GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.DoesNotContain("OCR", label);
            return Reply(Missing);
        });
        var result = await Run(source, mock, unreadable: true);
        Assert.Equal(1, mock.Calls);
        Assert.Equal(CloudRecognitionMode.DirectVision, result.Cloud!.Mode);
        Assert.Null(result.Fields.Single(field => field.Field == Requisite.Number).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_different_labeled_local_number_blocks_vision_but_missing_text_is_reported_separately(bool unreadable)
    {
        using var source = new SourceFile();
        var reply = Simple.Replace("Паспорт № П-02", "Паспорт № П-99").Replace("\"П-02\"", "\"П-99\"");
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(reply))), unreadable: unreadable);
        var number = result.Fields.Single(field => field.Field == Requisite.Number);
        Assert.Equal("П-99", number.Value);
        Assert.Equal(unreadable ? Verification.FormatValid : Verification.Review, number.Verification);
        Assert.Equal(unreadable ? LocalEvidence.NoConfirmation : LocalEvidence.Conflict, number.LocalEvidence);
        Assert.NotNull(number.Source);
        Assert.Null(number.Source.Block);
        if (!unreadable)
            Assert.Contains(new(CloudResponseStage.Evidence, CloudResponseIssue.EvidenceMismatch, "$.number.quote"),
                result.Cloud!.Problems!);
    }

    [Theory]
    [InlineData(false, LocalEvidence.NoConfirmation)]
    [InlineData(true, LocalEvidence.OcrError)]
    public async Task Grounded_passport_date_survives_unavailable_local_text(bool ocrError, LocalEvidence expected)
    {
        using var source = new SourceFile();
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(Simple))), unreadable: true, ocrError: ocrError);
        var date = result.Fields.Single(field => field.Field == Requisite.Date);
        Assert.Equal("03.2026", date.Value);
        Assert.Equal(DocumentDateMeaning.Preparation, date.DateMeaning);
        Assert.Equal(DocumentDatePrecision.Month, date.DatePrecision);
        Assert.Equal(Verification.FormatValid, date.Verification);
        Assert.Equal(expected, date.LocalEvidence);
        Assert.True(date.StructuredDate!.NeedsReview);
        Assert.Null(date.Source!.Block);
    }

    [Theory]
    [InlineData("Дата оформления:\n 05 / 04 / 2026", LocalEvidence.Confirmed, Verification.FormatValid)]
    [InlineData("Дата оформления: 06.04.2026", LocalEvidence.Conflict, Verification.Review)]
    [InlineData("Дата изготовления: 06.04.2026", LocalEvidence.NoConfirmation, Verification.FormatValid)]
    public async Task Local_date_comparison_checks_normalized_value_and_meaning(string text, LocalEvidence evidence, Verification verification)
    {
        using var source = new SourceFile();
        string reply = Simple.Replace("март 2026", "5 апреля 2026").Replace("\"2026-03\"", "\"2026-04-05\"");
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(reply))), dateEvidence: text);
        var date = result.Fields.Single(field => field.Field == Requisite.Date);
        Assert.Equal("05.04.2026", date.Value);
        Assert.Equal(evidence, date.LocalEvidence);
        Assert.Equal(verification, date.Verification);
        Assert.Equal(evidence != LocalEvidence.Confirmed, date.StructuredDate!.NeedsReview);
    }

    [Fact]
    public async Task Fenced_response_keeps_valid_siblings_when_a_field_cites_an_unsent_page()
    {
        using var source = new SourceFile();
        const string fenced = """
            ```json
            {"type":"passport","type_source":{"page":"1","quote":"Паспорт изделия","confidence":0.8},
             "number":{"page":1,"quote":"Паспорт № П-02","value":"П-02","meaning":"document"},
             "date":{"page":2,"quote":"Дата оформления: март 2026","value":"2026-03","meaning":"preparation"},
             "ambiguous":false}
            ```
            """;
        var mock = new Handler((_, _) => Task.FromResult(Reply(fenced)));
        var result = await Run(source, mock);
        Assert.False(result.Ambiguous);
        Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal(Verification.Invalid, result.Fields.Single(field => field.Field == Requisite.Date).Verification);
        Assert.Null(result.Fields.Single(field => field.Field == Requisite.Expiration).Value);
        Assert.Equal(new(CloudResponseStage.Structure, CloudResponseIssue.InvalidPage, "$.date.page"),
            Assert.Single(result.Cloud!.Problems!));
        Assert.Equal(1, mock.Calls);
    }

    [Theory]
    [InlineData("\"type\":\"product_passport\",", CloudResponseIssue.UnknownEnum)]
    [InlineData("", CloudResponseIssue.MissingKey)]
    [InlineData("\"type\":null,", CloudResponseIssue.WrongType)]
    public async Task Unrecognized_type_keeps_the_answer_for_review(string replacement, CloudResponseIssue code)
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple.Replace("\"type\":\"passport\",", replacement))));
        var result = await Run(source, mock);
        Assert.True(result.Ambiguous);
        Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).RawValue);
        Assert.Equal("03.2026", result.Fields.Single(field => field.Field == Requisite.Date).Value);
        Assert.Equal(Verification.Invalid, result.Fields.Single(field => field.Field == Requisite.Number).Verification);
        Assert.Equal(new(CloudResponseStage.Structure, code, "$.type"), Assert.Single(result.Cloud!.Problems!));
        Assert.Equal(1, mock.Calls);
    }

    [Theory]
    [InlineData(",\"meaning\":\"preparation\"", "", CloudResponseStage.Structure, CloudResponseIssue.MissingKey, "$.date.meaning")]
    [InlineData("\"preparation\"", "\"made_up\"", CloudResponseStage.Structure, CloudResponseIssue.UnknownEnum, "$.date.meaning")]
    [InlineData("\"preparation\"", "42", CloudResponseStage.Structure, CloudResponseIssue.WrongType, "$.date.meaning")]
    [InlineData("\"2026-03\"", "\"2026-15\"", CloudResponseStage.Evidence, CloudResponseIssue.InvalidFieldFormat, "$.date.value")]
    [InlineData("\"2026-03\"", "\"2026-04\"", CloudResponseStage.Evidence, CloudResponseIssue.EvidenceMismatch, "$.date.quote")]
    [InlineData("\"expiration\":null", "\"expiration\":{\"page\":9,\"quote\":\"Действует до 2026\",\"value\":\"2026\",\"meaning\":\"expiration\"}",
        CloudResponseStage.Structure, CloudResponseIssue.InvalidPage, "$.expiration.page")]
    public async Task Invalid_requisite_preserves_the_other_fields_and_records_its_path(string before, string after,
        CloudResponseStage stage, CloudResponseIssue code, string path)
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple.Replace(before, after))));
        var result = await Run(source, mock);
        Assert.False(result.Ambiguous);
        Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).Value);
        var rejected = result.Fields.Single(field => field.Field == (path.StartsWith("$.date") ? Requisite.Date : Requisite.Expiration));
        Assert.Equal(Verification.Invalid, rejected.Verification);
        Assert.Null(rejected.Value);
        Assert.NotNull(rejected.RawValue);
        Assert.Equal(new(stage, code, path), Assert.Single(result.Cloud!.Problems!));
    }

    [Fact]
    public async Task Insufficient_number_quote_retains_candidate_and_confirmed_date()
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple.Replace("Паспорт № П-02", "Паспорт"))));
        var result = await Run(source, mock);
        Assert.Equal("03.2026", result.Fields.Single(field => field.Field == Requisite.Date).Value);
        var number = result.Fields.Single(field => field.Field == Requisite.Number);
        Assert.Null(number.Value);
        Assert.Equal("П-02", Assert.Single(number.NumberCandidates!).Raw);
        Assert.Equal(new(CloudResponseStage.Evidence, CloudResponseIssue.EvidenceMismatch, "$.number.quote"),
            Assert.Single(result.Cloud!.Problems!));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("\"ambiguous\":\"false\"")]
    public async Task Missing_or_invalid_ambiguity_flag_requires_review(string flag)
    {
        using var source = new SourceFile();
        string json = flag == "{}" ? Simple.Replace(",\"ambiguous\":false", "") :
            Simple.Replace("\"ambiguous\":false", flag);
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(json))));
        Assert.True(result.Ambiguous);
        Assert.Equal("П-02", result.Fields.Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal(new(CloudResponseStage.Structure, flag == "{}" ? CloudResponseIssue.MissingKey : CloudResponseIssue.WrongType,
            "$.ambiguous"), Assert.Single(result.Cloud!.Problems!));
    }

    [Theory]
    [InlineData("{", CloudResponseIssue.InvalidJson, CloudResponseStage.Json)]
    [InlineData("{}", CloudResponseIssue.InvalidRequisites, CloudResponseStage.Structure)]
    [InlineData("[]", CloudResponseIssue.WrongType, CloudResponseStage.Structure)]
    [InlineData("Here is the result: {}", CloudResponseIssue.InvalidJson, CloudResponseStage.Json)]
    [InlineData("{\"type\":\"passport\",\"type\":\"declaration\"}", CloudResponseIssue.DuplicateKey, CloudResponseStage.Safety)]
    [InlineData("{\"type\":\"passport\",\"extra\":\"fixture-key\"}", CloudResponseIssue.SecretInResponse, CloudResponseStage.Safety)]
    public async Task Invalid_response_keeps_safe_diagnostics_and_blocks_automatic_resend(string content,
        CloudResponseIssue issue, CloudResponseStage stage)
    {
        using var source = new SourceFile();
        using var cache = new CacheFolder();
        var mock = new Handler((_, _) => Task.FromResult(Reply(content)));
        var store = cache.Open();
        AutomaticCloudAttempt? outcome = null;
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            Run(source, mock, attempts: store, observe: attempt => outcome = attempt));
        Assert.Equal(CloudFailure.InvalidResponse, error.Failure);
        var saved = Assert.IsType<AutomaticCloudAttempt>(store.ReadAutomaticAttempt(outcome!.RequestKey!));
        Assert.Equal(AutomaticCloudState.Failed, saved.State);
        Assert.Equal(issue, saved.Operation.ResponseIssue);
        Assert.Equal(new(stage, issue, "$"), Assert.Single(saved.Operation.Problems!));
        Assert.Equal("gen-fixture-01", saved.Operation.Response!.ResponseId);
        Assert.Equal(200, saved.Operation.Response.HttpStatus);
        Assert.Equal(64, saved.Operation.Response.ResponseSha256!.Length);
        Assert.Equal("stop", saved.Operation.Response.FinishReason);
        Assert.Equal(241, saved.Operation.Usage!.OutputTokens);
        Assert.Null(saved.Answer);
        var duplicate = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock, attempts: store));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, duplicate.Failure);
        Assert.Equal(1, mock.Calls);
    }

    [Theory]
    [InlineData(" ", "stop", CloudFailure.InvalidResponse, CloudResponseIssue.MissingContent, "$.choices[0].message.content")]
    [InlineData("{", "length", CloudFailure.Refused, CloudResponseIssue.Incomplete, "$.choices[0].finish_reason")]
    [InlineData(null, "stop", CloudFailure.InvalidResponse, CloudResponseIssue.MissingContent, "$.choices[0].message.content")]
    public async Task Envelope_diagnostics_distinguish_empty_from_truncated_output(string? content, string finish,
        CloudFailure failure, CloudResponseIssue code, string path)
    {
        using var source = new SourceFile();
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            Run(source, new Handler((_, _) => Task.FromResult(Reply(content, finish)))));
        Assert.Equal(failure, error.Failure);
        Assert.Equal(new(CloudResponseStage.Envelope, code, path), error.Problem);
        Assert.Equal(finish, error.Response!.FinishReason);
        Assert.Equal(241, error.Usage!.OutputTokens);
    }

    [Fact]
    public async Task OpenRouter_response_without_choice_retains_usage_and_response_id()
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { id = "gen-no-choice", choices = Array.Empty<object>(), usage = new { completion_tokens = 17 } })
        }));
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock));
        Assert.Equal(new(CloudResponseStage.Envelope, CloudResponseIssue.InvalidEnvelope, "$.choices[0]"), error.Problem);
        Assert.Equal("gen-no-choice", error.Response!.ResponseId);
        Assert.Equal(17, error.Usage!.OutputTokens);
    }

    [Fact]
    public async Task Oversized_response_is_rejected_before_capture()
    {
        using var source = new SourceFile();
        var capture = new Capture();
        var mock = new Handler((_, _) => Task.FromResult(Reply(new string('x', 520 * 1024))));
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock, capture: capture));
        Assert.Equal(new(CloudResponseStage.Safety, CloudResponseIssue.ResponseLimit, "$"), error.Problem);
        Assert.Equal(200, error.Response!.HttpStatus);
        Assert.Null(error.Response.ResponseSha256);
        Assert.Empty(capture.Items);
    }

    [Fact]
    public async Task Capture_gets_the_original_truncated_model_text_except_credential_echoes()
    {
        using var source = new SourceFile();
        var capture = new Capture();
        const string truncated = " ```json\n{";
        var mock = new Handler((_, _) => Task.FromResult(Reply(truncated, "length")));
        AutomaticCloudAttempt? finished = null;
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            Run(source, mock, observe: attempt => finished = attempt, capture: capture));
        Assert.True(error.Response!.DiagnosticSaved);
        Assert.Equal((finished!.Operation.Id, truncated), Assert.Single(capture.Items));
        var unsafeMock = new Handler((_, _) => Task.FromResult(Reply("""{"extra":"\u0066ixture-key""")));
        error = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, unsafeMock, capture: capture));
        Assert.Equal(CloudResponseIssue.SecretInResponse, error.ResponseIssue);
        Assert.Null(error.Response!.DiagnosticSaved);
        Assert.Single(capture.Items);
    }

    [Theory]
    [InlineData("2026", "Дата оформления 2026 г.", "2026", DocumentDatePrecision.Year)]
    [InlineData("2026-03", "Дата оформления 03.2026", "03.2026", DocumentDatePrecision.Month)]
    [InlineData("2026-03-17", "Дата оформления 17 марта 2026 г.", "17.03.2026", DocumentDatePrecision.Day)]
    [InlineData("2026-03-01", "Дата оформления 03.2026", null, null)]
    [InlineData("2026-03", "Дата оформления 17 марта 2026", null, null)]
    public async Task Dates_preserve_precision_in_visible_evidence(string value, string quote, string? expected,
        DocumentDatePrecision? precision)
    {
        using var source = new SourceFile();
        string json = Simple.Replace("Дата оформления: март 2026", quote, StringComparison.Ordinal)
            .Replace("2026-03", value, StringComparison.Ordinal);
        var result = await Run(source, new Handler((_, _) => Task.FromResult(Reply(json))), dateEvidence: quote);
        var date = result.Fields.Single(field => field.Field == Requisite.Date);
        Assert.Equal(expected, date.Value);
        Assert.Equal(precision, date.DatePrecision);
        Assert.False(result.Ambiguous);
        Assert.Equal(expected is null ? Verification.Invalid : Verification.FormatValid, date.Verification);
    }

    [Fact]
    public async Task Serial_number_is_rejected_even_when_labeled_document_by_model()
    {
        using var source = new SourceFile();
        var result = await Run(source, new Handler((_, _) =>
            Task.FromResult(Reply(Simple.Replace("Паспорт № П-02", "Зав. № П-02", StringComparison.Ordinal)))));
        Assert.False(result.Ambiguous);
        Assert.Equal(Verification.Invalid, result.Fields.Single(field => field.Field == Requisite.Number).Verification);
        Assert.Null(result.Fields.Single(field => field.Field == Requisite.Number).Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CloudFailure.Unauthorized, AutomaticCloudState.Failed)]
    [InlineData(HttpStatusCode.Forbidden, CloudFailure.Unauthorized, AutomaticCloudState.Failed)]
    [InlineData(HttpStatusCode.TooManyRequests, CloudFailure.RateLimit, AutomaticCloudState.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, CloudFailure.Transport, AutomaticCloudState.Uncertain)]
    public async Task Api_error_does_not_resend(HttpStatusCode status, CloudFailure failure, AutomaticCloudState state)
    {
        using var source = new SourceFile();
        using var cache = new CacheFolder();
        var mock = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(status)
            { Content = new StringContent("Ответ сервера") }));
        AutomaticCloudAttempt? attempt = null;
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            Run(source, mock, attempts: cache.Open(), observe: saved => attempt = saved));
        Assert.Equal(failure, error.Failure);
        Assert.Equal((int)status, error.Response?.HttpStatus);
        Assert.Equal(state, attempt?.State);
        var replay = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock, attempts: cache.Open()));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, replay.Failure);
        Assert.Equal(1, mock.Calls);
    }

    [Fact]
    public async Task Cancellation_interrupts_in_flight_request_without_a_second_call()
    {
        using var source = new SourceFile();
        using var cancel = new CancellationTokenSource();
        var mock = new Handler(async (_, token) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return Reply(Simple);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(source, mock, token: cancel.Token));
        Assert.Equal(1, mock.Calls);
    }

    [Fact]
    public async Task Consent_is_rechecked_after_rendering()
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple)));
        int checks = 0;
        await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock, consent: () => ++checks == 1));
        Assert.Equal(2, checks);
        Assert.Equal(0, mock.Calls);
    }

    [Fact]
    public async Task Unknown_local_type_does_not_block_the_request()
    {
        using var source = new SourceFile();
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple)));
        var result = await Run(source, mock, unknown: true);
        Assert.Equal(1, mock.Calls);
        Assert.Equal(RecognizedKind.Passport, result.Kind);
    }

    [Fact]
    public async Task Mixed_pages_use_direct_vision_for_the_same_physical_pages()
    {
        using var source = new SourceFile();
        var mock = new Handler(async (request, token) =>
        {
            var json = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            var parts = json.GetProperty("messages")[1].GetProperty("content");
            Assert.Equal(4, parts.GetArrayLength());
            Assert.DoesNotContain("OCR", parts[0].GetProperty("text").GetString());
            Assert.DoesNotContain("OCR", parts[2].GetProperty("text").GetString());
            Assert.Contains("2", parts[2].GetProperty("text").GetString());
            return Reply(Simple);
        });
        var result = await Run(source, mock, mixed: true);
        Assert.Equal(RecognitionMode.AutomaticDirectVision, result.Options.Mode);
        Assert.Equal(CloudRecognitionMode.DirectVision, result.Cloud!.Mode);
        Assert.Equal(2, result.Cloud.PageCount);
        Assert.Equal(1, mock.Calls);
    }

    [Fact]
    public async Task Concurrent_requests_and_later_reuse_send_one_post()
    {
        using var source = new SourceFile();
        using var cache = new CacheFolder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mock = new Handler(async (_, token) =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
            return Reply(Simple);
        });
        var first = Run(source, mock, attempts: cache.Open());
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var duplicate = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, mock, attempts: cache.Open()));
            Assert.Equal(CloudFailure.AutomaticAttemptExists, duplicate.Failure);
        }
        finally { release.TrySetResult(); }
        var result = await first;
        var cached = await Run(source, mock, attempts: cache.Open());
        Assert.Equal(result.Id, cached.Id);
        Assert.Equal(result.Fields.Single(field => field.Field == Requisite.Date), cached.Fields.Single(field => field.Field == Requisite.Date));
        Assert.Equal(1, mock.Calls);
    }

    [Fact]
    public async Task Same_pdf_across_objects_and_materials_reuses_attempt_but_creates_target_results()
    {
        using var source = new SourceFile();
        using var duplicate = new SourceFile();
        using var cache = new CacheFolder();
        var fixture = new FixturePages(false, false, false);
        var mock = new Handler((_, _) => Task.FromResult(Reply(Simple)));
        using var http = new CloudVisionHttp(new Keys(), mock);
        var selector = new DocumentPageSelector(fixture, fixture, fixture);
        var recognition = new AutomaticMaterialRecognition(selector,
            new CloudRecognition(fixture, fixture, fixture, [new OpenRouterVisionProvider(http)]));
        var firstPlan = await recognition.PrepareAsync(source.Path, default);
        var otherPlan = await recognition.PrepareAsync(duplicate.Path, default);
        var firstObject = Guid.NewGuid();
        var secondObject = Guid.NewGuid();
        var firstTarget = Target(firstPlan, firstObject);
        var job = Guid.NewGuid();
        var first = await Read(firstPlan, firstTarget, job, cachedOnly: false);
        var sameJob = await Read(firstPlan, firstTarget, job, cachedOnly: true);
        var newJob = await Read(firstPlan, firstTarget, Guid.NewGuid(), cachedOnly: true);
        var secondMaterial = await Read(firstPlan, Target(firstPlan, firstObject), null, cachedOnly: true);
        var secondObjectResult = await Read(otherPlan, Target(otherPlan, secondObject), null, cachedOnly: true);

        Assert.Equal(1, mock.Calls);
        Assert.Equal(first.RequestKey, secondMaterial.RequestKey);
        Assert.Equal(first.RequestKey, secondObjectResult.RequestKey);
        Assert.Equal(first.Cloud!.OperationId, secondObjectResult.Cloud!.OperationId);
        Assert.Equal(first.Cloud.Id, secondObjectResult.Cloud.Id);
        Assert.Equal(first.Id, sameJob.Id);
        Assert.Equal(job, sameJob.JobId);
        Assert.Equal(4, new[] { first.Id, newJob.Id, secondMaterial.Id, secondObjectResult.Id }.Distinct().Count());
        Assert.All(new[] { first, secondMaterial, secondObjectResult }, result => Assert.NotEqual(result.Cloud!.Id, result.Id));
        Assert.False(first.MatchesTarget(firstTarget with { ObjectId = secondObject }));
        Assert.False(first.MatchesTarget(firstTarget with { MaterialId = Guid.NewGuid() }));
        Assert.False(first.MatchesTarget(firstTarget with { Version = Guid.NewGuid() }));
        Assert.True((first with { ObjectId = null }).MatchesTarget(firstTarget));

        static DocSet.Application.Library.AttachedMaterialDocument Target(DocumentPageSelection plan, Guid objectId)
        {
            var document = new DocSet.Domain.Library.MaterialDocument { Id = Guid.NewGuid(), FileHash = plan.Source.Sha256 };
            return new(document, document.Snapshot(), Guid.NewGuid(), Path.Combine(Path.GetTempPath(), objectId.ToString("N")),
                plan.Source.Path, Guid.NewGuid(), false, objectId);
        }

        async Task<DocSet.Application.Library.AutomaticRecognitionEntry> Read(DocumentPageSelection plan,
            DocSet.Application.Library.AttachedMaterialDocument target, Guid? jobId, bool cachedOnly)
        {
            var result = await recognition.ReadPreparedAsync(target, plan, Profile, () => true, default, null, cache.Open(),
                retry: false, record: _ => { }, jobId: jobId, cachedOnly: cachedOnly);
            Assert.Equal(target.Document.Id, result.DocumentId);
            Assert.Equal(target.MaterialId, result.MaterialId);
            Assert.Equal(target.Version, result.VersionId);
            Assert.Equal(target.ObjectId, result.ObjectId);
            return result;
        }
    }

    [Fact]
    public async Task Cancellation_after_http_blocks_automatic_retry_across_store_instances()
    {
        using var source = new SourceFile();
        using var cache = new CacheFolder();
        using var cancel = new CancellationTokenSource();
        var mock = new Handler(async (_, token) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return Reply(Simple);
        });
        AutomaticCloudAttempt? outcome = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(source, mock, token: cancel.Token, attempts: cache.Open(),
            observe: attempt => outcome = attempt));
        Assert.Equal(AutomaticCloudState.Uncertain, outcome!.State);
        var accepted = new Handler((_, _) => Task.FromResult(Reply(Simple)));
        var rejected = await Assert.ThrowsAsync<CloudRequestException>(() => Run(source, accepted, attempts: cache.Open()));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, rejected.Failure);
        Assert.Equal(0, accepted.Calls);
        var retried = await Run(source, accepted, attempts: cache.Open(), retry: true);
        Assert.NotEqual(outcome.Operation.Id, retried.Id);
        Assert.Equal(1, accepted.Calls);
        Assert.Equal(1, mock.Calls);
    }

    [Fact]
    public void JsonRecognitionStore_safe_retry_allows_ConsentRevoked_only_when_proven_not_dispatched()
    {
        using var cache = new CacheFolder();
        var store = cache.Open();
        string key = new string('B', 64);

        var opBeforePost = new CloudOperation(Guid.NewGuid(), DateTimeOffset.UtcNow, CloudProviderKind.OpenRouter,
            Profile.Model, CloudRecognitionMode.DirectVision, "v1", 1, null, CloudFailure.ConsentRevoked, Dispatched: false);
        using (var lease = store.Reserve(key, opBeforePost, retry: false))
        {
            Assert.True(lease.OwnsReservation);
            lease.Complete(new(opBeforePost, AutomaticCloudState.Failed, RequestKey: key));
        }
        using (var safe = store.Reserve(key, opBeforePost with { Id = Guid.NewGuid() }, retry: false))
        {
            Assert.True(safe.OwnsReservation);
            safe.Complete(new(safe.Attempt.Operation with { Failure = CloudFailure.ConsentRevoked, Dispatched = true },
                AutomaticCloudState.Failed, RequestKey: key));
        }

        // После доказанного начала POST (Dispatched == true) или неизвестного факта отправки (Dispatched == null) автоповтор запрещён
        using (var blockedDispatched = store.Reserve(key, opBeforePost with { Id = Guid.NewGuid() }, retry: false))
            Assert.False(blockedDispatched.OwnsReservation);

        string legacyKey = new string('C', 64);
        var legacyOp = opBeforePost with { Id = Guid.NewGuid(), Dispatched = null };
        using (var legacyLease = store.Reserve(legacyKey, legacyOp, retry: false))
        {
            Assert.True(legacyLease.OwnsReservation);
            legacyLease.Complete(new(legacyOp, AutomaticCloudState.Failed, RequestKey: legacyKey));
        }
        using (var blockedLegacy = store.Reserve(legacyKey, legacyOp with { Id = Guid.NewGuid() }, retry: false))
            Assert.False(blockedLegacy.OwnsReservation);
    }

    private static async Task<RecognitionResult> Run(SourceFile source, Handler mock, bool unreadable = false,
        CancellationToken token = default, Func<bool>? consent = null, bool unknown = false, bool mixed = false,
        IAutomaticAttemptStore? attempts = null, bool retry = false, Action<AutomaticCloudAttempt>? observe = null,
        IAutomaticResponseCapture? capture = null, string? dateEvidence = null, bool ocrError = false)
    {
        var file = new FixturePages(unreadable, unknown, mixed, dateEvidence, ocrError);
        using var http = new CloudVisionHttp(new Keys(), mock, capture: capture);
        var cloud = new CloudRecognition(file, file, file, [new OpenRouterVisionProvider(http)]);
        var plan = await new DocumentPageSelector(file, file, file).PrepareAsync(source.Path, token);
        return await cloud.ReadAutomaticAsync(plan, Profile, consent ?? (() => true), token, attempts: attempts, retry: retry, observe: observe);
    }

    private static HttpResponseMessage Reply(string? content, string finish = "stop") => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new
        {
            id = "gen-fixture-01", provider = "Google",
            choices = new[] { new { finish_reason = finish, message = new { content } } },
            usage = new { prompt_tokens = 3373, completion_tokens = 241, total_tokens = 3614, cost = 0.00120475m,
                completion_tokens_details = new { reasoning_tokens = 11 } }
        })
    };

    private sealed class Keys : ICloudKeys { public string Read(CloudProfile profile) => "fixture-key"; }

    private sealed class Capture : IAutomaticResponseCapture
    {
        public List<(Guid Id, string Text)> Items { get; } = [];
        public bool SaveIfEnabled(Guid attemptId, string content)
        {
            Items.Add((attemptId, content));
            return true;
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return handler(request, cancellationToken);
        }
    }

    private sealed class SourceFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"docset-auto-{Guid.NewGuid():N}.pdf");
        public SourceFile() => File.WriteAllText(Path, "fixture");
        public void Dispose() => File.Delete(Path);
    }

    private sealed class CacheFolder : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "docset-auto-cache-" + Guid.NewGuid().ToString("N"));
        public JsonRecognitionStore Open() => new(_path);
        public void Dispose() { if (Directory.Exists(_path)) Directory.Delete(_path, recursive: true); }
    }

    private sealed class FixturePages(bool unreadable, bool unknown, bool mixed, string? dateEvidence = null, bool ocrError = false) :
        IPdfTextExtractor, IImageOcr, IPageImages, IPageImageDocument
    {
        public int Count => mixed ? 2 : 1;
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) =>
            [new(1, RecognitionProvider.LocalPdfText, unreadable ? [] : unknown ? [new("Произвольный заголовок")] :
                [new("Паспорт изделия"), new("Паспорт № П-02"), new("Номер паспорта: П-02"), .. GivenDates()],
                Unreadable: unreadable)];
        private TextBlock[] GivenDates() => mixed ? [] : dateEvidence is not null ? [new(dateEvidence)] :
            [new("Дата оформления: март 2026")];
        public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IPageImageDocument>(this);
        public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) =>
            Task.FromResult(new PageImage([1, 2, 3], 70, 70));
        public ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken) =>
            ocrError ? throw new IOException("Fixture OCR failure") :
                ValueTask.FromResult(new RecognizedPage(page, RecognitionProvider.LocalOcr, [], Unreadable: true));
        public void Dispose() { }
    }
}
