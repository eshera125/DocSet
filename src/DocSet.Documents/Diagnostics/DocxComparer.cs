namespace DocSet.Documents.Diagnostics;

public sealed record SnapshotDifference(string Level, string What, string Expected, string Actual);

/// <summary>Сравнение двух снимков DOCX по уровням: содержимое, структура, нормализованный XML.</summary>
public static class DocxComparer
{
    public static IReadOnlyList<SnapshotDifference> CompareContent(DocxSnapshot expected, DocxSnapshot actual)
        => DiffLines("Содержимое", "текст", expected.TextLines, actual.TextLines);

    public static IReadOnlyList<SnapshotDifference> CompareStructure(DocxSnapshot expected, DocxSnapshot actual)
    {
        var d = new List<SnapshotDifference>();
        void Check<T>(string what, T e, T a)
        {
            if (!EqualityComparer<T>.Default.Equals(e, a))
            {
                d.Add(new SnapshotDifference("Структура", what, $"{e}", $"{a}"));
            }
        }

        Check("таблиц", expected.Tables.Count, actual.Tables.Count);
        for (int i = 0; i < Math.Min(expected.Tables.Count, actual.Tables.Count); i++)
        {
            var e = expected.Tables[i];
            var a = actual.Tables[i];
            Check($"таблица {i}: строк", e.Rows, a.Rows);
            Check($"таблица {i}: ячеек по строкам", string.Join(",", e.CellsPerRow), string.Join(",", a.CellsPerRow));
            Check($"таблица {i}: колонок сетки", e.GridColumns, a.GridColumns);
            Check($"таблица {i}: объединений по горизонтали", e.GridSpans, a.GridSpans);
            Check($"таблица {i}: объединений по вертикали", e.VerticalMerges, a.VerticalMerges);
        }

        Check("абзацев", expected.Paragraphs, actual.Paragraphs);
        Check("нумерованных абзацев", expected.NumberedParagraphs, actual.NumberedParagraphs);
        Check("разрывов страниц", expected.PageBreaks, actual.PageBreaks);
        Check("секций", expected.Sections.Count, actual.Sections.Count);
        Check("параметры секций", string.Join(";", expected.Sections), string.Join(";", actual.Sections));
        Check("изображений", expected.Images, actual.Images);
        Check("элементов управления содержимым", expected.ContentControls, actual.ContentControls);
        Check("полей Word", expected.Fields, actual.Fields);
        Check("закладок", string.Join(",", expected.Bookmarks), string.Join(",", actual.Bookmarks));
        Check("колонтитулы", string.Join("¦", expected.HeaderFooterTexts.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value)),
            string.Join("¦", actual.HeaderFooterTexts.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value)));
        Check("связи основной части", string.Join("\n", expected.Relationships), string.Join("\n", actual.Relationships));
        Check("части пакета", string.Join(",", expected.PartNames), string.Join(",", actual.PartNames));
        return d;
    }

    public static IReadOnlyList<SnapshotDifference> CompareNormalizedXml(DocxSnapshot expected, DocxSnapshot actual)
    {
        var d = new List<SnapshotDifference>();
        foreach (var part in expected.NormalizedXml.Keys.Union(actual.NormalizedXml.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            expected.NormalizedXml.TryGetValue(part, out var e);
            actual.NormalizedXml.TryGetValue(part, out var a);
            d.AddRange(DiffLines("XML", part, e ?? [], a ?? []));
        }

        return d;
    }

    /// <summary>Построчное сравнение (наибольшая общая подпоследовательность) — показывает пропущенные и лишние строки.</summary>
    public static IReadOnlyList<SnapshotDifference> DiffLines(string level, string what, IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        int n = expected.Count;
        int m = actual.Count;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = string.Equals(expected[i], actual[j], StringComparison.Ordinal)
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var result = new List<SnapshotDifference>();
        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && string.Equals(expected[x], actual[y], StringComparison.Ordinal))
            {
                x++;
                y++;
            }
            else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                result.Add(new SnapshotDifference(level, $"{what}: лишняя строка {y + 1}", string.Empty, actual[y]));
                y++;
            }
            else
            {
                result.Add(new SnapshotDifference(level, $"{what}: нет строки {x + 1}", expected[x], string.Empty));
                x++;
            }
        }

        return result;
    }
}
