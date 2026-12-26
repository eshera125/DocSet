using DocSet.Application.Grid;

namespace DocSet.Application.Tests;

public class CellValueParsersTests
{
    [Theory]
    [InlineData("12,5", 12.5)]
    [InlineData("12.5", 12.5)]
    [InlineData("1 234,5", 1234.5)]
    [InlineData("1 234,5", 1234.5)]
    [InlineData("1,234.5", 1234.5)]
    [InlineData("1.234,5", 1234.5)]
    [InlineData("-3", -3)]
    [InlineData(" 7 ", 7)]
    public void Decimal_accepts_russian_and_excel_forms(string text, double expected)
    {
        Assert.True(CellValueParsers.TryParseDecimal(text, out var value, out var error));
        Assert.Null(error);
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Decimal_empty_is_null(string? text)
    {
        Assert.True(CellValueParsers.TryParseDecimal(text, out var value, out _));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12,5 м3")]
    [InlineData("1..2")]
    public void Decimal_rejects_garbage_with_message(string text)
    {
        Assert.False(CellValueParsers.TryParseDecimal(text, out var value, out var error));
        Assert.Null(value);
        Assert.Contains("не число", error);
    }

    [Theory]
    [InlineData("01.02.2026", 2026, 2, 1)]
    [InlineData("1.2.2026", 2026, 2, 1)]
    [InlineData("01.02.26", 2026, 2, 1)]
    [InlineData("01022026", 2026, 2, 1)]
    [InlineData("010226", 2026, 2, 1)]
    [InlineData("2026-02-01", 2026, 2, 1)]
    [InlineData("01.02.2026 0:00:00", 2026, 2, 1)]
    [InlineData("46054", 2026, 2, 1)]
    public void Date_accepts_common_forms(string text, int y, int m, int d)
    {
        Assert.True(CellValueParsers.TryParseDate(text, out var value, out var error), error);
        Assert.Equal(new DateTime(y, m, d), value);
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("0102")]
    public void Date_without_year_uses_current_year(string text)
    {
        var today = new DateTime(2027, 6, 15);
        Assert.True(CellValueParsers.TryParseDate(text, out var value, out _, today));
        Assert.Equal(new DateTime(2027, 2, 1), value);
    }

    [Theory]
    [InlineData("32.01.2026")]
    [InlineData("31.02.2026")]
    [InlineData("вчера")]
    [InlineData("12345678901")]
    [InlineData("01.01.1800")]
    public void Date_rejects_invalid(string text)
    {
        Assert.False(CellValueParsers.TryParseDate(text, out var value, out var error));
        Assert.Null(value);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("да", true)]
    [InlineData("Да", true)]
    [InlineData("1", true)]
    [InlineData("ИСТИНА", true)]
    [InlineData("TRUE", true)]
    [InlineData("x", true)]
    [InlineData("нет", false)]
    [InlineData("0", false)]
    [InlineData("ЛОЖЬ", false)]
    [InlineData("", false)]
    public void Bool_accepts_words(string text, bool expected)
    {
        Assert.True(CellValueParsers.TryParseBool(text, out bool value, out _));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Bool_rejects_unknown()
    {
        Assert.False(CellValueParsers.TryParseBool("может быть", out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Choice_is_case_insensitive_and_normalized()
    {
        string[] choices = ["Черновик", "Готов"];
        Assert.True(CellValueParsers.TryParseChoice(" готов ", choices, out var value, out _));
        Assert.Equal("Готов", value);
        Assert.False(CellValueParsers.TryParseChoice("Утверждён", choices, out _, out var error));
        Assert.Contains("нет в списке", error);
    }

    [Fact]
    public void Formatting_is_russian()
    {
        Assert.Equal("1234,5", CellValueParsers.FormatDecimal(1234.5m));
        Assert.Equal("0,1235", CellValueParsers.FormatDecimal(0.12345m));
        Assert.Equal("05.03.2026", CellValueParsers.FormatDate(new DateTime(2026, 3, 5)));
        Assert.Equal("да", CellValueParsers.FormatBool(true));
        Assert.Equal(string.Empty, CellValueParsers.FormatDecimal(null));
    }
}
