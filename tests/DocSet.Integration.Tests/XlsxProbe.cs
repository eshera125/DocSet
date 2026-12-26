using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DocSet.Integration.Tests;

/// <summary>Чтение XLSX для семантического сравнения (значения, строки, таблица, имена, объединения, печать) — не бинарного.</summary>
public sealed class XlsxProbe
{
    private XlsxProbe()
    {
    }

    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, uint> Styles { get; } = new(StringComparer.Ordinal);

    public Dictionary<int, double?> RowHeights { get; } = [];

    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string TableRef { get; private set; } = string.Empty;

    public string AutoFilterRef { get; private set; } = string.Empty;

    public List<string> TableColumns { get; } = [];

    public List<string> Merges { get; } = [];

    public Dictionary<uint, double> ColumnWidths { get; } = [];

    public string PageSetup { get; private set; } = string.Empty;

    public string SheetName { get; private set; } = string.Empty;

    public int FormulaCount { get; private set; }

    public static XlsxProbe Load(string path)
    {
        var probe = new XlsxProbe();
        using var doc = SpreadsheetDocument.Open(path, false);
        var wb = doc.WorkbookPart!;
        var shared = wb.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(i => i.InnerText).ToList() ?? [];
        var sheet = wb.Workbook!.Sheets!.Elements<Sheet>().First();
        probe.SheetName = sheet.Name!.Value!;
        var part = (WorksheetPart)wb.GetPartById(sheet.Id!.Value!);
        foreach (var row in part.Worksheet!.Descendants<Row>())
        {
            probe.RowHeights[(int)row.RowIndex!.Value] = row.Height?.Value;
            foreach (var c in row.Elements<Cell>())
            {
                string r = c.CellReference!.Value!;
                probe.Styles[r] = c.StyleIndex?.Value ?? 0;
                if (c.CellFormula is not null)
                {
                    probe.FormulaCount++;
                }

                string? v = c.DataType?.Value == CellValues.SharedString ? shared[int.Parse(c.CellValue!.Text, System.Globalization.CultureInfo.InvariantCulture)]
                    : c.DataType?.Value == CellValues.InlineString ? c.InlineString?.InnerText
                    : c.CellValue?.Text;
                if (v is not null)
                {
                    probe.Values[r] = v;
                }
            }
        }

        foreach (var n in wb.Workbook.DefinedNames?.Elements<DefinedName>() ?? [])
        {
            probe.Names[n.Name!.Value!] = n.Text.Replace("$", string.Empty, StringComparison.Ordinal);
        }

        var table = part.TableDefinitionParts.Single().Table!;
        probe.TableRef = table.Reference!.Value!;
        probe.AutoFilterRef = table.AutoFilter?.Reference?.Value ?? string.Empty;
        probe.TableColumns.AddRange(table.TableColumns!.Elements<TableColumn>().Select(c => c.Name!.Value!));
        probe.Merges.AddRange(part.Worksheet.Descendants<MergeCell>().Select(m => m.Reference!.Value!));
        foreach (var col in part.Worksheet.Descendants<Column>())
        {
            probe.ColumnWidths[col.Min!.Value] = col.Width?.Value ?? 0;
        }

        var ps = part.Worksheet.Descendants<PageSetup>().FirstOrDefault();
        probe.PageSetup = ps is null ? string.Empty : $"paper={ps.PaperSize?.Value} scale={ps.Scale?.Value} orientation={ps.Orientation?.Value}";
        return probe;
    }

    /// <summary>Ячейка именованного диапазона, например «B14» для «Должность_ТНЗ».</summary>
    public string NamedCell(string name) => Names[name][(Names[name].LastIndexOf('!') + 1)..];

    public string Value(string cell) => Values.GetValueOrDefault(cell) ?? string.Empty;
}
