using System.Text.RegularExpressions;

namespace DocSet.Application.Recognition;

public sealed record ProposedPageGroup(IReadOnlyList<RecognitionResult> Sources, string Reason, bool ConfirmGrouping);

public static class PageGrouping
{
    public static IReadOnlyList<ProposedPageGroup> Propose(IEnumerable<RecognitionResult> results)
    {
        var all = results.ToList();
        var images = all.Where(result => !Path.GetExtension(result.Source.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(result => (Result: result, Name: NamePart(result.Source.OriginalName))).ToArray();
        var groups = new List<ProposedPageGroup>();
        foreach (var group in images.Where(item => item.Name.Number > 0).GroupBy(item => item.Name.Stem, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderBy(item => item.Name.Number).ToArray();
            if (ordered.Length < 2 || ordered.Zip(ordered.Skip(1)).Any(pair => pair.Second.Name.Number - pair.First.Name.Number != 1))
                continue;
            var sources = ordered.Select(item => item.Result).ToArray();
            if (ConflictingDocuments(sources)) continue;
            groups.Add(new(sources, "Общее имя и последовательная нумерация файлов.", true));
            all.RemoveAll(sources.Contains);
        }

        var matched = all.Where(item => images.Any(image => image.Result.Id == item.Id) && Number(item) is not null)
            .GroupBy(item => (item.Kind, Number: Number(item)!.ToUpperInvariant()));
        foreach (var group in matched.Where(group => group.Count() > 1).ToArray())
        {
            var sources = group.OrderBy(item => NamePart(item.Source.OriginalName).Number).ToArray();
            groups.Add(new(sources, "Совпадают тип и номер документа.", true));
            all.RemoveAll(sources.Contains);
        }
        var visualMatches = all.Where(item => images.Any(image => image.Result.Id == item.Id))
            .Select(item => (Result: item, Header: Header(item))).Where(item => item.Header is not null)
            .GroupBy(item => item.Header);
        foreach (var group in visualMatches.Where(group => group.Count() > 1).ToArray())
        {
            var sources = group.Select(item => item.Result).ToArray();
            if (ConflictingDocuments(sources)) continue;
            groups.Add(new(sources, "Совпадают текст и расположение заголовка. Сверьте принадлежность страниц.", true));
            all.RemoveAll(sources.Contains);
        }
        return groups.Concat(all.Select(result => new ProposedPageGroup([result],
            result.Pages.Count > 1 ? "Страницы одного файла." : "Самостоятельный файл.", false))).ToArray();
    }

    private static bool ConflictingDocuments(IEnumerable<RecognitionResult> documents) =>
        documents.Select(Number).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any() ||
        documents.Select(result => result.Kind).Where(kind => kind != RecognizedKind.Other).Distinct().Skip(1).Any();

    private static string? Number(RecognitionResult result) => result.Fields.FirstOrDefault(field =>
        field.Field == Requisite.Number && field.State == ValueState.Found && field.Verification != Verification.Invalid)?.Value;

    private static (string Text, int X, int Y, int Width)? Header(RecognitionResult result)
    {
        var block = result.Pages.FirstOrDefault()?.Blocks.FirstOrDefault(block => block.Role == PageBlockRole.Heading);
        return block?.Region is { } box ? (block.Text.Trim().ToUpperInvariant(), (int)Math.Round(box.X * 10),
            (int)Math.Round(box.Y * 10), (int)Math.Round(box.Width * 10)) : null;
    }

    private static (string Stem, int Number) NamePart(string name)
    {
        var match = Regex.Match(Path.GetFileNameWithoutExtension(name), @"^(.+?)[ _.-]+(?:page|лист|стр)?[ _.-]*(\d{1,4})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return match.Success ? (match.Groups[1].Value, int.Parse(match.Groups[2].Value)) : (name, 0);
    }
}
