using System.Diagnostics;
using System.Globalization;
using System.Text;
using DocSet.Application.AI;

namespace DocSet.Application.Recognition;

public enum AiTestStatus { Pending, Succeeded, Failed, Cancelled }

public sealed record AiTestRun(Guid Id, DateTimeOffset At, CloudProviderKind Provider, string Model, string? ReturnedModel,
    string? Route, CloudRecognitionMode Mode, CloudOutputFormat Output, AiTestStatus Status, long? ElapsedMilliseconds = null,
    IReadOnlyDictionary<Requisite, string?>? Fields = null, string? RawNumber = null, string? NormalizedNumber = null,
    string? Error = null, IReadOnlyList<string>? Warnings = null, CloudFailure? Failure = null, CloudUsage? Usage = null, bool DetailsRemoved = false);

public sealed record AiTestCase(Guid Id, DateTimeOffset At, string DocumentName, string Sha256, int DocumentPageCount,
    IReadOnlyList<int> Pages, string PromptVersion, IReadOnlyDictionary<Requisite, string> Reference, IReadOnlyList<AiTestRun> Runs)
{
    public static AiTestCase Create(CloudPagePlan plan, IEnumerable<int> pages) => new(Guid.NewGuid(), DateTimeOffset.UtcNow,
        plan.Source.OriginalName, plan.Source.Sha256, plan.PageCount, SelectPages(plan, pages), CloudRequisiteSchema.TestingPromptVersion,
        new Dictionary<Requisite, string>(), []);

    public bool Matches(CloudPagePlan plan, IEnumerable<int> pages) => Sha256 == plan.Source.Sha256 &&
        DocumentPageCount == plan.PageCount && PromptVersion == CloudRequisiteSchema.TestingPromptVersion &&
        Pages.SequenceEqual(pages.Distinct().Order());

    public static IReadOnlyList<int> SelectPages(CloudPagePlan plan, IEnumerable<int> pages)
    {
        var selected = pages.Distinct().Order().ToArray();
        if (selected.Length is 0 or > CloudProfile.PageLimit || selected.Any(page => page < 1 || page > plan.PageCount))
            throw new ArgumentException($"Выберите от 1 до {CloudProfile.PageLimit} страниц документа.", nameof(pages));
        return Array.AsReadOnly(selected);
    }
}

public interface IAiTestRunStore
{
    void SaveRun(AiTestCase test, AiTestRun run);
}

public sealed record AiTestTransfer(AiTestCase Test, CloudProfile Profile, CloudRecognitionMode Mode, OpenRouterRoute? Route);

public sealed class AiTestRunner(CloudRecognition recognition, IAiTestRunStore store)
{
    public async Task<AiTestRun> RunAsync(
        AiTestCase test,
        CloudPagePlan plan,
        AiAccessSnapshot snapshot,
        IAiAccess access,
        CancellationToken token,
        string? modelOverride = null,
        OpenRouterRoute? route = null,
        CloudOutputFormat? outputOverride = null,
        CloudRepeatApproval? repeatApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(access);
        if (!test.Matches(plan, test.Pages))
            throw new InvalidDataException("Оригинал, страницы или версия промпта отличаются. Начните новую серию.");
        if (!snapshot.Allows(AiPurpose.ModelComparison) || !access.IsCurrent(snapshot, AiPurpose.ModelComparison))
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        if (modelOverride is not null &&
            (string.IsNullOrWhiteSpace(modelOverride) || modelOverride.Length > 160 ||
             modelOverride.Contains("://", StringComparison.Ordinal) ||
             modelOverride.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))))
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);

        var profile = CloudRecognition.ToCloudProfile(snapshot, modelOverride, outputOverride);
        if (profile.Provider == CloudProviderKind.OpenRouter && route is null)
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        if (test.Pages.Count > profile.MaxPages)
            throw new InvalidOperationException($"Профиль допускает до {profile.MaxPages} страниц. Выберите другой профиль или измените состав серии.");

        var approval = plan.ApproveTest(profile, test.Pages, route, financialApproval: null,
            confirmAdditionalCharge: confirmAdditionalCharge, repeatApproval: repeatApproval,
            policyRevision: snapshot.PolicyRevision, hasConsent: () => access.IsCurrent(snapshot, AiPurpose.ModelComparison));
        token.ThrowIfCancellationRequested();
        return await ExecuteRunAsync(test, plan, profile, route, approval, token).ConfigureAwait(false);
    }

    public async Task<AiTestRun?> RunAsync(AiTestCase test, CloudPagePlan plan, CloudProfile profile,
        OpenRouterRoute? route, Func<AiTestTransfer, Task<bool>> confirmTransfer, CancellationToken token,
        CloudFinancialApproval? financialApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null)
    {
        if (!test.Matches(plan, test.Pages))
            throw new InvalidDataException("Оригинал, страницы или версия промпта отличаются. Начните новую серию.");
        if (!profile.Enabled || profile.Provider == CloudProviderKind.OpenRouter && route is null)
            throw new CloudRequestException(CloudFailure.Configuration);
        if (test.Pages.Count > profile.MaxPages)
            throw new InvalidOperationException($"Профиль допускает до {profile.MaxPages} страниц. Выберите другой профиль или измените состав серии.");
        var approval = plan.ApproveTest(profile, test.Pages, route, financialApproval, confirmAdditionalCharge);
        if (!await confirmTransfer(new(test, profile, plan.Mode, route)).ConfigureAwait(false)) return null;
        token.ThrowIfCancellationRequested();
        return await ExecuteRunAsync(test, plan, profile, route, approval, token).ConfigureAwait(false);
    }

    private async Task<AiTestRun> ExecuteRunAsync(AiTestCase test, CloudPagePlan plan, CloudProfile profile,
        OpenRouterRoute? route, CloudApproval approval, CancellationToken token)
    {
        var run = new AiTestRun(Guid.NewGuid(), DateTimeOffset.UtcNow, profile.Provider, profile.Model, null, route?.Tag,
            plan.Mode, profile.Output, AiTestStatus.Pending);
        store.SaveRun(test, run);
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await recognition.ReadAsync(approval, token).ConfigureAwait(false);
            var number = result.Fields.Single(field => field.Field == Requisite.Number).NumberCandidates?.FirstOrDefault();
            run = run with
            {
                Status = AiTestStatus.Succeeded, ReturnedModel = result.Cloud?.Model,
                Fields = result.Fields.Where(field => field.Field != Requisite.Standards)
                    .ToDictionary(field => field.Field, field => field.Value),
                RawNumber = number?.Raw, NormalizedNumber = number?.Normalized, Warnings = result.Warnings, Usage = result.Cloud?.Usage
            };
        }
        catch (CloudRequestException error) { run = run with { Status = AiTestStatus.Failed, Error = error.Message, Failure = error.Failure, Usage = error.Usage }; }
        catch (OperationCanceledException)
        { run = run with { Status = AiTestStatus.Cancelled, Failure = CloudFailure.Cancelled,
            Error = "Операция отменена. Перед повтором проверьте историю провайдера." }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { run = run with { Status = AiTestStatus.Failed, Error = "Не удалось прочитать оригинал, подготовить страницы или открыть настройки AI." }; }
        run = run with { ElapsedMilliseconds = clock.ElapsedMilliseconds };
        store.SaveRun(test, run);
        return run;
    }
}

public sealed record AiTestCell(string Text, bool Different, string? Detail = null);
public sealed record AiTestRow(string Label, Requisite? Field, string? Reference, IReadOnlyList<AiTestCell> Cells);

public static class AiTestComparison
{
    private static readonly (Requisite Field, string Label)[] Fields =
    [
        (Requisite.Type, "Тип документа"), (Requisite.Number, "Номер документа"), (Requisite.Date, "Дата регистрации"),
        (Requisite.Expiration, "Срок действия"), (Requisite.Manufacturer, "Изготовитель"), (Requisite.Product, "Продукция"),
        (Requisite.Model, "Модели оборудования"), (Requisite.PageCount, "Количество страниц")
    ];

    public static IReadOnlyList<AiTestRow> Rows(AiTestCase test)
    {
        var rows = Fields.Select(item => FieldRow(test, item.Field, item.Label)).ToList();
        rows.Add(Metric(test, "Время выполнения", run => run.ElapsedMilliseconds is { } elapsed
            ? TimeSpan.FromMilliseconds(elapsed).ToString(@"m\:ss\.fff", CultureInfo.InvariantCulture) : "—"));
        rows.Add(Metric(test, "Статус запроса", run => StatusLabel(run) + (run.Error is { } error ? "\n" + error : "")));
        return rows;
    }

    public static string StatusLabel(AiTestRun run) => run.Status switch
    {
        AiTestStatus.Succeeded => "Выполнен",
        AiTestStatus.Failed => "Ошибка",
        AiTestStatus.Cancelled => "Отменён",
        _ => "Итог не записан"
    };

    private static AiTestRow Metric(AiTestCase test, string label, Func<AiTestRun, string> value)
    {
        bool differs = test.Runs.Select(value).Distinct(StringComparer.Ordinal).Skip(1).Any();
        return new(label, null, null, test.Runs.Select(run => new AiTestCell(value(run), differs,
            run.Status == AiTestStatus.Pending ? "Перед повтором проверьте историю провайдера." :
                run.Warnings is { Count: > 0 } warnings ? string.Join("\n", warnings) : null)).ToArray());
    }

    private static AiTestRow FieldRow(AiTestCase test, Requisite field, string label)
    {
        bool number = field == Requisite.Number;
        string? Value(AiTestRun run) => number ? run.RawNumber : run.Fields?.GetValueOrDefault(field);
        string? expected = test.Reference.GetValueOrDefault(field);
        var compared = test.Runs.Where(run => run.Status == AiTestStatus.Succeeded).Select(Value)
            .Distinct(StringComparer.Ordinal).ToArray();
        return new(label, field, expected, test.Runs.Select(run =>
        {
            if (run.Status != AiTestStatus.Succeeded) return new AiTestCell("—", false);
            string? value = Value(run);
            bool differs = expected is not null ? !StringComparer.Ordinal.Equals(expected, value) : compared.Length > 1;
            if (!number) return new(value ?? "—", differs);
            string? baseline = expected ?? compared.FirstOrDefault(other => !StringComparer.Ordinal.Equals(other, value));
            string text = value ?? "—";
            if (run.NormalizedNumber is { } normalized) text += "\nНормализовано: " + normalized;
            string? detail = differs ? DescribeNumberDifference(baseline, value) : null;
            return new(text, differs, detail);
        }).ToArray());
    }

    public static string DescribeNumberDifference(string? baseline, string? actual)
    {
        var expected = (baseline ?? "").EnumerateRunes().ToArray();
        var observed = (actual ?? "").EnumerateRunes().ToArray();
        return string.Join("\n", Enumerable.Range(0, Math.Max(expected.Length, observed.Length))
            .Where(index => index >= expected.Length || index >= observed.Length || expected[index] != observed[index])
            .Select(index => $"Позиция {index + 1}: {Character(expected, index)} → {Character(observed, index)}"));
    }

    private static string Character(Rune[] value, int index) => index >= value.Length ? "нет символа" :
        $"«{value[index]}» (U+{value[index].Value:X4})";
}
