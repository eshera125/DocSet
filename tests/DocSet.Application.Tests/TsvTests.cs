using DocSet.Application.Grid;

namespace DocSet.Application.Tests;

public class TsvParserTests
{
    [Fact]
    public void Empty_text_gives_no_rows()
    {
        Assert.Empty(TsvParser.Parse(null));
        Assert.Empty(TsvParser.Parse(string.Empty));
    }

    [Fact]
    public void Single_cell_as_excel_copies_it()
    {
        var rows = TsvParser.Parse("абв\r\n");
        Assert.Single(rows);
        Seq.Equal(["абв"], rows[0]);
    }

    [Fact]
    public void Single_cell_without_trailing_newline()
    {
        var rows = TsvParser.Parse("42");
        Seq.Equal(["42"], Assert.Single(rows));
    }

    [Fact]
    public void Rectangle_with_crlf_and_trailing_newline()
    {
        var rows = TsvParser.Parse("a\tb\tc\r\n1\t2\t3\r\n");
        Assert.Equal(2, rows.Count);
        Seq.Equal(["a", "b", "c"], rows[0]);
        Seq.Equal(["1", "2", "3"], rows[1]);
    }

    [Fact]
    public void Lf_only_line_breaks_are_accepted()
    {
        var rows = TsvParser.Parse("a\tb\n1\t2\n");
        Assert.Equal(2, rows.Count);
        Seq.Equal(["1", "2"], rows[1]);
    }

    [Fact]
    public void Empty_cells_are_kept()
    {
        var rows = TsvParser.Parse("\t\tx\r\n\t\t\r\n");
        Seq.Equal(["", "", "x"], rows[0]);
        Seq.Equal(["", "", ""], rows[1]);
    }

    [Fact]
    public void Empty_line_in_the_middle_is_an_empty_row()
    {
        var rows = TsvParser.Parse("a\r\n\r\nb\r\n");
        Assert.Equal(3, rows.Count);
        Seq.Equal([""], rows[1]);
    }

    [Fact]
    public void Quoted_cell_with_newline_tab_and_quotes()
    {
        // Так Excel кладёт ячейку с переводом строки: в кавычках, внутренние кавычки удвоены.
        var rows = TsvParser.Parse("\"строка 1\nстрока 2\"\t\"с \"\"кавычками\"\"\"\t\"a\tb\"\r\nx\ty\tz\r\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal("строка 1\nстрока 2", rows[0][0]);
        Assert.Equal("с \"кавычками\"", rows[0][1]);
        Assert.Equal("a\tb", rows[0][2]);
        Seq.Equal(["x", "y", "z"], rows[1]);
    }

    [Fact]
    public void Quote_inside_unquoted_cell_is_literal()
    {
        var rows = TsvParser.Parse("ГОСТ \"А\"\t5\"\r\n");
        Seq.Equal(["ГОСТ \"А\"", "5\""], rows[0]);
    }

    [Fact]
    public void Quote_at_start_without_closing_is_literal()
    {
        var rows = TsvParser.Parse("\"незакрытая\tb\r\n");
        Seq.Equal(["\"незакрытая", "b"], rows[0]);
    }

    [Fact]
    public void Ragged_rows_and_width()
    {
        var rows = TsvParser.Parse("a\r\nb\tc\td\r\n");
        Assert.Equal(3, TsvParser.Width(rows));
        Assert.Single(rows[0]);
    }

    [Fact]
    public void Thousand_rows_parse()
    {
        var text = string.Concat(Enumerable.Range(0, 1000).Select(i => $"{i}\tтекст {i}\t{i},5\r\n"));
        var rows = TsvParser.Parse(text);
        Assert.Equal(1000, rows.Count);
        Assert.All(rows, r => Assert.Equal(3, r.Length));
        Assert.Equal("999,5", rows[999][2]);
    }
}

public class TsvWriterTests
{
    [Fact]
    public void Writes_tabs_and_crlf_after_each_row()
    {
        string text = TsvWriter.Write([["a", "b"], ["1", "2"]]);
        Assert.Equal("a\tb\r\n1\t2\r\n", text);
    }

    [Fact]
    public void Null_and_empty_cells_keep_rectangle()
    {
        string text = TsvWriter.Write([[null, "x", ""], ["", "", ""]]);
        Assert.Equal("\tx\t\r\n\t\t\r\n", text);
    }

    [Fact]
    public void Special_characters_are_quoted()
    {
        string text = TsvWriter.Write([["a\tb", "c\nd", "e\"f", "обычный"]]);
        Assert.Equal("\"a\tb\"\t\"c\nd\"\t\"e\"\"f\"\tобычный\r\n", text);
    }

    [Fact]
    public void Round_trip_preserves_values_and_shape()
    {
        IReadOnlyList<string?>[] source =
        [
            ["№", "Наименование", "Примечание"],
            ["1", "Бетон \"B25\"", "строка 1\r\nстрока 2"],
            ["2", "", "табуляция\tвнутри"],
        ];
        var parsed = TsvParser.Parse(TsvWriter.Write(source));
        Assert.Equal(3, parsed.Count);
        for (int r = 0; r < source.Length; r++)
        {
            Seq.Equal(source[r].Select(v => v ?? string.Empty), parsed[r]);
        }
    }
}
