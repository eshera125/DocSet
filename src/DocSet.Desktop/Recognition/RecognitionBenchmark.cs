using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DocSet.Application.Recognition;
using DocSet.Documents.Pdf;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.Recognition;

internal static class RecognitionBenchmark
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 3) return 2;
        string output = Path.GetFullPath(args[2]);
        object report;
        int exitCode;
        try
        {
            string input = Path.GetFullPath(args[1]);
            string[] files = File.Exists(input) ? [input] : Directory.EnumerateFiles(input).Where(IsSupported).Order().ToArray();
            if (files.Length == 0) throw new InvalidDataException("В папке нет PDF, JPEG, PNG или TIFF.");
            var (options, referencePath, includeEvidence) = ParseOptions(args.Skip(3).ToArray());
            var expected = referencePath is null ? null :
                JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(await File.ReadAllTextAsync(referencePath));
            var images = new WindowsPageImages();
            var rules = new RequisiteRules();
            var pipeline = new RecognitionPipeline(new LocalPdfText(), images, new TesseractImageOcr(), rules, rules, rules,
                options.Mode == RecognitionMode.LocalOnly ? [] : [new OllamaRecognitionProvider()]);
            using var process = Process.GetCurrentProcess();
            var documents = new List<object>();
            int comparisons = 0;
            int matches = 0;
            int errors = 0;
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                var timer = Stopwatch.StartNew();
                try
                {
                    var result = await pipeline.ReadAsync(Guid.NewGuid(), file, options, CancellationToken.None);
                    timer.Stop();
                    var fields = result.Fields.ToDictionary(field => field.Field.ToString(), field => field.Value);
                    var reference = expected?.GetValueOrDefault(name);
                    var checks = reference?.Select(item => new
                    {
                        Field = item.Key,
                        Expected = item.Value,
                        Actual = fields.GetValueOrDefault(item.Key),
                        Match = string.Equals(item.Value.Trim(), fields.GetValueOrDefault(item.Key)?.Trim(), StringComparison.Ordinal)
                    }).ToArray();
                    var warnings = result.Warnings.Concat(result.Pages.Select(page => page.Warning).OfType<string>()).Distinct();
                    process.Refresh();
                    comparisons += checks?.Length ?? 0;
                    matches += checks?.Count(check => check.Match) ?? 0;
                    errors += result.Errors.Count;
                    documents.Add(new
                    {
                        Name = name, result.Source.Sha256, ElapsedMs = Math.Round(timer.Elapsed.TotalMilliseconds),
                        ProcessPeakWorkingSetBytes = process.PeakWorkingSet64,
                        Pages = result.Pages.Select(page => new { page.Number, Provider = page.Provider.ToString(), page.Unreadable }),
                        Fields = fields,
                        ModelFields = result.ModelFields?.ToDictionary(field => field.Field.ToString(), field => field.Value),
                        NumberCandidates = includeEvidence ? result.Fields.SingleOrDefault(field => field.Field == Requisite.Number)?.NumberCandidates : null,
                        Comparisons = checks, Warnings = warnings, result.Errors,
                        Evidence = includeEvidence ? result.Pages : null
                    });
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    errors++;
                    documents.Add(new { Name = name, Error = error.Message });
                }
            }
            report = new { Mode = options.Mode.ToString(), options.Model, options.UsePageImages, Documents = documents,
                Comparisons = comparisons, Matches = matches, Errors = errors };
            exitCode = errors == 0 && matches == comparisons ? 0 : 1;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            report = new { Error = error.Message };
            exitCode = 2;
        }

        try
        {
            await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            await JsonSerializer.SerializeAsync(stream, report, new JsonSerializerOptions { WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return exitCode;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 2; }
    }

    private static bool IsSupported(string path) =>
        new[] { ".pdf", ".jpg", ".jpeg", ".png", ".tif", ".tiff" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static (RecognitionOptions Options, string? Expected, bool IncludeEvidence) ParseOptions(string[] args)
    {
        var options = new RecognitionOptions();
        string? expected = null;
        bool includeEvidence = false;
        for (int index = 0; index < args.Length; index++)
        {
            string option = args[index];
            if (option == "--images") { options = options with { UsePageImages = true }; continue; }
            if (option == "--include-evidence") { includeEvidence = true; continue; }
            if (index + 1 >= args.Length) throw new ArgumentException($"Укажите значение {option}.");
            string value = args[++index];
            switch (option)
            {
                case "--expected": expected = value; break;
                case "--ollama": options = options with { Mode = RecognitionMode.Ollama, Model = value }; break;
                case "--hybrid": options = options with { Mode = RecognitionMode.LocalWithOllama, Model = value }; break;
                default: throw new ArgumentException($"Неизвестный параметр {option}.");
            }
        }
        if (options.Mode == RecognitionMode.LocalOnly && options.UsePageImages)
            throw new ArgumentException("Параметр --images используется с --ollama или --hybrid.");
        return (options, expected, includeEvidence);
    }
}
