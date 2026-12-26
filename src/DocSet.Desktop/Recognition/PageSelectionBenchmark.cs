using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DocSet.Application.Recognition;
using DocSet.Documents.Pdf;

namespace DocSet.Desktop.Recognition;

internal static class PageSelectionBenchmark
{
    private sealed record Reference(string File, RecognizedKind Kind, ReferenceDocument[] Documents);
    private sealed record ReferenceDocument(int First, int Last, ReferenceField[] Fields);
    private sealed record ReferenceField(Requisite Field, string? Expected, int[] Pages, string? Meaning = null);
    private sealed record EvidenceFile(CachedDocument[] Documents);
    private sealed record CachedDocument(string Name, string Sha256, RecognizedPage[] Evidence);
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length is not (3 or 4 or 6) || args.Length == 6 && args[4] != "--ocr-evidence") return 2;
        try
        {
            var references = args.Length >= 4
                ? JsonSerializer.Deserialize<Reference[]>(await File.ReadAllTextAsync(args[3]), Json)!
                    .ToDictionary(item => item.File, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, Reference>(StringComparer.OrdinalIgnoreCase);
            var evidence = args.Length == 6
                ? JsonSerializer.Deserialize<EvidenceFile>(await File.ReadAllTextAsync(args[5]), Json)?.Documents
                    .ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase) : null;
            var paths = Directory.EnumerateFiles(args[1], "*.pdf").Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length is < 1 or > RecognitionLimits.MaxFiles ||
                args.Length >= 4 && (references.Count != paths.Length || paths.Any(path => !references.ContainsKey(Path.GetFileName(path)))))
                return 2;
            var selector = new DocumentPageSelector(new LocalPdfText(), new WindowsPageImages(), new TesseractImageOcr());
            await using var stream = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new Utf8JsonWriter(stream, new() { Indented = true });
            writer.WriteStartArray();
            int errors = 0;
            foreach (var path in paths)
            {
                try
                {
                    var plan = evidence is null ? await selector.PrepareAsync(path, default) :
                        await ReadCachedAsync(path, evidence);
                    var reference = references.GetValueOrDefault(plan.Source.OriginalName);
                    var automaticGroup = plan.Groups.Count == 1 ? plan.Groups[0] : null;
                    var scope = AutomaticMaterialRecognition.HasSingleCardScope(plan, automaticGroup);
                    var local = AutomaticMaterialRecognition.LocalCandidates(plan, automaticGroup);
                    var autoFields = local.Where(field => scope && field.Verification == Verification.FormatValid &&
                        field.Field != Requisite.PageCount && field.State == ValueState.Found).Select(field => field.Field).ToArray();
                    var groupEligibility = plan.Groups.Select(group => new
                    {
                        group.FirstPage, group.LastPage, Restriction = plan.CloudRestriction(group, maxPages: 4)
                    }).ToArray();
                    if (reference is not null && (reference.Documents.Length == 0 || reference.Documents.Any(document =>
                        document.First < 1 || document.Last < document.First || document.Last > plan.Pages.Count ||
                        document.Fields.Any(field => field.Pages.Any(page => page < document.First || page > document.Last)))))
                        throw new InvalidDataException("Проверьте границы и страницы эталона.");
                    var results = reference?.Documents.Select(document =>
                    {
                        var selected = plan.Groups.Where(group => group.FirstPage <= document.Last && group.LastPage >= document.First)
                            .SelectMany(group => group.SelectedPages)
                            .Where(page => page >= document.First && page <= document.Last).Distinct().Order().ToArray();
                        return new
                        {
                            document.First, document.Last, SelectedPages = selected,
                            Fields = document.Fields.Select(field => new
                            {
                                field.Field, field.Expected, field.Meaning, RequiredPages = field.Pages,
                                Covered = field.Pages.Length == 0 ? (bool?)null : field.Pages.Intersect(selected).Any(),
                                MissedPages = field.Pages.Except(selected)
                            })
                        };
                    });
                    JsonSerializer.Serialize(writer, new
                    {
                        File = plan.Source.OriginalName, plan.Source.Sha256, PageCount = plan.Pages.Count,
                        PageInput = evidence is null ? "fresh" : "sha256-matched-ocr",
                        ExpectedKind = reference?.Kind, ExpectedDocuments = reference?.Documents.Length, plan.Groups,
                        plan.IncompleteSearch, plan.PossibleOverlappingDocuments, plan.CanApplyToSingleCard,
                        CloudRestriction = plan.CloudRestriction(automaticGroup, maxPages: 4),
                        CloudGroups = groupEligibility, HasSingleCardScope = scope, LocalAutoFields = autoFields,
                        LocalReviewReasons = new[]
                        {
                            !scope ? "Нет однозначной привязки к одной карточке или есть непрочитанные листы." : null,
                            automaticGroup?.Kind == RecognizedKind.Other ? "Локально неизвестен тип." : null,
                            automaticGroup?.MissingSignals.Count > 0 ? "Не найдены локальные признаки части реквизитов." : null,
                            local.Any(field => field.Field != Requisite.PageCount && field.Verification == Verification.Review)
                                ? "Локальным кандидатам требуется сверка." : null
                        }.Where(reason => reason is not null),
                        Results = results, Pages = plan.Assessments
                    }, Json);
                }
                catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException)
                {
                    errors++;
                    JsonSerializer.Serialize(writer, new { File = Path.GetFileName(path), Error = error.Message }, Json);
                }
                writer.Flush();
            }
            writer.WriteEndArray();
            return errors == 0 ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or ArgumentException or JsonException) { return 2; }
    }

    private static async Task<DocumentPageSelection> ReadCachedAsync(string path, Dictionary<string, CachedDocument> evidence)
    {
        string name = Path.GetFileName(path);
        await using var file = File.OpenRead(path);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(file));
        if (!evidence.TryGetValue(name, out var cached) || !string.Equals(cached.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Для этого оригинала нет OCR-блоков с совпадающим SHA-256.");
        return DocumentPageSelector.Select(new(path, name, hash, file.Length), cached.Evidence);
    }
}
