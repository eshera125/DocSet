using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Domain.Library;

namespace DocSet.Application.Tests;

public class RecordPasteTests
{
    [Fact]
    public void Visible_order_and_explicit_empty_values_are_preserved_across_undo_redo()
    {
        var table = Documents();
        var hidden = new MaterialDocument { Kind = "Скрытый", Number = "Прежний номер" };
        var first = new MaterialDocument { Kind = "А", Number = "Сохранить" };
        var last = new MaterialDocument { Kind = "Б", Number = "Заменить", SheetCount = 3 };
        table.Load([first, hidden, last]);
        var visible = new[] { table.RowOf(last)!, table.RowOf(first)! };
        var result = table.Paste("\tошибка\r\n\"Строка 1\r\nСтрока 2\"\t5\r\nтретий\t8", visible, ["Kind", "Number", "Sheets"], [new(0, 1)]);

        Assert.Equal(1, result.RowsAdded);
        Assert.Equal(1, result.Invalid);
        Assert.Equal("", last.Number);
        Assert.Equal("ошибка", visible[0]["Sheets"]);
        Assert.Equal(3, last.SheetCount);
        Assert.Equal("Строка 1\r\nСтрока 2", first.Number);
        Assert.Equal("Прежний номер", hidden.Number);
        Assert.Equal("третий", table.Rows[^1].Item.Number);
        Assert.Single(table.ValidateInputs());

        Assert.True(table.Undo());
        Assert.Empty(table.ValidateInputs());
        Assert.Equal(new[] { first, hidden, last }, table.Items);
        Assert.Equal("Заменить", last.Number);
        Assert.Equal("Сохранить", first.Number);
        Assert.True(table.Redo());
        Assert.Single(table.ValidateInputs());
        Assert.Equal("ошибка", visible[0]["Sheets"]);
    }

    [Fact]
    public void Undo_of_replacing_invalid_value_restores_raw_text_and_last_valid_value()
    {
        var table = Documents();
        var document = new MaterialDocument { SheetCount = 3 };
        table.Load([document]);
        var row = Assert.Single(table.Rows);
        row["Sheets"] = "не число";
        table.Paste("8", [row], ["Sheets"], [new(0, 0)]);
        Assert.Equal(8, document.SheetCount);
        Assert.True(table.Undo());
        Assert.Equal(3, document.SheetCount);
        Assert.Equal("не число", row["Sheets"]);
        Assert.Single(table.ValidateInputs());
        Assert.True(table.Redo());
        Assert.Equal(8, document.SheetCount);
        Assert.Empty(table.ValidateInputs());
    }

    private static RecordTable<MaterialDocument> Documents() => new(new([
        RecordField<MaterialDocument>.Text("Kind", "Тип", d => d.Kind, (d, v) => d.Kind = v),
        RecordField<MaterialDocument>.Text("Number", "Номер", d => d.Number, (d, v) => d.Number = v),
        RecordField<MaterialDocument>.Int("Sheets", "Листов", d => d.SheetCount, (d, v) => d.SheetCount = v),
    ]), () => new(), _ => { });
}
