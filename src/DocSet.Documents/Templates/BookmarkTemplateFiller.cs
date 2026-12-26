using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DocSet.Documents.Templates;

/// <summary>Итог заполнения шаблона.</summary>
public sealed record FillReport(
    IReadOnlyList<string> FilledBookmarks,
    IReadOnlyList<string> MissingBookmarks,
    IReadOnlyList<string> RemovedTables,
    IReadOnlyList<string> RemainingBookmarks);

/// <summary>
/// Заполнение закладок DOCX через Open XML — тот же результат, что «Bookmarks(name).Range.Text = value» в Word:
/// содержимое закладки заменяется одним прогоном с форматированием первого прогона закладки, закладка удаляется,
/// перевод строки в значении даёт новый абзац с теми же свойствами абзаца (в т. ч. нумерацией),
/// TAB — табуляцию, вертикальная табуляция (Chr 11) — разрыв строки. Пустое значение — пустое место без текста-заглушки.
/// Таблица, содержащая указанную закладку, удаляется целиком («Range.Tables(1).Delete»).
/// </summary>
public static class BookmarkTemplateFiller
{
    private static readonly Regex LineBreaks = new(@"\r\n|\r|\n", RegexOptions.Compiled);

    public static FillReport Fill(
        WordprocessingDocument document,
        IReadOnlyDictionary<string, string> values,
        IEnumerable<string> removeTablesContainingBookmarks)
    {
        ArgumentNullException.ThrowIfNull(document);
        var body = document.MainDocumentPart?.Document?.Body
                   ?? throw new InvalidOperationException("В документе нет основной части с телом документа");

        var starts = new Dictionary<string, BookmarkStart>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in body.Descendants<BookmarkStart>())
        {
            string? name = start.Name?.Value;
            if (!string.IsNullOrEmpty(name))
            {
                starts.TryAdd(name, start);
            }
        }

        var removed = new List<string>();
        foreach (string name in removeTablesContainingBookmarks)
        {
            if (!starts.TryGetValue(name, out var start))
            {
                continue;
            }

            var table = start.Ancestors<Table>().FirstOrDefault();
            if (table?.Parent is null || !IsAttached(table, body))
            {
                continue; // уже удалена вместе с другой закладкой
            }

            table.Remove();
            removed.Add(name);
        }

        var filled = new List<string>();
        var missing = new List<string>();
        foreach (var (name, value) in values)
        {
            if (!starts.TryGetValue(name, out var start))
            {
                missing.Add(name);
                continue;
            }

            if (!IsAttached(start, body))
            {
                continue; // закладка была в удалённой таблице
            }

            ReplaceBookmarkContent(start, value ?? string.Empty);
            filled.Add(name);
        }

        var remaining = body.Descendants<BookmarkStart>().Select(b => b.Name?.Value ?? string.Empty).ToList();
        return new FillReport(filled, missing, removed, remaining);
    }

    private static bool IsAttached(OpenXmlElement element, Body body)
        => ReferenceEquals(element, body) || element.Ancestors<Body>().Any(b => ReferenceEquals(b, body));

    private static void ReplaceBookmarkContent(BookmarkStart start, string value)
    {
        if (start.Parent is not Paragraph paragraph)
        {
            throw new NotSupportedException($"Закладка «{start.Name}» находится не внутри абзаца — в POC не поддерживается");
        }

        string? id = start.Id?.Value;
        var end = paragraph.Elements<BookmarkEnd>().FirstOrDefault(e => e.Id?.Value == id)
                  ?? throw new NotSupportedException($"Закладка «{start.Name}» выходит за пределы абзаца — в POC не поддерживается");

        var children = paragraph.ChildElements.ToList();
        int startIndex = children.IndexOf(start);
        int endIndex = children.IndexOf(end);
        if (endIndex < startIndex)
        {
            throw new NotSupportedException($"Конец закладки «{start.Name}» раньше начала");
        }

        var inner = children.Skip(startIndex + 1).Take(endIndex - startIndex - 1).ToList();
        var runProperties = inner.OfType<Run>().FirstOrDefault()?.RunProperties;
        var rPr = runProperties is null ? null : (RunProperties)runProperties.CloneNode(true);

        foreach (var element in inner)
        {
            element.Remove();
        }

        if (end.NextSibling() is ProofError trailingProofError)
        {
            trailingProofError.Remove();
        }

        // Содержимое абзаца до закладки (при многострочном значении уходит в первый новый абзац).
        var before = paragraph.ChildElements
            .TakeWhile(e => !ReferenceEquals(e, start))
            .Where(e => e is not ParagraphProperties)
            .ToList();

        string[] lines = LineBreaks.Split(value);
        var lastRun = CreateRun(rPr, lines[^1]);
        if (lastRun is not null)
        {
            start.InsertBeforeSelf(lastRun);
        }

        if (lines.Length > 1)
        {
            var paragraphProperties = paragraph.ParagraphProperties;
            for (int i = 0; i < lines.Length - 1; i++)
            {
                var newParagraph = new Paragraph();
                if (paragraphProperties is not null)
                {
                    newParagraph.AppendChild(CloneParagraphProperties(paragraphProperties, rPr));
                }

                if (i == 0)
                {
                    foreach (var element in before)
                    {
                        element.Remove();
                        newParagraph.AppendChild(element);
                    }
                }

                var run = CreateRun(rPr, lines[i]);
                if (run is not null)
                {
                    newParagraph.AppendChild(run);
                }

                paragraph.InsertBeforeSelf(newParagraph);
            }
        }

        start.Remove();
        end.Remove();
    }

    /// <summary>Свойства нового абзаца — как у исходного; знак абзаца получает форматирование текста (так делает Word).</summary>
    private static ParagraphProperties CloneParagraphProperties(ParagraphProperties source, RunProperties? rPr)
    {
        var clone = (ParagraphProperties)source.CloneNode(true);
        clone.ParagraphMarkRunProperties = rPr is null
            ? null
            : new ParagraphMarkRunProperties(rPr.ChildElements.Select(c => c.CloneNode(true)));
        return clone;
    }

    private static Run? CreateRun(RunProperties? rPr, string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        var run = new Run();
        if (rPr is not null)
        {
            run.AppendChild((RunProperties)rPr.CloneNode(true));
        }

        var buffer = new StringBuilder();
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '\t':
                    Flush(run, buffer);
                    run.AppendChild(new TabChar());
                    break;
                case '\v':
                    Flush(run, buffer);
                    run.AppendChild(new Break());
                    break;
                default:
                    buffer.Append(ch);
                    break;
            }
        }

        Flush(run, buffer);
        return run;
    }

    private static void Flush(Run run, StringBuilder buffer)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        string s = buffer.ToString();
        var t = new Text(s);
        if (s.Trim().Length != s.Length)
        {
            t.Space = SpaceProcessingModeValues.Preserve;
        }

        run.AppendChild(t);
        buffer.Clear();
    }
}
