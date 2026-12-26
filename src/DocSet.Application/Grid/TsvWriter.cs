using System.Text;

namespace DocSet.Application.Grid;

/// <summary>
/// Формирование TSV для буфера обмена так, чтобы Excel вставил прямоугольный диапазон:
/// TAB между колонками, CRLF после каждой строки (как делает сам Excel),
/// ячейки с TAB, переводом строки или кавычкой — в кавычках с удвоением кавычек.
/// </summary>
public static class TsvWriter
{
    public static string Write(IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder(rows.Count * 64);
        foreach (var row in rows)
        {
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append('\t');
                }

                AppendField(sb, row[c] ?? string.Empty);
            }

            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    private static void AppendField(StringBuilder sb, string value)
    {
        bool needsQuotes = value.IndexOfAny(['\t', '\r', '\n', '"']) >= 0;
        if (!needsQuotes)
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        sb.Append(value.Replace("\"", "\"\""));
        sb.Append('"');
    }
}
