using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Documents.Pdf;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.Recognition;

internal static class CloudRecognitionBenchmark
{
    private sealed record Manifest(string Directory, IReadOnlyList<BenchmarkCase> Documents);
    private sealed record BenchmarkCase(string File, RecognizedKind Kind, int[] Pages, Dictionary<Requisite, string?> Expected);
    private static readonly Requisite[] Card =
        [Requisite.Type, Requisite.Number, Requisite.Date, Requisite.Expiration, Requisite.Manufacturer, Requisite.Product, Requisite.Model];
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static Task<int> RunAsync(string[] args, CloudProfileStore? profileStore = null,
        Func<CloudProfileStore, CloudVisionHttp>? createTransport = null)
    {
        Func<CloudProfileStore, AiAccessSnapshot, CloudVisionHttp>? adapted =
            createTransport is null ? null : (keys, _) => createTransport(keys);
        return RunAsync(args, profileStore, adapted);
    }

    internal static async Task<int> RunAsync(string[] args, CloudProfileStore? profileStore,
        Func<CloudProfileStore, AiAccessSnapshot, CloudVisionHttp>? createTransport)
    {
        bool includeDetails = args.LastOrDefault() == "--include-document-details";
        if (includeDetails) args = args[..^1];
        if (args.Length < 4) return 2;
        string mode = args[3];
        if (mode == "local" ? args.Length != 4 :
            mode is not ("direct" or "hybrid") || args.Length != 10 || args[4] != "--allow-cloud" || args[7] != "--max-reserve") return 2;
        try
        {
            CloudProfile? profile = null;
            AiAccessSnapshot? accessSnapshot = null;
            var keys = profileStore ?? new CloudProfileStore();
            if (mode != "local")
            {
                var state = keys.ReadState();
                accessSnapshot = state.Snapshot;
                var snapshot = state.Snapshot;
                var settings = state.Settings;
                profile = (settings.Profiles ?? []).SingleOrDefault(item => item.Enabled && item.Name == args[5]);
                if (!snapshot.Allows(AiPurpose.MaterialRecognition) || profile is null || snapshot.ProfileId != profile.Id ||
                    CloudEndpoints.Validate(profile).AbsoluteUri.TrimEnd('/') != args[6])
                    return 2;
                keys.EnsureModelHasNoSecret(profile);
            }
            string manifestPath = Path.GetFullPath(args[1]);
            var manifest = JsonSerializer.Deserialize<Manifest>(await File.ReadAllTextAsync(manifestPath), Json)
                ?? throw new InvalidDataException("Нет манифеста benchmark.");
            if (manifest.Documents.Count is < 1 or > RecognitionLimits.MaxFiles) return 2;
            string folder = Path.GetFullPath(manifest.Directory, Path.GetDirectoryName(manifestPath)!);
            var cases = manifest.Documents.Select(item =>
            {
                if (item.File != Path.GetFileName(item.File) || item.File.Length == 0 ||
                    !Card.All(item.Expected.ContainsKey) || item.Pages.Length == 0 ||
                    item.Pages.Any(page => page < 1) || item.Pages.Distinct().Count() != item.Pages.Length ||
                    profile is not null && item.Pages.Length > profile.MaxPages)
                    throw new InvalidDataException("Проверьте имена файлов, страницы и эталоны карточек.");
                string path = Path.Combine(folder, item.File);
                if (!File.Exists(path)) throw new FileNotFoundException("Не найден файл benchmark.");
                return (Item: item, Path: path);
            }).ToArray();

            Guid? batchId = profile is null ? null : Guid.NewGuid();
            var approvals = new Dictionary<int, CloudFinancialApproval>();
            decimal? batchMaximum = null;
            if (profile is not null)
            {
                if (!decimal.TryParse(args[8], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var maximum) ||
                    maximum < 0) return 2;
                foreach (int pages in cases.Select(item => item.Item.Pages.Length).Distinct())
                {
                    var quote = keys.Budget.Quote(profile, pages, automatic: true, mode: CloudProcessingMode.Strict, batch: true);
                    if (quote?.CanDispatch != true || quote.Approval is not { } approval || approval.Currency != args[9]) return 2;
                    approvals.Add(pages, approval);
                }
                if (cases.Sum(item => approvals[item.Item.Pages.Length].Maximum) > maximum) return 2;
                batchMaximum = maximum;
            }

            string output = Path.GetFullPath(args[2]);
            await using var report = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var json = new Utf8JsonWriter(report, new() { Indented = true });
            var images = new WindowsPageImages();
            var pdf = new LocalPdfText();
            var ocr = new TesseractImageOcr();
            var rules = new RequisiteRules();
            var local = new RecognitionPipeline(pdf, images, ocr, rules, rules, rules, []);
            using var http = accessSnapshot is null ? null :
                createTransport?.Invoke(keys, accessSnapshot) ?? keys.CreateStrictTransport(accessSnapshot);
            var cloud = new CloudRecognition(pdf, images, ocr, http is null ? [] : CloudProfilesDialog.Providers(http),
                new JsonRecognitionStore(output + ".usage"));
            int failures = 0;
            json.WriteStartObject();
            json.WriteString("mode", mode);
            json.WriteString("model", profile?.Model);
            json.WriteString("promptVersion", profile is not null ? CloudRequisiteSchema.PromptVersion : null);
            json.WriteStartArray("documents");
            foreach (var (item, path) in cases)
            {
                var timer = Stopwatch.StartNew();
                if (accessSnapshot is { } original && !keys.Access.IsCurrent(original, AiPurpose.MaterialRecognition))
                {
                    failures++;
                    JsonSerializer.Serialize(json, new { ElapsedMs = timer.ElapsedMilliseconds,
                        Error = CloudFailure.ConsentRevoked.ToString() }, Json);
                    json.Flush();
                    break;
                }
                try
                {
                    RecognitionResult result;
                    if (profile is null) result = await local.ReadAsync(Guid.NewGuid(), path, new(), default);
                    else
                    {
                        var plan = await cloud.PrepareAsync(path, mode == "direct" ? CloudRecognitionMode.DirectVision :
                            CloudRecognitionMode.TextAndVision, default);
                        result = await cloud.ReadAsync(plan.Approve(profile, item.Kind, item.Pages,
                            financialApproval: approvals[item.Pages.Length], budgetGroupId: batchId, authorizedBatchMaximum: batchMaximum,
                            policyRevision: accessSnapshot!.PolicyRevision,
                            hasConsent: () => keys.Access.IsCurrent(accessSnapshot!, AiPurpose.MaterialRecognition)), default);
                    }
                    var actual = result.Fields.ToDictionary(field => field.Field, field => field.Value);
                    actual[Requisite.Type] = RequisiteRules.Label(result.Kind);
                    var fields = Card.ToDictionary(field => field, field => new
                    {
                        Expected = item.Expected[field], Actual = actual.GetValueOrDefault(field),
                        Match = string.Equals(item.Expected[field]?.Trim(), actual.GetValueOrDefault(field)?.Trim(), StringComparison.Ordinal)
                    });
                    if (result.Errors.Count > 0) failures++;
                    var summary = new
                    {
                        result.Id, ElapsedMs = timer.ElapsedMilliseconds, result.Pages.Count, result.Cloud,
                        TransmittedPages = profile is null ? null : item.Pages,
                        FullCard = result.Errors.Count == 0 && fields.Values.All(field => field.Match)
                    };
                    if (includeDetails)
                        AiTestingStore.WriteSafeReport(json, new { Summary = summary, item.File, result.Source.Sha256, Fields = fields, result.Errors },
                            keys.ReadKnownSecrets());
                    else JsonSerializer.Serialize(json, summary, Json);
                }
                catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
                {
                    failures++;
                    bool consentRevoked = error is CloudRequestException { Failure: CloudFailure.ConsentRevoked };
                    JsonSerializer.Serialize(json, new { ElapsedMs = timer.ElapsedMilliseconds,
                        Error = error is CloudRequestException cloudError ? cloudError.Failure.ToString() : error.GetType().Name }, Json);
                    if (consentRevoked)
                    {
                        json.Flush();
                        break;
                    }
                }
                json.Flush();
            }
            json.WriteEndArray();
            json.WriteNumber("errors", failures);
            json.WriteEndObject();
            return failures == 0 ? 0 : 1;
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { return 2; }
    }
}
