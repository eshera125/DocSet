using System.Text;

namespace DocSet.Application.Grid;

/// <summary>
/// Разбор текстового табличного формата буфера обмена (TSV), как его кладёт Excel:
/// колонки разделены TAB, строки — CRLF (или LF/CR). Ячейка, содержащая перевод строки,
/// TAB или кавычку, берётся Excel в кавычки, внутренние кавычки удваиваются.
/// </summary>
public static class TsvParser
{
    /// <summary>
    /// Разбирает текст в список строк. Завершающий перевод строки (Excel всегда его добавляет)
    /// не создаёт пустую строку. Строки могут иметь разную длину — выравнивание делает вызывающий код.
    /// </summary>
    public static IReadOnlyList<string[]> Parse(string? text)
    {
        var rows = new List<string[]>();
        if (string.IsNullOrEmpty(text))
        {
            return rows;
        }

        var row = new List<string>();
        var field = new StringBuilder();
        int i = 0;
        int n = text.Length;
        bool fieldStarted = false;

        while (i < n)
        {
            char c = text[i];

            if (!fieldStarted && c == '"')
            {
                // Поле в кавычках. Читаем до закрывающей кавычки, за которой идёт разделитель или конец.
                int j = i + 1;
                var quoted = new StringBuilder();
                bool closed = false;
                while (j < n)
                {
                    char q = text[j];
                    if (q == '"')
                    {
                        if (j + 1 < n && text[j + 1] == '"')
                        {
                            quoted.Append('"');
                            j += 2;
                            continue;
                        }

                        closed = true;
                        j++;
                        break;
                    }

                    quoted.Append(q);
                    j++;
                }

                bool followedByDelimiter = j >= n || text[j] == '\t' || text[j] == '\r' || text[j] == '\n';
                if (closed && followedByDelimiter)
                {
                    field.Append(quoted);
                    i = j;
                    fieldStarted = true;
                    continue;
                }

                // Не похоже на поле в кавычках Excel: берём кавычку буквально.
                field.Append(c);
                fieldStarted = true;
                i++;
                continue;
            }

            if (c == '\t')
            {
                row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                i++;
                continue;
            }

            if (c == '\r' || c == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                rows.Add(row.ToArray());
                row.Clear();
                if (c == '\r' && i + 1 < n && text[i + 1] == '\n')
                {
                    i++;
                }

                i++;
                continue;
            }

            field.Append(c);
            fieldStarted = true;
            i++;
        }

        // Последняя строка без завершающего перевода строки.
        if (fieldStarted || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row.ToArray());
        }

        return rows;
    }

    /// <summary>Ширина таблицы — максимальное число колонок среди строк.</summary>
    public static int Width(IReadOnlyList<string[]> rows)
    {
        int w = 0;
        foreach (var r in rows)
        {
            if (r.Length > w)
            {
                w = r.Length;
            }
        }

        return w;
    }
}
