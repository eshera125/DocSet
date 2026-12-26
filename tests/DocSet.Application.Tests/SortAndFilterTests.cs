using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Poc;

namespace DocSet.Application.Tests;

public class ActRowComparerTests
{
    private static ActRow Row(string name, string volume, string start, string status = "Черновик")
    {
        var row = new ActRow { WorkName = name, Status = status };
        row.VolumeText = volume;
        row.StartDateText = start;
        return row;
    }

    [Fact]
    public void Numbers_sort_by_value_with_empty_last_in_both_directions()
    {
        var rows = new[] { Row("a", "10", ""), Row("b", "", ""), Row("c", "9,5", ""), Row("d", "100", "") };
        var asc = rows.Order(new ActRowComparer([new ColumnSort(ColumnKeys.Volume, false)])).Select(r => r.WorkName);
        var desc = rows.Order(new ActRowComparer([new ColumnSort(ColumnKeys.Volume, true)])).Select(r => r.WorkName);
        Seq.Equal(["c", "a", "d", "b"], asc);
        Seq.Equal(["d", "a", "c", "b"], desc);
    }

    [Fact]
    public void Dates_sort_by_value_not_text()
    {
        var rows = new[] { Row("a", "", "02.01.2026"), Row("b", "", "10.12.2025"), Row("c", "", "01.02.2026") };
        var asc = rows.Order(new ActRowComparer([new ColumnSort(ColumnKeys.StartDate, false)])).Select(r => r.WorkName);
        Seq.Equal(["b", "a", "c"], asc);
    }

    [Fact]
    public void Text_sorts_case_insensitive_russian()
    {
        var rows = new[] { Row("ёлка", "", ""), Row("Бетон", "", ""), Row("армирование", "", ""), Row("", "", "") };
        var asc = rows.Order(new ActRowComparer([new ColumnSort(ColumnKeys.WorkName, false)])).Select(r => r.WorkName);
        Seq.Equal(["армирование", "Бетон", "ёлка", ""], asc);
    }

    [Fact]
    public void Status_sorts_in_list_order_and_second_level_applies()
    {
        var rows = new[]
        {
            Row("1", "", "01.01.2026", "Подписан"),
            Row("2", "", "05.01.2026", "Черновик"),
            Row("3", "", "03.01.2026", "Черновик"),
            Row("4", "", "02.01.2026", "Готов"),
        };
        var sorted = rows.Order(new ActRowComparer([new ColumnSort(ColumnKeys.Status, false), new ColumnSort(ColumnKeys.StartDate, true)]))
            .Select(r => r.WorkName);
        Seq.Equal(["2", "3", "4", "1"], sorted);
    }

    [Fact]
    public void Equal_keys_keep_creation_order()
    {
        var rows = Enumerable.Range(0, 50).Select(i => Row($"{i}", "1", "")).ToArray();
        var sorted = Enumerable.Reverse(rows).Order(new ActRowComparer([new ColumnSort(ColumnKeys.Volume, false)]));
        Seq.Equal(rows.Select(r => r.Id), sorted.Select(r => r.Id));
    }
}

public class ActFilterTests
{
    private static readonly List<ActRow> Data = TestDataGenerator.Generate(500, seed: 3);

    private static int Count(ActFilterSet set)
    {
        var predicate = set.BuildPredicate();
        return predicate is null ? Data.Count : Data.Count(r => predicate(r));
    }

    [Fact]
    public void Value_filter_combines_with_other_filters_and_survives_refresh()
    {
        var set = new ActFilterSet();
        var value = set.ValuesByColumn[ColumnKeys.Status];
        value.RefreshValues(Data);
        value.SetAll(false);
        Assert.Equal(0, Count(set));
        value.SetAll(true);
        Assert.Null(set.BuildPredicate());
        var draft = value.Items.Single(x => x.Value == "Черновик");
        draft.IsChecked = false;
        ((TextFilter)set.ByColumn[ColumnKeys.WorkName]).Text = "бетон";
        Assert.Equal(Data.Count(r => r.Status != "Черновик" && r.WorkName.Contains("бетон", StringComparison.OrdinalIgnoreCase)), Count(set));
        value.RefreshValues(Data);
        Assert.False(value.Items.Single(x => x.Value == "Черновик").IsChecked);
        set.ClearAll();
        Assert.Null(set.BuildPredicate());
    }

    [Fact]
    public void No_filters_means_no_predicate()
    {
        Assert.Null(new ActFilterSet().BuildPredicate());
    }

    [Fact]
    public void Text_contains_and_exact()
    {
        var set = new ActFilterSet();
        var filter = (TextFilter)set.ByColumn[ColumnKeys.WorkName];
        filter.Text = "БЕТОН";
        Assert.Equal(Data.Count(r => r.WorkName.Contains("бетон", StringComparison.OrdinalIgnoreCase)), Count(set));

        filter.Exact = true;
        filter.Text = "штукатурка стен";
        Assert.Equal(Data.Count(r => r.WorkName == "Штукатурка стен"), Count(set));
    }

    [Fact]
    public void Choice_number_and_date_ranges_combine()
    {
        var set = new ActFilterSet();
        ((ChoiceFilter)set.ByColumn[ColumnKeys.Status]).Only("Готов");
        var volume = (NumberFilter)set.ByColumn[ColumnKeys.Volume];
        volume.MinText = "10";
        volume.MaxText = "500,5";
        var date = (DateFilter)set.ByColumn[ColumnKeys.StartDate];
        date.FromText = "01.03.2026";
        date.ToText = "30.06.2026";

        int expected = Data.Count(r => r.Status == "Готов" && r.Volume >= 10 && r.Volume <= 500.5m
                                       && r.StartDate >= new DateTime(2026, 3, 1) && r.StartDate <= new DateTime(2026, 6, 30));
        Assert.Equal(expected, Count(set));
        Assert.Equal(3, set.ActiveCount);
    }

    [Fact]
    public void Invalid_number_in_filter_is_reported_and_ignored()
    {
        var set = new ActFilterSet();
        var volume = (NumberFilter)set.ByColumn[ColumnKeys.Volume];
        volume.MinText = "abc";
        Assert.NotNull(volume.Error);
        Assert.False(volume.IsActive);
        Assert.Equal(Data.Count, Count(set));
    }

    [Fact]
    public void Bool_filter_and_quick_search()
    {
        var set = new ActFilterSet();
        ((BoolFilter)set.ByColumn[ColumnKeys.IsSelected]).ModeIndex = 1;
        Assert.Equal(Data.Count(r => r.IsSelected), Count(set));

        set.ClearAll();
        set.QuickSearch = "паркинг";
        Assert.Equal(Data.Count(r => r.Location.Contains("Паркинг", StringComparison.OrdinalIgnoreCase)), Count(set));
    }

    [Fact]
    public void Clear_all_raises_a_single_change()
    {
        var set = new ActFilterSet();
        ((TextFilter)set.ByColumn[ColumnKeys.Note]).Text = "x";
        ((ChoiceFilter)set.ByColumn[ColumnKeys.Status]).Only("Готов");
        int raised = 0;
        set.Changed += (_, _) => raised++;
        set.ClearAll();
        Assert.Equal(1, raised);
        Assert.False(set.IsAnyActive);
    }
}

public class TestDataGeneratorTests
{
    [Fact]
    public void Same_seed_gives_same_data()
    {
        var a = TestDataGenerator.Generate(200, seed: 11);
        var b = TestDataGenerator.Generate(200, seed: 11);
        for (int i = 0; i < 200; i++)
        {
            foreach (var column in ActColumns.All)
            {
                Assert.Equal(a[i].GetCellText(column.Key), b[i].GetCellText(column.Key));
            }
        }
    }

    [Fact]
    public void Ten_thousand_rows_have_a_few_intentional_errors()
    {
        var rows = TestDataGenerator.Generate(10_000);
        Assert.Equal(10_000, rows.Count);
        int errors = rows.Count(r => r.HasErrors);
        Assert.InRange(errors, 50, 200);
    }
}
