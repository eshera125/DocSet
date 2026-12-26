using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DocSet.Application.Grid;
using DocSet.Desktop.Controls;

namespace DocSet.Desktop.Views;

/// <summary>Что показать в окне полного текста ячейки.</summary>
/// <param name="Title">Заголовок колонки.</param>
/// <param name="Text">Текущее значение.</param>
/// <param name="ReadOnlyReason">Почему только просмотр (null — значение можно править).</param>
public sealed record LongTextRequest(string Title, string Text, string? ReadOnlyReason)
{
    public bool IsReadOnly => ReadOnlyReason is not null;
}

/// <summary>
/// Общий механизм «полный текст ячейки» для всех таблиц DocSet (акты, схемы, справочники): открыть значение текущей
/// ячейки в окне, сохранить правку в строку таблицы — тем же путём, что и ввод в ячейку (проверка, история отмены,
/// пересчёт зависимых колонок), или ничего не менять при отмене. Окно задаётся снаружи (тесты — без окна).
/// </summary>
public static class LongTextEditing
{
    /// <summary>Запрос для ячейки: значение и причина «только просмотр» (колонка вычисляется или запрет правки строки).</summary>
    public static LongTextRequest Request(IGridRow row, GridColumn column, bool viewReadOnly)
    {
        string? reason = !column.IsEditable || viewReadOnly
            ? row.ReadOnlyReason(column.Key) ?? $"«{column.Header}» вычисляется или меняется в другом месте — только просмотр."
            : row.ReadOnlyReason(column.Key);
        return new LongTextRequest(column.Header, row.GetCellText(column.Key), reason);
    }

    /// <summary>
    /// Показать окно и сохранить результат. Возвращает текст отказа (null — сохранено, отменено или без изменений).
    /// show: запрос → новый текст или null (отмена / только просмотр).
    /// </summary>
    public static string? Edit(IGridRow row, GridColumn column, bool viewReadOnly, Func<LongTextRequest, string?> show)
    {
        var request = Request(row, column, viewReadOnly);
        string? result = show(request);
        if (request.IsReadOnly || result is null || string.Equals(result, request.Text, StringComparison.Ordinal))
        {
            return null;
        }

        return row.TrySetCellText(column.Key, result, out var rejection) ? null : rejection;
    }
}

/// <summary>
/// Окно полного текста ячейки (адрес, реквизиты, наименование работ, примечание): многострочное поле с переносом,
/// явные «Сохранить» и «Отмена». Для значений только для чтения — просмотр с причиной и «Закрыть».
/// </summary>
public static class TextEditDialog
{
    /// <summary>Показать текст; null — отмена (или только просмотр).</summary>
    public static string? Show(Window? owner, LongTextRequest request, string? confirmLabel = null)
    {
        bool readOnly = request.IsReadOnly;
        bool canConfirm = !readOnly || confirmLabel is not null;
        var box = new TextBox
        {
            Text = request.Text,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            AcceptsTab = false,
            IsReadOnly = readOnly,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MinHeight = 140,
            Padding = new Thickness(6),
            FontSize = (double)System.Windows.Application.Current.FindResource("FontSizeBase") + 1,
        };
        box.SetResourceReference(Control.BackgroundProperty, readOnly ? "HeaderBrush" : "SurfaceBrush");
        box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var save = new Button { Content = confirmLabel ?? "Сохранить", IsDefault = false, MinWidth = 96, Padding = new Thickness(10, 4, 10, 4), Visibility = canConfirm ? Visibility.Visible : Visibility.Collapsed };
        var cancel = new Button
        {
            Content = canConfirm ? "Отмена" : "Закрыть", IsCancel = true, MinWidth = 96, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0),
        };
        string? hint = confirmLabel is not null ? request.ReadOnlyReason : readOnly
            ? "Только просмотр: " + request.ReadOnlyReason
            : "Ctrl+Enter или Ctrl+S — сохранить. Esc — отмена. Enter — новая строка.";
        save.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        var window = DialogShell.CreateWindow(owner, (readOnly ? "Просмотр — " : "Правка — ") + request.Title, 680, 380);
        window.Content = DialogShell.BuildLayout(request.Title, hint, box, [cancel, save]);
        save.Click += (_, _) => window.DialogResult = true;
        box.PreviewKeyDown += (_, e) =>
        {
            if (!readOnly && Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Enter or Key.S)
            {
                window.DialogResult = true;
                e.Handled = true;
            }
        };
        window.Loaded += (_, _) =>
        {
            box.Focus();
            box.CaretIndex = box.Text.Length;
        };
        return window.ShowDialog() == true && canConfirm ? box.Text : null;
    }
}
