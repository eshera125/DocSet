using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DocSet.Application.Recognition;
using DocSet.Desktop.Views;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal sealed class AiComparisonGrid
{
    private sealed class Row(AiTestRow row)
    {
        public string Label => row.Label;
        public Requisite? Field => row.Field;
        public string? Reference { get; set; } = row.Reference;
        public IReadOnlyList<AiTestCell> Cells => row.Cells;
    }

    private readonly DataGridTextColumn _reference = new()
    {
        Header = "Эталон", Width = 170, Binding = new Binding(nameof(Row.Reference)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
    };

    public DataGrid Control { get; } = FileCenterUi.Table("Сравнение моделей");

    public AiComparisonGrid()
    {
        Control.IsReadOnly = false;
        Control.CanUserSortColumns = Control.CanUserReorderColumns = false;
        Control.SelectionUnit = DataGridSelectionUnit.Cell;
        Control.ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader;
        Control.BeginningEdit += (_, args) =>
        {
            if (args.Row.Item is not Row { Field: not null }) args.Cancel = true;
        };
        Render(null);
    }

    public Dictionary<Requisite, string> ReadReference()
    {
        Control.CommitEdit(DataGridEditingUnit.Cell, true);
        Control.CommitEdit(DataGridEditingUnit.Row, true);
        return Control.Items.OfType<Row>().Where(row => row.Field is not null && !string.IsNullOrWhiteSpace(row.Reference))
            .ToDictionary(row => row.Field!.Value, row => row.Field == Requisite.Number ? row.Reference! : row.Reference!.Trim());
    }

    public void Render(AiTestCase? test)
    {
        Control.ItemsSource = null;
        Control.Columns.Clear();
        FileCenterUi.Column(Control, "Реквизит", nameof(Row.Label), 166);
        Control.Columns[0].IsReadOnly = true;
        Control.Columns.Add(_reference);
        Control.FrozenColumnCount = 2;
        if (test is null) return;

        for (int i = 0; i < test.Runs.Count; i++)
        {
            var run = test.Runs[i];
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding($"Cells[{i}].Detail")));
            var differs = new DataTrigger { Binding = new Binding($"Cells[{i}].Different"), Value = true };
            differs.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
            differs.Setters.Add(new Setter(TextBlock.BackgroundProperty, new DynamicResourceExtension(SystemColors.InfoBrushKey)));
            differs.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(SystemColors.InfoTextBrushKey)));
            style.Triggers.Add(differs);
            string mode = run.Mode == CloudRecognitionMode.DirectVision ? "Direct Vision" : "OCR + Vision";
            string output = run.Output == CloudOutputFormat.JsonSchema ? "JSON Schema" : "JSON Object";
            string heading = $"{run.Model}\n{run.Provider} · {mode}\n{run.At.ToLocalTime():dd.MM HH:mm:ss}";
            var header = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap,
                ToolTip = $"{output}\nМаршрут: {run.Route ?? "профиль"}\nОтвет: {run.ReturnedModel ?? "—"}" };
            Control.Columns.Add(new DataGridTextColumn { Header = header, ElementStyle = style,
                Binding = new Binding($"Cells[{i}].Text"), Width = 205, IsReadOnly = true });
        }
        Control.ItemsSource = AiTestComparison.Rows(test).Select(row => new Row(row)).ToArray();
    }
}
