using DocSet.Application.Acts;
using DocSet.Application.Poc;

namespace DocSet.Application.Tests;

public class ActRowTests
{
    [Fact]
    public void Invalid_number_keeps_text_and_reports_error()
    {
        var row = new ActRow { WorkName = "Работа" };
        row.VolumeText = "двенадцать";
        Assert.Equal("двенадцать", row.VolumeText);
        Assert.Null(row.Volume);
        Assert.NotNull(row.VolumeError);
        Assert.True(row.HasErrors);

        row.VolumeText = "12,50";
        Assert.Equal(12.5m, row.Volume);
        Assert.Equal("12,5", row.VolumeText);
        Assert.Null(row.VolumeError);
        Assert.False(row.HasErrors);
    }

    [Fact]
    public void Negative_volume_is_an_error()
    {
        var row = new ActRow { WorkName = "Работа", VolumeText = "-1" };
        Assert.Equal(-1m, row.Volume);
        Assert.NotNull(row.VolumeError);
    }

    [Fact]
    public void Required_work_name()
    {
        var row = new ActRow();
        Assert.NotNull(row.WorkNameError);
        row.WorkName = "Устройство стяжки";
        Assert.Null(row.WorkNameError);
        row.WorkName = "   ";
        Assert.NotNull(row.WorkNameError);
    }

    [Fact]
    public void End_before_start_is_an_error_on_end_date()
    {
        var row = new ActRow { WorkName = "Работа" };
        row.StartDateText = "10.03.2026";
        row.EndDateText = "01.03.2026";
        Assert.NotNull(row.EndDateError);
        Assert.Null(row.StartDateError);

        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        row.StartDateText = "01.03.2026";
        Assert.Null(row.EndDateError);
        Assert.Contains(nameof(ActRow.EndDateError), changed);
    }

    [Fact]
    public void Invalid_date_keeps_text()
    {
        var row = new ActRow { StartDateText = "31.02.2026" };
        Assert.Equal("31.02.2026", row.StartDateText);
        Assert.Null(row.StartDate);
        Assert.NotNull(row.StartDateError);
    }

    [Fact]
    public void Choice_columns_reject_unknown_values()
    {
        var row = new ActRow();
        Assert.False(row.TrySetCellText(ColumnKeys.Status, "Утверждён", out var rejection));
        Assert.NotNull(rejection);
        Assert.Equal(ActRow.DefaultStatus, row.Status);
        Assert.True(row.TrySetCellText(ColumnKeys.ActKind, "аоср", out _));
        Assert.Equal("АОСР", row.ActKind);
    }

    [Fact]
    public void Every_column_round_trips_through_text()
    {
        var row = TestDataGenerator.Generate(1)[0];
        var copy = new ActRow();
        foreach (var column in ActColumns.All.Where(c => c.IsEditable))
        {
            Assert.True(copy.TrySetCellText(column.Key, row.GetCellText(column.Key), out var rejection), rejection);
            Assert.Equal(row.GetCellText(column.Key), copy.GetCellText(column.Key));
        }

        // Вычисляемые колонки («№ акта», «РД») совпадают, потому что совпадают исходные значения.
        foreach (var column in ActColumns.All)
        {
            Assert.Equal(row.GetCellText(column.Key), copy.GetCellText(column.Key));
        }
    }

    [Fact]
    public void Computed_columns_are_read_only_and_follow_source_fields()
    {
        var row = new ActRow(new DocSet.Domain.Acts.Act(), new ActRowContext(["", "Суффикс акта", "-", "Номер акта"], ids => string.Empty))
        {
            Suffix = "КАН",
            NumberText = "2",
        };
        Assert.Equal("КАН-2", row.FinalNumber);
        Assert.False(row.TrySetCellText(ColumnKeys.FinalNumber, "X", out var rejection));
        Assert.NotNull(rejection);
        Assert.Equal("КАН-2", row.FinalNumber);
    }

    [Fact]
    public void Edits_write_to_domain_act_and_mark_row_dirty()
    {
        var act = new DocSet.Domain.Acts.Act();
        var row = new ActRow(act);
        Assert.False(row.IsDirty);
        row.WorkName = "Монтаж";
        row.ActDateText = "21.07.2026";
        row.Status = "Подписан";
        Assert.True(row.IsDirty);
        Assert.Equal("Монтаж", act.WorkName);
        Assert.Equal(new DateOnly(2026, 7, 21), act.ActDate);
        Assert.Equal(DocSet.Domain.Acts.ActStatus.Signed, act.Status);

        row.IsDirty = false;
        row.WorkName = "Монтаж";
        Assert.False(row.IsDirty);
    }

    [Fact]
    public void Clone_copies_business_values_resets_number_status_and_selection()
    {
        var row = TestDataGenerator.Generate(1)[0];
        row.VolumeText = "ошибка";
        row.IsSelected = true;
        row.Status = "Подписан";
        var clone = row.Clone();
        Assert.NotEqual(row.Id, clone.Id);
        Assert.NotEqual(row.ActId, clone.ActId);
        Assert.Null(clone.EditSink);
        // Утверждённые правила Foundation D (D.2): пустой номер, статус Черновик, сброс служебной отметки, сохранение дат и рабочих полей.
        Assert.Equal(string.Empty, clone.FinalNumber);
        Assert.Equal(string.Empty, clone.NumberText);
        Assert.Equal(string.Empty, clone.Suffix);
        Assert.Equal("Черновик", clone.Status);
        Assert.False(clone.IsSelected);
        Assert.Equal(row.StartDateText, clone.StartDateText);
        Assert.Equal(row.EndDateText, clone.EndDateText);
        Assert.Equal(row.ActDateText, clone.ActDateText);
        Assert.Equal(row.WorkName, clone.WorkName);
        Assert.Equal(row.VolumeText, clone.VolumeText);
        Assert.NotNull(clone.VolumeError);
    }

    [Fact]
    public void Unknown_column_throws()
    {
        var row = new ActRow();
        Assert.Throws<ArgumentException>(() => row.GetCellText("Nope"));
    }
}
