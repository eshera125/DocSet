using DocSet.Application.Grid;

namespace DocSet.Application.Acts;

/// <summary>Ключи колонок таблицы «Акты». Совпадают с SortMemberPath колонок DataGrid.</summary>
public static class ColumnKeys
{
    public const string IsSelected = nameof(IsSelected);
    public const string FinalNumber = nameof(FinalNumber);
    public const string Number = nameof(Number);
    public const string Suffix = nameof(Suffix);
    public const string ActKind = nameof(ActKind);
    public const string WorkName = nameof(WorkName);
    public const string Location = nameof(Location);
    public const string Level = nameof(Level);
    public const string Axes = nameof(Axes);
    public const string Unit = nameof(Unit);
    public const string Volume = nameof(Volume);
    public const string StartDate = nameof(StartDate);
    public const string EndDate = nameof(EndDate);
    public const string ActDate = nameof(ActDate);
    public const string Status = nameof(Status);
    public const string DesignDoc = nameof(DesignDoc);
    public const string Note = nameof(Note);
}

/// <summary>Колонки таблицы «Акты» в порядке по умолчанию. «№» и «РД» вычисляются и в таблице не редактируются.</summary>
public static class ActColumns
{
    public static IReadOnlyList<GridColumn> All => Set.All;

    /// <summary>Быстрый поиск — по текстовым колонкам (без флажка и дат).</summary>
    public static GridColumnSet Set { get; } = new(
    [
        new GridColumn(ColumnKeys.IsSelected, "Выбрано", CellKind.Bool),
        new GridColumn(ColumnKeys.FinalNumber, "№ акта (итог)", CellKind.Text, IsEditable: false),
        new GridColumn(ColumnKeys.Suffix, "Суффикс / система", CellKind.Text),
        new GridColumn(ColumnKeys.Number, "Порядковый №", CellKind.Integer),
        new GridColumn(ColumnKeys.ActKind, "Вид акта", CellKind.Choice, Choices: ActRow.ActKinds),
        new GridColumn(ColumnKeys.WorkName, "Наименование работ", CellKind.Text),
        new GridColumn(ColumnKeys.Location, "Помещение/участок", CellKind.Text),
        new GridColumn(ColumnKeys.Level, "Отм./этаж", CellKind.Text),
        new GridColumn(ColumnKeys.Unit, "Ед. изм.", CellKind.Text),
        new GridColumn(ColumnKeys.Volume, "Объём", CellKind.Number),
        new GridColumn(ColumnKeys.StartDate, "Дата начала", CellKind.Date),
        new GridColumn(ColumnKeys.EndDate, "Дата окончания", CellKind.Date),
        new GridColumn(ColumnKeys.Status, "Статус", CellKind.Choice, Choices: ActRow.Statuses),
        new GridColumn(ColumnKeys.ActDate, "Дата акта", CellKind.Date),
        new GridColumn(ColumnKeys.Axes, "В осях", CellKind.Text),
        new GridColumn(ColumnKeys.DesignDoc, "РД", CellKind.Text, IsEditable: false),
        new GridColumn(ColumnKeys.Note, "Примечание", CellKind.Text),
    ],
    [ColumnKeys.FinalNumber, ColumnKeys.Number, ColumnKeys.Suffix, ColumnKeys.ActKind, ColumnKeys.WorkName, ColumnKeys.Location, ColumnKeys.Level,
        ColumnKeys.Axes, ColumnKeys.Unit, ColumnKeys.Status, ColumnKeys.DesignDoc, ColumnKeys.Note]);

    public static GridColumn Get(string key) => Set.Get(key);

    public static bool TryGet(string key, out GridColumn column) => Set.TryGet(key, out column);
}
