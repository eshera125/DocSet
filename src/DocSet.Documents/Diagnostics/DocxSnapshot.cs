using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace DocSet.Documents.Diagnostics;

public sealed record TableSnapshot(
    int Index,
    int Rows,
    IReadOnlyList<int> CellsPerRow,
    int GridColumns,
    int GridSpans,
    int VerticalMerges,
    IReadOnlyList<IReadOnlyList<string>> CellTexts);

public sealed record SectionSnapshot(
    uint? PageWidth,
    uint? PageHeight,
    string? Orientation,
    int? MarginTop,
    uint? MarginRight,
    int? MarginBottom,
    uint? MarginLeft,
    int HeaderReferences,
    int FooterReferences);

/// <summary>
/// Нормализованное представление DOCX для Golden Test (не универсальный diff всех DOCX):
/// видимый текст в порядке документа, таблицы, секции, колонтитулы, изображения, связи, метаданные,
/// и нормализованный XML основных частей (без rsid, paraId/textId, меток орфографии и закладок).
/// </summary>
public sealed class DocxSnapshot
{
    private static readonly XNamespace Wns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";
    private static readonly Regex NamespaceDeclarations = new(@"\sxmlns(:\w+)?=""[^""]*""", RegexOptions.Compiled);

    private DocxSnapshot()
    {
    }

    /// <summary>Видимый текст по порядку: «P: …» для абзацев тела и «T{n}[r,c]: …» для ячеек таблиц.</summary>
    public IReadOnlyList<string> TextLines { get; private set; } = [];

    public IReadOnlyList<TableSnapshot> Tables { get; private set; } = [];

    public IReadOnlyList<SectionSnapshot> Sections { get; private set; } = [];

    /// <summary>Текст колонтитулов по имени части.</summary>
    public IReadOnlyDictionary<string, string> HeaderFooterTexts { get; private set; } = new Dictionary<string, string>();

    public int Paragraphs { get; private set; }

    public int NumberedParagraphs { get; private set; }

    public int PageBreaks { get; private set; }

    public int Images { get; private set; }

    public int ContentControls { get; private set; }

    public int Fields { get; private set; }

    public IReadOnlyList<string> Bookmarks { get; private set; } = [];

    /// <summary>Связи основной части: «тип → цель».</summary>
    public IReadOnlyList<string> Relationships { get; private set; } = [];

    public IReadOnlyList<string> PartNames { get; private set; } = [];

    public IReadOnlyDictionary<string, string?> Metadata { get; private set; } = new Dictionary<string, string?>();

    /// <summary>Нормализованный XML: часть → строки (блоки тела, строки и ячейки таблиц).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NormalizedXml { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

    public static DocxSnapshot Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Load(stream);
    }

    public static DocxSnapshot Load(Stream stream)
    {
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart ?? throw new InvalidDataException("Нет основной части документа");
        var body = main.Document?.Body ?? throw new InvalidDataException("Нет тела документа");
        var s = new DocxSnapshot();

        var lines = new List<string>();
        var tables = new List<TableSnapshot>();
        foreach (var block in body.ChildElements)
        {
            switch (block)
            {
                case W.Paragraph p:
                    lines.Add("P: " + ParagraphText(p));
                    break;
                case W.Table t:
                    tables.Add(SnapshotTable(t, tables.Count, lines));
                    break;
            }
        }

        s.TextLines = lines;
        s.Tables = tables;
        s.Paragraphs = body.Descendants<W.Paragraph>().Count();
        s.NumberedParagraphs = body.Descendants<W.Paragraph>().Count(p => p.ParagraphProperties?.NumberingProperties is not null);
        s.PageBreaks = body.Descendants<W.Break>().Count(b => b.Type?.Value == W.BreakValues.Page)
                       + body.Descendants<W.ParagraphProperties>().Count(p => p.PageBreakBefore is not null);
        s.Images = main.ImageParts.Count() + body.Descendants<W.Drawing>().Count();
        s.ContentControls = body.Descendants<W.SdtElement>().Count();
        s.Fields = body.Descendants<W.SimpleField>().Count()
                   + body.Descendants<W.FieldChar>().Count(f => f.FieldCharType?.Value == W.FieldCharValues.Begin);
        s.Bookmarks = body.Descendants<W.BookmarkStart>().Select(b => b.Name?.Value ?? string.Empty).ToList();
        s.Sections = body.Descendants<W.SectionProperties>().Select(SnapshotSection).ToList();

        var hf = new Dictionary<string, string>();
        foreach (var part in main.HeaderParts)
        {
            hf[part.Uri.ToString()] = string.Join("\n", part.Header?.Descendants<W.Paragraph>().Select(ParagraphText) ?? []);
        }

        foreach (var part in main.FooterParts)
        {
            hf[part.Uri.ToString()] = string.Join("\n", part.Footer?.Descendants<W.Paragraph>().Select(ParagraphText) ?? []);
        }

        s.HeaderFooterTexts = hf;
        s.Relationships = main.Parts.Select(p => $"{p.OpenXmlPart.RelationshipType} → {p.OpenXmlPart.Uri}")
            .Concat(main.ExternalRelationships.Select(r => $"{r.RelationshipType} → {r.Uri}"))
            .Concat(main.HyperlinkRelationships.Select(r => $"hyperlink → {r.Uri}"))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        s.PartNames = document.GetAllParts().Select(p => p.Uri.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList();

        var props = document.PackageProperties;
        s.Metadata = new Dictionary<string, string?>
        {
            ["title"] = props.Title,
            ["creator"] = props.Creator,
            ["lastModifiedBy"] = props.LastModifiedBy,
            ["created"] = props.Created?.ToString("u"),
            ["modified"] = props.Modified?.ToString("u"),
        };

        var normalized = new Dictionary<string, IReadOnlyList<string>>
        {
            ["word/document.xml"] = NormalizeBody(main),
        };
        foreach (var part in main.FooterParts.Cast<OpenXmlPart>().Concat(main.HeaderParts))
        {
            normalized[part.Uri.ToString().TrimStart('/')] = NormalizeWhole(part);
        }

        if (main.StyleDefinitionsPart is { } styles)
        {
            normalized["word/styles.xml"] = NormalizeWhole(styles);
        }

        if (main.NumberingDefinitionsPart is { } numbering)
        {
            normalized["word/numbering.xml"] = NormalizeWhole(numbering);
        }

        s.NormalizedXml = normalized;
        return s;
    }

    /// <summary>Весь видимый текст тела одной строкой на абзац (для поиска значений).</summary>
    public string AllText => string.Join("\n", TextLines);

    public static string ParagraphText(W.Paragraph p)
    {
        var sb = new StringBuilder();
        foreach (var el in p.Descendants())
        {
            switch (el)
            {
                case W.Text t:
                    sb.Append(t.Text);
                    break;
                case W.TabChar:
                    sb.Append('\t');
                    break;
                case W.Break br:
                    sb.Append(br.Type?.Value == W.BreakValues.Page ? "<PB>" : "\n");
                    break;
                case W.CarriageReturn:
                    sb.Append('\n');
                    break;
            }
        }

        return sb.ToString();
    }

    private static TableSnapshot SnapshotTable(W.Table t, int index, List<string> lines)
    {
        var rows = t.Elements<W.TableRow>().ToList();
        var texts = new List<IReadOnlyList<string>>();
        for (int r = 0; r < rows.Count; r++)
        {
            var cells = rows[r].Elements<W.TableCell>().ToList();
            var rowTexts = new List<string>();
            for (int c = 0; c < cells.Count; c++)
            {
                string text = string.Join(" | ", cells[c].Elements<W.Paragraph>().Select(ParagraphText));
                rowTexts.Add(text);
                lines.Add($"T{index}[{r},{c}]: {text}");
            }

            texts.Add(rowTexts);
        }

        return new TableSnapshot(
            index,
            rows.Count,
            rows.Select(r => r.Elements<W.TableCell>().Count()).ToList(),
            t.GetFirstChild<W.TableGrid>()?.Elements<W.GridColumn>().Count() ?? 0,
            t.Descendants<W.GridSpan>().Count(),
            t.Descendants<W.VerticalMerge>().Count(),
            texts);
    }

    private static SectionSnapshot SnapshotSection(W.SectionProperties sp)
    {
        var size = sp.GetFirstChild<W.PageSize>();
        var margin = sp.GetFirstChild<W.PageMargin>();
        return new SectionSnapshot(
            size?.Width?.Value,
            size?.Height?.Value,
            size?.Orient?.Value.ToString(),
            margin?.Top?.Value,
            margin?.Right?.Value,
            margin?.Bottom?.Value,
            margin?.Left?.Value,
            sp.Elements<W.HeaderReference>().Count(),
            sp.Elements<W.FooterReference>().Count());
    }

    private static IReadOnlyList<string> NormalizeBody(MainDocumentPart main)
    {
        var root = LoadNormalized(main);
        var body = root.Element(Wns + "body") ?? throw new InvalidDataException("Нет тела документа");
        var lines = new List<string>();
        foreach (var block in body.Elements())
        {
            if (block.Name == Wns + "tbl")
            {
                lines.Add("TBL " + Serialize(block.Element(Wns + "tblPr")) + Serialize(block.Element(Wns + "tblGrid")));
                foreach (var tr in block.Elements(Wns + "tr"))
                {
                    lines.Add(" TR " + Serialize(tr.Element(Wns + "trPr")));
                    foreach (var tc in tr.Elements(Wns + "tc"))
                    {
                        lines.Add("  TC " + Serialize(tc.Element(Wns + "tcPr")));
                        foreach (var p in tc.Elements().Where(e => e.Name != Wns + "tcPr"))
                        {
                            lines.Add("   " + Serialize(p));
                        }
                    }
                }
            }
            else
            {
                lines.Add(Serialize(block));
            }
        }

        return lines;
    }

    private static IReadOnlyList<string> NormalizeWhole(OpenXmlPart part)
    {
        var root = LoadNormalized(part);
        return root.Elements().Select(Serialize).ToList();
    }

    private static XElement LoadNormalized(OpenXmlPart part)
    {
        XDocument doc;
        using (var stream = part.GetStream(FileMode.Open, FileAccess.Read))
        {
            doc = XDocument.Load(stream);
        }

        var root = doc.Root ?? throw new InvalidDataException($"Пустая часть {part.Uri}");
        root.Descendants()
            .Where(e => e.Name == Wns + "proofErr" || e.Name == Wns + "bookmarkStart" || e.Name == Wns + "bookmarkEnd"
                        || e.Name == Wns + "lastRenderedPageBreak")
            .ToList()
            .ForEach(e => e.Remove());

        foreach (var el in root.DescendantsAndSelf())
        {
            var noisy = el.Attributes()
                .Where(a => a.Name.LocalName.StartsWith("rsid", StringComparison.Ordinal)
                            || a.Name == W14 + "paraId" || a.Name == W14 + "textId")
                .ToList();
            noisy.ForEach(a => a.Remove());

            // Порядок атрибутов зависит от того, кто сохранял файл (Word или Open XML SDK) — сортируем.
            var attributes = el.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToList();
            var declarations = el.Attributes().Where(a => a.IsNamespaceDeclaration).ToList();
            el.RemoveAttributes();
            el.Add(declarations);
            el.Add(attributes);
        }

        return root;
    }

    private static string Serialize(XElement? element)
        => element is null ? string.Empty : NamespaceDeclarations.Replace(element.ToString(SaveOptions.DisableFormatting), string.Empty);
}
