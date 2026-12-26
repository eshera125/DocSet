using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DocSet.Documents.Registry;

/// <summary>
/// Заполнение XLSX-шаблона реестра legacy без Excel (Open XML SDK). Повторяет то, что делал Excel при вставке
/// строк в таблицу «Таблица1» (VBA: фильтр запроса → Copy → Paste в Таблица1[№ п/п]):
/// <list type="bullet">
/// <item>строки данных начинаются с первой строки тела таблицы, оформление берётся из неё (стили шаблона);</item>
/// <item>всё ниже таблицы (подписи, «Составил:») сдвигается вниз, именованные ячейки, область печати, объединения,
/// диапазон таблицы и автофильтра — тоже;</item>
/// <item>высота строк с переносом оценивается переносом по словам (как автоподбор Excel; Excel при открытии пересчитает).</item>
/// </list>
/// Шаблон не меняется: на вход — байты шаблона, на выход — новый файл.
/// </summary>
public static class XlsxRegistryWriter
{
    public const string TableName = "Таблица1";
    private const double DefaultColumnWidth = 8.43;
    private const double LineHeight = 15;
    private static readonly Regex CellRef = new(@"^\$?([A-Z]+)\$?(\d+)$", RegexOptions.Compiled);
    private static readonly Regex RangeRef = new(@"(\$?)([A-Z]+)(\$?)(\d+)", RegexOptions.Compiled);

    public static byte[] Write(byte[] template, RegistryDocumentData data)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream();
        stream.Write(template);
        stream.Position = 0;
        using (var doc = SpreadsheetDocument.Open(stream, true))
        {
            var workbookPart = doc.WorkbookPart ?? throw new InvalidDataException("В XLSX нет книги");
            var (sheetPart, sheetName) = FindTableSheet(workbookPart);
            var tablePart = sheetPart.TableDefinitionParts.First(t => t.Table?.Name?.Value == TableName || t.Table?.DisplayName?.Value == TableName);
            var table = tablePart.Table!;
            var (c1, r1, c2, r2) = ParseRange(table.Reference!.Value!);
            int headerRow = r1;
            int firstDataRow = r1 + 1;
            int templateDataRows = r2 - r1;
            int n = Math.Max(1, data.Rows.Count);
            int shift = n - templateDataRows;

            var worksheet = sheetPart.Worksheet!;
            var sheetData = worksheet.GetFirstChild<SheetData>()!;
            var widths = ColumnWidths(worksheet);

            // Образец строки данных (стили по колонкам) — первая строка тела таблицы шаблона.
            var templateRow = sheetData.Elements<Row>().FirstOrDefault(r => r.RowIndex?.Value == (uint)firstDataRow);
            var styles = new Dictionary<int, uint>();
            if (templateRow is not null)
            {
                foreach (var c in templateRow.Elements<Cell>())
                {
                    styles[ColumnIndex(c.CellReference!.Value!)] = c.StyleIndex?.Value ?? 0;
                }
            }

            // 1. Строки тела таблицы шаблона убираем (кроме образца), всё ниже таблицы сдвигаем.
            foreach (var row in sheetData.Elements<Row>().Where(r => r.RowIndex!.Value > firstDataRow && r.RowIndex.Value <= r2).ToList())
            {
                row.Remove();
            }

            templateRow?.Remove();
            foreach (var row in sheetData.Elements<Row>().Where(r => r.RowIndex!.Value > r2).ToList())
            {
                MoveRow(row, (int)row.RowIndex!.Value + shift);
            }

            // 2. Строки данных.
            Row? insertAfter = sheetData.Elements<Row>().LastOrDefault(r => r.RowIndex!.Value < firstDataRow);
            for (int i = 0; i < n; i++)
            {
                var value = i < data.Rows.Count ? data.Rows[i] : null;
                int rowIndex = firstDataRow + i;
                var row = new Row { RowIndex = (uint)rowIndex };
                string?[] texts = value is null
                    ? [null, null, null, null, null]
                    : [null, value.Column2, value.Column3, value.Date, null];
                for (int col = c1; col <= c2; col++)
                {
                    var cell = new Cell { CellReference = ColumnName(col) + rowIndex, StyleIndex = styles.TryGetValue(col, out var s) ? s : null };
                    int offset = col - c1;
                    if (value is not null)
                    {
                        if (offset == 0)
                        {
                            SetNumber(cell, value.Index);
                        }
                        else if (offset == 4)
                        {
                            SetNumber(cell, value.Sheets);
                        }
                        else if (offset < texts.Length && texts[offset] is { Length: > 0 } t)
                        {
                            SetText(cell, t);
                        }
                    }

                    row.Append(cell);
                }

                int lines = Enumerable.Range(c1, c2 - c1 + 1).Max(col => EstimateLines(texts.ElementAtOrDefault(col - c1), Width(widths, col)));
                if (lines > 1)
                {
                    row.Height = lines * LineHeight;
                }

                if (insertAfter is null)
                {
                    sheetData.PrependChild(row);
                }
                else
                {
                    insertAfter.InsertAfterSelf(row);
                }

                insertAfter = row;
            }

            // 3. Диапазоны: таблица, автофильтр, объединения, размер листа, имена, область печати.
            string tableRef = $"{ColumnName(c1)}{headerRow}:{ColumnName(c2)}{headerRow + n}";
            table.Reference = tableRef;
            if (table.AutoFilter is { } filter)
            {
                filter.Reference = tableRef;
            }

            if (worksheet.GetFirstChild<MergeCells>() is { } merges)
            {
                foreach (var m in merges.Elements<MergeCell>())
                {
                    m.Reference = ShiftRange(m.Reference!.Value!, r2, shift);
                }
            }

            if (worksheet.GetFirstChild<SheetDimension>() is { } dimension && dimension.Reference?.Value is { } dimRef)
            {
                dimension.Reference = ShiftRange(dimRef, r2, shift);
            }

            var definedNames = workbookPart.Workbook!.DefinedNames?.Elements<DefinedName>().ToList() ?? [];
            foreach (var name in definedNames)
            {
                if (name.Text is { } text && RefersToSheet(text, sheetName))
                {
                    name.Text = ShiftRange(text, r2, shift);
                }
            }

            // 4. Именованные ячейки.
            SetNamed(sheetPart, sheetName, definedNames, "Название_объекта", data.ObjectText, widths, wholeRow: true);
            SetNamed(sheetPart, sheetName, definedNames, "Название_реестра", data.Caption, widths);
            foreach (var (suffix, signer) in data.Signers)
            {
                SetNamed(sheetPart, sheetName, definedNames, "Должность_" + suffix, signer.Position, widths);
                SetNamed(sheetPart, sheetName, definedNames, "ФИО_" + suffix, signer.Name, widths);
            }

            // Формулы в шаблонах реестров отсутствуют; если появятся — Excel пересчитает их при открытии.
            if (workbookPart.Workbook.CalculationProperties is { } calc)
            {
                calc.FullCalculationOnLoad = true;
            }

            worksheet.Save();
            table.Save();
            workbookPart.Workbook.Save();
        }

        return stream.ToArray();
    }

    /// <summary>Сколько строк займёт текст в колонке шириной <paramref name="width"/> символов (жадный перенос по словам).</summary>
    public static int EstimateLines(string? text, double width)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 1;
        }

        int capacity = Math.Max(1, (int)Math.Floor(width * 0.9));
        int lines = 0;
        foreach (string paragraph in text.Split('\n'))
        {
            int current = 0;
            lines++;
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int len = word.Length;
                if (current == 0)
                {
                    current = len;
                }
                else if (current + 1 + len <= capacity)
                {
                    current += 1 + len;
                    continue;
                }
                else
                {
                    lines++;
                    current = len;
                }

                while (current > capacity)
                {
                    lines++;
                    current -= capacity;
                }
            }
        }

        return lines;
    }

    public static (int Col1, int Row1, int Col2, int Row2) ParseRange(string range)
    {
        var parts = range.Split(':');
        var a = CellRef.Match(parts[0]);
        var b = CellRef.Match(parts.Length > 1 ? parts[1] : parts[0]);
        return (ColumnIndex(a.Groups[1].Value), int.Parse(a.Groups[2].Value, CultureInfo.InvariantCulture),
            ColumnIndex(b.Groups[1].Value), int.Parse(b.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    public static int ColumnIndex(string reference)
    {
        int n = 0;
        foreach (char ch in reference)
        {
            if (ch is < 'A' or > 'Z')
            {
                break;
            }

            n = (n * 26) + (ch - 'A' + 1);
        }

        return n;
    }

    public static string ColumnName(int index)
    {
        string s = string.Empty;
        while (index > 0)
        {
            int r = (index - 1) % 26;
            s = (char)('A' + r) + s;
            index = (index - 1) / 26;
        }

        return s;
    }

    /// <summary>Сдвинуть номера строк больше <paramref name="afterRow"/> в ссылке/диапазоне/формуле имени.</summary>
    public static string ShiftRange(string text, int afterRow, int shift)
        => shift == 0 ? text : RangeRef.Replace(text, m =>
        {
            int row = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            return row > afterRow ? $"{m.Groups[1].Value}{m.Groups[2].Value}{m.Groups[3].Value}{row + shift}" : m.Value;
        });

    internal static (WorksheetPart Part, string Name) FindTableSheet(WorkbookPart workbookPart)
    {
        foreach (var sheet in workbookPart.Workbook!.Sheets!.Elements<Sheet>())
        {
            if (workbookPart.GetPartById(sheet.Id!.Value!) is WorksheetPart part
                && part.TableDefinitionParts.Any(t => t.Table?.Name?.Value == TableName || t.Table?.DisplayName?.Value == TableName))
            {
                return (part, sheet.Name!.Value!);
            }
        }

        throw new InvalidDataException($"В шаблоне нет таблицы «{TableName}»");
    }

    internal static bool RefersToSheet(string formula, string sheetName)
        => formula.StartsWith(sheetName + "!", StringComparison.Ordinal) || formula.StartsWith("'" + sheetName.Replace("'", "''") + "'!", StringComparison.Ordinal);

    /// <summary>Ячейка именованного диапазона на листе реестра (A1 из «'1'!$A$1»).</summary>
    internal static string? NamedCell(IEnumerable<DefinedName> names, string sheetName, string name)
    {
        // Имена Excel не различают регистр (в шаблоне: «Должность_Пд», но «ФИО_ПД»).
        var dn = names.FirstOrDefault(d => string.Equals(d.Name?.Value, name, StringComparison.OrdinalIgnoreCase) && d.LocalSheetId is null);
        if (dn?.Text is not { } text || !RefersToSheet(text, sheetName))
        {
            return null;
        }

        string reference = text[(text.LastIndexOf('!') + 1)..].Replace("$", string.Empty, StringComparison.Ordinal);
        return reference.Split(':')[0];
    }

    private static void SetNamed(WorksheetPart sheetPart, string sheetName, IEnumerable<DefinedName> names, string name, string value,
        Dictionary<int, double> widths, bool wholeRow = false)
    {
        if (NamedCell(names, sheetName, name) is not { } reference)
        {
            return;
        }

        var sheetData = sheetPart.Worksheet!.GetFirstChild<SheetData>()!;
        var (col, rowIndex, _, _) = ParseRange(reference);
        var row = sheetData.Elements<Row>().FirstOrDefault(r => r.RowIndex!.Value == (uint)rowIndex);
        if (row is null)
        {
            row = new Row { RowIndex = (uint)rowIndex };
            var after = sheetData.Elements<Row>().LastOrDefault(r => r.RowIndex!.Value < rowIndex);
            if (after is null)
            {
                sheetData.PrependChild(row);
            }
            else
            {
                after.InsertAfterSelf(row);
            }
        }

        var cell = row.Elements<Cell>().FirstOrDefault(c => c.CellReference?.Value == reference);
        if (cell is null)
        {
            cell = new Cell { CellReference = reference };
            var after = row.Elements<Cell>().LastOrDefault(c => ColumnIndex(c.CellReference!.Value!) < col);
            if (after is null)
            {
                row.PrependChild(cell);
            }
            else
            {
                after.InsertAfterSelf(cell);
            }
        }

        SetText(cell, value);
        // Название объекта занимает строку на всю ширину бланка (колонки A–E).
        double width = wholeRow ? Enumerable.Range(1, 5).Sum(c => Width(widths, c)) : Width(widths, col);
        int lines = EstimateLines(value, width);
        if (lines > 1 && (row.Height?.Value ?? LineHeight) < lines * LineHeight)
        {
            row.Height = lines * LineHeight;
        }
    }

    private static void SetText(Cell cell, string value)
    {
        cell.CellFormula = null;
        cell.CellValue = null;
        cell.DataType = CellValues.InlineString;
        cell.InlineString = new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static void SetNumber(Cell cell, int value)
    {
        cell.InlineString = null;
        cell.DataType = null;
        cell.CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture));
    }

    private static void MoveRow(Row row, int newIndex)
    {
        row.RowIndex = (uint)newIndex;
        foreach (var cell in row.Elements<Cell>())
        {
            var m = CellRef.Match(cell.CellReference!.Value!);
            cell.CellReference = m.Groups[1].Value + newIndex;
        }
    }

    private static Dictionary<int, double> ColumnWidths(Worksheet worksheet)
    {
        var result = new Dictionary<int, double>();
        foreach (var col in worksheet.GetFirstChild<Columns>()?.Elements<Column>() ?? [])
        {
            for (uint i = col.Min!.Value; i <= col.Max!.Value; i++)
            {
                result[(int)i] = col.Width?.Value ?? DefaultColumnWidth;
            }
        }

        return result;
    }

    private static double Width(Dictionary<int, double> widths, int col) => widths.TryGetValue(col, out double w) ? w : DefaultColumnWidth;
}
