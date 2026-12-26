using System.Globalization;
using System.Text.Json;

namespace DocSet.Application.Recognition;

public static class CloudRequisiteResponse
{
    internal static readonly string[] Types =
        ["other", "certificate", "declaration", "passport", "manual", "refusal_letter", "technical_description", "label"];

    internal static JsonDocument ReadDocument(string content)
    {
        try { return JsonDocument.Parse(Normalize(content), new() { MaxDepth = 12 }); }
        catch (JsonException) { throw Reject(new(CloudResponseStage.Json, CloudResponseIssue.InvalidJson, "$")); }
    }

    public static string Normalize(string content)
    {
        string text = content.Trim();
        int lineBreak = text.IndexOf('\n');
        if (lineBreak < 0 || !text.EndsWith("```", StringComparison.Ordinal)) return text;
        string opening = text[..lineBreak].TrimEnd();
        if (opening != "```" && !opening.Equals("```json", StringComparison.OrdinalIgnoreCase)) return text;
        string body = text[(lineBreak + 1)..^3];
        return body.EndsWith('\n') ? body.Trim() : text;
    }

    internal static FieldSource Source(JsonElement item, IReadOnlySet<int> pages, string path)
    {
        var value = Required(item, "page", path);
        int page = 0;
        bool parsed = value.ValueKind switch
        {
            JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out page),
            JsonValueKind.Number => value.TryGetInt32(out page),
            _ => throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.WrongType, path + ".page")
        };
        if (!parsed || !pages.Contains(page))
            throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.InvalidPage, path + ".page");
        return new(page, null, StringValue(item, "quote", path, 600));
    }

    internal static bool HasValue(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null;

    internal static string DateKey(JsonElement root, string key, string legacy) =>
        root.TryGetProperty(key, out _) || !root.TryGetProperty(legacy, out _) ? key : legacy;

    internal static bool HasConflictingDates(JsonElement root, string key, string legacy) =>
        root.TryGetProperty(key, out var current) && current.ValueKind != JsonValueKind.Null &&
        root.TryGetProperty(legacy, out var previous) && previous.ValueKind != JsonValueKind.Null &&
        !JsonElement.DeepEquals(current, previous);

    internal static RecognizedField ConflictingDates(RecognizedField field, string key, string legacy,
        List<CloudResponseProblem> problems)
    {
        problems.Add(new(CloudResponseStage.Structure, CloudResponseIssue.InvalidFieldFormat, "$." + key));
        return field with
        {
            Verification = Verification.Invalid,
            Note = $"Ответ содержит разные сведения в {key} и {legacy}.",
            StructuredDate = field.StructuredDate is { } date ? date with { NeedsReview = true } : null
        };
    }

    internal static void CheckObject(JsonElement item, string path)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.WrongType, path);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (item.EnumerateObject().Any(property => !keys.Add(property.Name)))
            throw new FieldError(CloudResponseStage.Safety, CloudResponseIssue.DuplicateKey, path);
    }

    internal static int EnumIndex(JsonElement item, string key, string path, string[] values)
    {
        int index = Array.IndexOf(values, StringValue(item, key, path, 40, trim: key != "type"));
        return index >= 0 ? index : throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.UnknownEnum, path + "." + key);
    }

    internal static JsonElement Required(JsonElement item, string key, string path) =>
        item.TryGetProperty(key, out var value) ? value :
            throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.MissingKey, path + "." + key);

    internal static string StringValue(JsonElement item, string key, string path, int length, bool trim = true)
    {
        var value = Required(item, key, path);
        if (value.ValueKind != JsonValueKind.String)
            throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.WrongType, path + "." + key);
        if (BoundedCandidate(value, length) is not { } text)
            throw new FieldError(CloudResponseStage.Structure, CloudResponseIssue.InvalidFieldFormat, path + "." + key);
        return trim ? text.Trim() : text;
    }

    internal static string? Candidate(JsonElement item, string key, int length) =>
        item.TryGetProperty(key, out var value) ? BoundedCandidate(value, length) : null;

    internal static string? BoundedCandidate(JsonElement value, int length)
    {
        string? text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null
        };
        return !string.IsNullOrWhiteSpace(text) && text.Length <= length &&
            !text.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')) ? text : null;
    }

    internal static CloudRequestException Reject(CloudResponseProblem problem) =>
        new(CloudFailure.InvalidResponse, responseIssue: problem.Code, problem: problem);

    internal sealed class FieldError(CloudResponseStage stage, CloudResponseIssue code, string path) : Exception
    {
        public CloudResponseProblem Problem { get; } = new(stage, code, path);
    }
}
