using DocSet.Application.Recognition;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DocSet.Infrastructure.Recognition;

public sealed record AiTestHistory(IReadOnlyList<AiTestCase> Cases, int UnreadableFiles)
{
    public IReadOnlyDictionary<string, DateTimeOffset> RecentOpenRouterModels() => Cases.SelectMany(test => test.Runs)
        .Where(run => run.Provider == CloudProviderKind.OpenRouter && run.At >= DateTimeOffset.UtcNow.AddDays(-30))
        .GroupBy(run => run.Model, StringComparer.Ordinal)
        .Select(group => (Model: group.Key, At: group.Max(run => run.At)))
        .OrderByDescending(entry => entry.At).Take(10)
        .ToDictionary(entry => entry.Model, entry => entry.At, StringComparer.Ordinal);
}

public sealed class AiTestingStore(string directory, Func<IReadOnlyList<string>>? readSecrets = null) : IAiTestRunStore
{
    private sealed record CaseFile(Guid Id, DateTimeOffset At, string DocumentName, string Sha256, int DocumentPageCount,
        IReadOnlyList<int> Pages, string PromptVersion);

    public AiTestHistory ReadHistory()
    {
        if (!Directory.Exists(directory)) return new([], 0);
        var tests = new List<AiTestCase>();
        int unreadable = 0;
        foreach (string folder in Directory.EnumerateDirectories(directory))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var test = ReadCase(id, out int skipped);
                if (test is not null) tests.Add(test);
                unreadable += skipped;
            }
            catch (Exception error) when (AiTestingJson.IsFileError(error)) { unreadable++; }
        }
        return new(tests.OrderByDescending(test => test.Runs.LastOrDefault()?.At ?? test.At).ToArray(), unreadable);
    }

    public AiTestCase? ReadCase(Guid id, out int unreadable)
    {
        unreadable = 0;
        string folder = Folder(id);
        if (AiTestingJson.Read<CaseFile>(Path.Combine(folder, "case.json")) is not { } test) return null;
        if (test.Id != id || string.IsNullOrWhiteSpace(test.DocumentName) || test.Pages is null || test.Pages.Count is 0 or > CloudProfile.PageLimit ||
            test.Pages.Any(page => page < 1 || page > test.DocumentPageCount) ||
            !test.Pages.SequenceEqual(test.Pages.Distinct().Order()) || string.IsNullOrEmpty(test.PromptVersion) ||
            test.Sha256 is not { Length: 64 } || !test.Sha256.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Не удалось прочитать параметры серии испытаний.");

        var reference = new Dictionary<Requisite, string>();
        try { reference = AiTestingJson.Read<Dictionary<Requisite, string>>(Path.Combine(folder, "reference.json")) ?? []; }
        catch (Exception error) when (AiTestingJson.IsFileError(error)) { unreadable++; }

        var runs = new List<AiTestRun>();
        foreach (string path in Directory.EnumerateFiles(folder, "run-*.json"))
        {
            try
            {
                if (AiTestingJson.Read<AiTestRun>(path) is { } run && Path.GetFileName(path) == RunName(run.Id) &&
                    !string.IsNullOrWhiteSpace(run.Model) && Enum.IsDefined(run.Status) && Enum.IsDefined(run.Provider) &&
                    Enum.IsDefined(run.Mode) && Enum.IsDefined(run.Output) && run.ElapsedMilliseconds is null or (>= 0 and <= 86_400_000))
                    runs.Add(run);
                else unreadable++;
            }
            catch (Exception error) when (AiTestingJson.IsFileError(error)) { unreadable++; }
        }
        return new(test.Id, test.At, test.DocumentName, test.Sha256, test.DocumentPageCount, test.Pages, test.PromptVersion,
            reference, runs.OrderBy(run => run.At).ToArray());
    }

    public void SaveRun(AiTestCase test, AiTestRun run)
    {
        using var gate = RecognitionStorageLock.Acquire(Folder(test.Id) + ".lock");
        EnsureCase(test);
        AiTestingJson.Write(Path.Combine(Folder(test.Id), RunName(run.Id)), Safe(run), overwrite: run.Status != AiTestStatus.Pending);
    }

    public void SaveReference(AiTestCase test, IReadOnlyDictionary<Requisite, string> reference)
    {
        using var gate = RecognitionStorageLock.Acquire(Folder(test.Id) + ".lock");
        EnsureCase(test);
        AiTestingJson.Write(Path.Combine(Folder(test.Id), "reference.json"), Safe(reference));
    }

    public static void Export(string path, AiTestCase test)
        => Export(path, test, false, []);

    public static void Export(string path, AiTestCase test, bool includeDocumentDetails, IReadOnlyList<string> knownSecrets)
    {
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Для отчёта нужен файл с расширением .json.", nameof(path));
        object report = includeDocumentDetails ? new { Version = 2, Test = test, Comparison = AiTestComparison.Rows(test) } :
            new
            {
                Version = 2, test.Id, test.At, test.DocumentPageCount, test.Pages, test.PromptVersion,
                Runs = test.Runs.Select(run => new { run.Id, run.At, run.Provider, run.Model, run.Mode, run.Output, run.Status, run.ElapsedMilliseconds, run.Failure, run.Usage })
            };
        var scrubbed = Scrub(JsonSerializer.SerializeToNode(report), knownSecrets);
        AiTestingJson.Write(path, scrubbed, overwrite: false);
    }

    public static void WriteSafeReport(Utf8JsonWriter writer, object report, IReadOnlyList<string> knownSecrets) =>
        JsonSerializer.Serialize(writer, Scrub(JsonSerializer.SerializeToNode(report), knownSecrets));

    public long DetailedBytes() => Directory.Exists(directory)
        ? Directory.EnumerateDirectories(directory).Where(IsCaseFolder)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.json"))
            .Where(path => Path.GetFileName(path) == "reference.json" ||
                Path.GetFileName(path).StartsWith("run-", StringComparison.Ordinal) &&
                AiTestingJson.Read<AiTestRun>(path) is { DetailsRemoved: false })
            .Sum(path => new FileInfo(path).Length)
        : 0;

    public int Cleanup(DateTimeOffset? olderThan)
    {
        if (!Directory.Exists(directory)) return 0;
        int changed = 0;
        foreach (var folder in Directory.EnumerateDirectories(directory).Where(IsCaseFolder))
        {
            using var gate = RecognitionStorageLock.TryAcquire(folder + ".lock");
            if (gate is null) continue;
            var runs = Directory.GetFiles(folder, "run-*.json")
                .Select(path => (Path: path, Run: AiTestingJson.Read<AiTestRun>(path))).ToArray();
            if (runs.Any(item => item.Run is null or { Status: AiTestStatus.Pending })) continue;
            var reference = Path.Combine(folder, "reference.json");
            var files = runs.Select(item => item.Path).Append(reference).Where(File.Exists);
            if (olderThan is { } cutoff && files.Any(path => File.GetLastWriteTimeUtc(path) >= cutoff.UtcDateTime))
                continue;
            foreach (var (path, run) in runs)
            {
                if (run!.DetailsRemoved) continue;
                AiTestingJson.Write(path, Safe(run with { Fields = null, RawNumber = null, NormalizedNumber = null,
                    Error = null, Warnings = null, DetailsRemoved = true }));
                changed++;
            }
            if (File.Exists(reference))
            {
                File.Delete(reference);
                changed++;
            }
        }
        return changed;
    }

    private T Safe<T>(T value) => Scrub(JsonSerializer.SerializeToNode(value), readSecrets?.Invoke() ?? [])!.Deserialize<T>()!;
    private static bool IsCaseFolder(string folder) =>
        Guid.TryParseExact(Path.GetFileName(folder), "N", out _) &&
        !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);

    private static JsonNode? Scrub(JsonNode? value, IReadOnlyList<string> knownSecrets)
    {
        switch (value)
        {
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var (key, node) in obj)
                    result[Clean(key)] = Scrub(node, knownSecrets);
                return result;
            case JsonArray array:
                return new JsonArray(array.Select(node => Scrub(node, knownSecrets)).ToArray());
            case JsonValue leaf when leaf.TryGetValue<string>(out string? content):
                return JsonValue.Create(Clean(content));
            default:
                return value?.DeepClone();
        }

        string Clean(string text)
        {
            foreach (var secret in knownSecrets)
                if (!string.IsNullOrEmpty(secret)) text = text.Replace(secret, "[скрыто]", StringComparison.Ordinal);
            return System.Text.RegularExpressions.Regex.Replace(text,
                @"(?i)\b(?:bearer\s+\S+|sk-or-v1-[a-z0-9]+|(?:authorization|x-goog-api-key|x-api-key)\s*[:=]\s*\S+)",
                "[скрыто]");
        }
    }

    private void EnsureCase(AiTestCase test)
    {
        string path = Path.Combine(Folder(test.Id), "case.json");
        if (!File.Exists(path))
        {
            try
            {
                AiTestingJson.Write(path, Safe(new CaseFile(test.Id, test.At, test.DocumentName, test.Sha256, test.DocumentPageCount,
                    test.Pages, test.PromptVersion)), overwrite: false);
            }
            catch (IOException) when (File.Exists(path)) { } // A concurrent run already created the shared series.
        }
    }

    private string Folder(Guid id) => Path.Combine(directory, id.ToString("N"));
    private static string RunName(Guid id) => $"run-{id:N}.json";
}
