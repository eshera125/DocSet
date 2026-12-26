using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using SheetTable = DocumentFormat.OpenXml.Spreadsheet.Table;

namespace DocSet.Documents.LegacyPoc;

/// <summary>Значение ячейки: текст (как показывает Excel без форматирования) и число, если ячейка числовая.</summary>
public readonly record struct XlsxValue(string Text, double? Number)
{
    public static readonly XlsxValue Empty = new(string.Empty, null);

    public bool IsEmpty => Text.Length == 0;

    /// <summary>Дата из серийного номера Excel (числовая ячейка с форматом даты). 0 / пусто → null.</summary>
    public DateOnly? AsDate() => Number is { } n && n > 0 ? DateOnly.FromDateTime(DateTime.FromOADate(n)) : null;

    public override string ToString() => Text;
}

/// <summary>
/// Минимальное чтение сохранённых значений из .xlsx/.xlsm через Open XML SDK — только для POC извлечения одного акта
/// из Golden Case. Не пересчитывает формулы и не запускает макросы: берёт значения, сохранённые Excel.
/// Файл открывается только на чтение и копируется в память, поэтому исходник не блокируется и не меняется.
/// </summary>
public sealed class XlsxWorkbookReader : IDisposable
{
    private static readonly Regex EscapedChar = new("_x([0-9A-Fa-f]{4})_", RegexOptions.Compiled);
    private readonly MemoryStream _buffer;
    private readonly SpreadsheetDocument _document;
    private readonly WorkbookPart _workbook;
    private readonly Workbook _book;
    private readonly string[] _sharedStrings;
    private readonly Dictionary<string, Dictionary<string, Cell>> _cellsBySheet = new(StringComparer.OrdinalIgnoreCase);

    private XlsxWorkbookReader(MemoryStream buffer)
    {
        _buffer = buffer;
        _document = SpreadsheetDocument.Open(buffer, false);
        _workbook = _document.WorkbookPart ?? throw new InvalidDataException("В книге нет части workbook");
        _book = _workbook.Workbook ?? throw new InvalidDataException("Часть workbook пуста");
        _sharedStrings = _workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
            .Select(SharedStringText).ToArray() ?? [];
    }

    public static XlsxWorkbookReader Open(string path)
    {
        var buffer = new MemoryStream();
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            input.CopyTo(buffer);
        }

        buffer.Position = 0;
        return new XlsxWorkbookReader(buffer);
    }

    /// <summary>Значение ячейки, на которую указывает глобальное имя (например «название_объекта» → Реквизиты!$B$4).</summary>
    public XlsxValue Named(string name)
    {
        var definedName = _book.DefinedNames?.Elements<DefinedName>()
            .Where(d => string.Equals(d.Name?.Value, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.LocalSheetId is null ? 0 : 1)
            .FirstOrDefault()
            ?? throw new KeyNotFoundException($"В книге нет имени «{name}»");

        string reference = definedName.Text;
        int bang = reference.LastIndexOf('!');
        if (bang < 0)
        {
            throw new NotSupportedException($"Имя «{name}» = «{reference}» — не ссылка на ячейку");
        }

        string sheet = reference[..bang].Trim();
        if (sheet.StartsWith('\'') && sheet.EndsWith('\''))
        {
            sheet = sheet[1..^1].Replace("''", "'");
        }

        string cell = reference[(bang + 1)..].Replace("$", string.Empty);
        if (cell.Contains(':'))
        {
            cell = cell[..cell.IndexOf(':')];
        }

        return ReadCell(sheet, cell);
    }

    /// <summary>Строки умной таблицы Excel (ListObject) по имени: заголовок → значение.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, XlsxValue>> Table(string tableName)
    {
        foreach (var sheet in _book.Sheets?.Elements<Sheet>() ?? [])
        {
            if (sheet.Id?.Value is not { } id || _workbook.GetPartById(id) is not WorksheetPart worksheet)
            {
                continue;
            }

            foreach (var tablePart in worksheet.TableDefinitionParts)
            {
                var table = tablePart.Table;
                if (table is null
                    || !(string.Equals(table.Name?.Value, tableName, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(table.DisplayName?.Value, tableName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                return ReadTable(sheet.Name?.Value ?? string.Empty, table);
            }
        }

        throw new KeyNotFoundException($"В книге нет таблицы «{tableName}»");
    }

    private List<IReadOnlyDictionary<string, XlsxValue>> ReadTable(string sheetName, SheetTable table)
    {
        string reference = table.Reference?.Value ?? throw new InvalidDataException($"У таблицы {table.Name} нет диапазона");
        var parts = reference.Split(':');
        var (firstCol, firstRow) = ParseReference(parts[0]);
        var (lastCol, lastRow) = ParseReference(parts.Length > 1 ? parts[1] : parts[0]);
        var headers = table.TableColumns?.Elements<TableColumn>().Select(c => Unescape(c.Name?.Value ?? string.Empty)).ToList() ?? [];
        int headerRows = (int)(table.HeaderRowCount?.Value ?? 1);
        int totalsRows = (int)(table.TotalsRowCount?.Value ?? 0);

        var rows = new List<IReadOnlyDictionary<string, XlsxValue>>();
        for (int r = firstRow + headerRows; r <= lastRow - totalsRows; r++)
        {
            var row = new Dictionary<string, XlsxValue>(StringComparer.Ordinal);
            for (int c = firstCol; c <= lastCol && c - firstCol < headers.Count; c++)
            {
                row[headers[c - firstCol]] = ReadCell(sheetName, ColumnName(c) + r.ToString(CultureInfo.InvariantCulture));
            }

            rows.Add(row);
        }

        return rows;
    }

    private XlsxValue ReadCell(string sheetName, string reference)
    {
        if (!_cellsBySheet.TryGetValue(sheetName, out var cells))
        {
            var sheet = _book.Sheets?.Elements<Sheet>()
                            .FirstOrDefault(s => string.Equals(s.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase))
                        ?? throw new KeyNotFoundException($"В книге нет листа «{sheetName}»");
            var worksheet = (WorksheetPart)_workbook.GetPartById(sheet.Id!.Value!);
            cells = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in worksheet.Worksheet?.Descendants<Cell>() ?? [])
            {
                if (cell.CellReference?.Value is { } r)
                {
                    cells[r] = cell;
                }
            }

            _cellsBySheet[sheetName] = cells;
        }

        return cells.TryGetValue(reference, out var c) ? Read(c) : XlsxValue.Empty;
    }

    private XlsxValue Read(Cell cell)
    {
        string raw = cell.CellValue?.Text ?? string.Empty;
        var type = cell.DataType?.Value;
        if (type == CellValues.SharedString)
        {
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _sharedStrings.Length
                ? new XlsxValue(_sharedStrings[i], null)
                : XlsxValue.Empty;
        }

        if (type == CellValues.InlineString)
        {
            return new XlsxValue(Unescape(cell.InlineString?.InnerText ?? string.Empty), null);
        }

        if (type == CellValues.String)
        {
            return new XlsxValue(Unescape(raw), null);
        }

        if (type == CellValues.Boolean)
        {
            return new XlsxValue(raw == "1" ? "ИСТИНА" : "ЛОЖЬ", null);
        }

        if (type == CellValues.Error)
        {
            return new XlsxValue(raw, null);
        }

        if (raw.Length == 0)
        {
            return XlsxValue.Empty;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            string text = number == Math.Floor(number) && Math.Abs(number) < 1e15
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : number.ToString("R", CultureInfo.InvariantCulture);
            return new XlsxValue(text, number);
        }

        return new XlsxValue(raw, null);
    }

    private static string SharedStringText(SharedStringItem item)
    {
        if (item.Text is { } t)
        {
            return Unescape(t.Text);
        }

        var sb = new StringBuilder();
        foreach (var run in item.Elements<Run>())
        {
            sb.Append(run.Text?.Text);
        }

        return Unescape(sb.ToString());
    }

    /// <summary>Excel хранит управляющие символы как «_x000D_» и т. п.</summary>
    public static string Unescape(string s)
        => s.Contains("_x", StringComparison.Ordinal)
            ? EscapedChar.Replace(s, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString())
            : s;

    private static (int Column, int Row) ParseReference(string reference)
    {
        int i = 0;
        int column = 0;
        while (i < reference.Length && char.IsLetter(reference[i]))
        {
            column = (column * 26) + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            i++;
        }

        return (column, int.Parse(reference.AsSpan(i), NumberStyles.Integer, CultureInfo.InvariantCulture));
    }

    private static string ColumnName(int column)
    {
        var sb = new StringBuilder();
        while (column > 0)
        {
            int m = (column - 1) % 26;
            sb.Insert(0, (char)('A' + m));
            column = (column - 1) / 26;
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        _document.Dispose();
        _buffer.Dispose();
    }
}
