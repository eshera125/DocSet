using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Desktop.Bench;

/// <summary>
/// 1D, второй пакет пользовательских исправлений: 17 шагов проверки владельца в реальном окне, двумя процессами.
/// Проверяется то, что видит пользователь: текст ячеек DataGrid, настоящее окно полного текста, настоящее сообщение
/// окна WM_MOUSEHWHEEL (как от тачпада / MX Master), положение курсора в полях поиска, текст «Приложений» в DOCX.
/// Данные вымышленные.
/// </summary>
internal sealed partial class SliceBenchRunner
{
    private const string Pass2Object = "Объект 1D пакет 2";
    private string Pass2Marker => Path.Combine(options.Workspace, "pass2.txt");

    private async Task Pass2EditAsync()
    {
        shell.CloseObjectCommand.Execute(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string dir in new[] { Path.Combine(options.Workspace, Pass2Object), Path.Combine(options.Workspace, "_library") })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        window.WindowState = WindowState.Normal;
        window.Width = 960;
        window.Height = 1000;
        shell.CreateObject(Pass2Object, "г. Тест, ул. Вторая, д. 2");
        await Idle();
        var data = Acts.Data!;
        shell.Card!.SheetCountInAppendix = true;
        string files = Path.Combine(options.Workspace, "исходные файлы");
        Directory.CreateDirectory(files);

        // 1. Длинная ячейка: настоящее окно полного текста → изменить → «Сохранить» → видно в таблице.
        shell.Section = ShellSection.Organizations;
        await Idle();
        var orgGrid = (RecordGridViewModel<Domain.Objects.Organization>)shell.Organizations!.Grid;
        orgGrid.AddRowCommand.Execute(null);
        await Idle();
        var org = orgGrid.Table.Rows.Last();
        org["Name"] = "ООО «Длинные реквизиты»";
        var orgView = Grid(orgGrid);
        orgView.Table.FocusCell(org, "Requisites");
        await Idle();
        string requisites = "ОГРН 1027700000000, ИНН 7701000000, КПП 770101001,\nг. Тест, ул. Очень Длинная, д. 100, корп. 2, стр. 3, офис 405,\nСРО «Объединение строителей» № СРО-С-000-01012010";
        AutoAnswerDialog("Правка — ", requisites);
        orgView.Table.ShowFullText();
        await Idle();
        string cell = CellText(orgView, org, "Requisites");
        Check("1. Длинная ячейка: окно → правка → «Сохранить» → значение в таблице и модели", org.Item.Requisites == requisites && cell == requisites, cell.Replace("\n", " ⏎ ", StringComparison.Ordinal));
        AutoAnswerDialog("Правка — ", "НЕ ДОЛЖНО СОХРАНИТЬСЯ", cancel: true);
        orgView.Table.ShowFullText();
        await Idle();
        Check("1*. «Отмена» не меняет данные", org.Item.Requisites == requisites, org.Item.Requisites.Length.ToString(CultureInfo.InvariantCulture));
        await Shot("p2-01-длинный-текст.png");

        // 4. Поля поиска: курсор у левого края, рядом с подсказкой (во всех видимых полях поиска окна).
        var carets = ExcelGridController.FindVisualChildren<TextBox>(window)
            .Where(t => t.IsVisible && ReferenceEquals(t.Style, window.TryFindResource("SearchBox")))
            .Select(t => t.GetRectFromCharacterIndex(0).X).ToList();
        Check("4. Поля поиска: курсор слева (≈ 29 px, как подсказка)", carets.Count > 0 && carets.All(x => x is >= 24 and <= 34), string.Join(", ", carets.Select(x => x.ToString("0", CultureInfo.InvariantCulture))));

        // 3. РД: PDF → строка сразу показывает файл, «Открыть» доступна; убрать файл — тоже сразу.
        shell.Section = ShellSection.Design;
        await Idle();
        var rdGrid = (RecordGridViewModel<DesignDocument>)shell.Design!.Grid;
        var rd = data.Design.Add(new DesignDocument { ObjectId = data.Catalog.Site.Id, Code = "П2-ЭОМ", Section = "Электроосвещение", Sheets = "1-3" });
        var rdView = Grid(rdGrid);
        rdView.Table.FocusCell(rd, "Section");
        await Idle();
        string rdPdf = Path.Combine(files, "П2-ЭОМ.pdf");
        File.WriteAllText(rdPdf, "РД");
        bool openBefore = shell.Design.OpenFileCommand!.CanExecute(null);
        shell.Design.AttachFileTo!(rdPdf);
        await Idle();
        string rdFile = CellText(rdView, rd, "File");
        string rdState = CellText(rdView, rd, "FileState");
        Check("3. РД: после выбора PDF строка обновилась сразу, «Открыть» доступна", !openBefore && rdFile == "П2-ЭОМ.pdf" && rdState == "есть" && shell.Design.OpenFileCommand.CanExecute(null), $"{rdFile} · {rdState}");
        await Shot("p2-03-рд-файл.png");

        // 2. Горизонтальная прокрутка: настоящее WM_MOUSEHWHEEL над широкой таблицей.
        var dataGrid = rdView.Table.Grid;
        var viewer = HorizontalScrolling.FindHorizontalScroller(ExcelGridController.FindVisualChildren<DataGridCell>(dataGrid).First());
        if (viewer is null)
        {
            Check("2. Горизонтальная прокрутка", false, "у таблицы РД нет горизонтальной прокрутки при ширине окна 960");
        }
        else
        {
            var selected = rdGrid.Current;
            double v0 = viewer.VerticalOffset;
            var point = dataGrid.PointToScreen(new Point(Math.Min(300, dataGrid.ActualWidth / 2), 60));
            var hwnd = new WindowInteropHelper(window).Handle;
            SendMessage(hwnd, HorizontalScrolling.WmMouseHWheel, new IntPtr((long)(ushort)240 << 16), PackPoint(point));
            await Idle();
            double right = viewer.HorizontalOffset;
            SendMessage(hwnd, HorizontalScrolling.WmMouseHWheel, new IntPtr((long)unchecked((ushort)(short)-120) << 16), PackPoint(point));
            await Idle();
            double back = viewer.HorizontalOffset;
            Check("2. Горизонтальное колесо / жест тачпада (WM_MOUSEHWHEEL): таблица листается, вертикаль и выбор не меняются",
                right > 100 && back < right && Math.Abs(viewer.VerticalOffset - v0) < 0.5 && ReferenceEquals(selected, rdGrid.Current),
                $"вправо {right:0} px, затем {back:0} px; ширина прокрутки {viewer.ScrollableWidth:0}");
        }

        // 7–9. Материал на объекте, общие документы карточки, исключение одного на объекте, документ партии.
        shell.Section = ShellSection.Materials;
        await Idle();
        var m = shell.Materials;
        m.ConfirmAction = _ => true;
        m.IsLibraryMode = true;
        m.NewCardName = "Выключатель Etika";
        m.CreateCardCommand.Execute(null);
        m.NewCardName = "Розетка только в библиотеке";
        m.CreateCardCommand.Execute(null);
        var card = data.Catalog.Materials.Single(c => c.Name == "Выключатель Etika");
        data.SelectCard(card);
        var decl = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Декларация о соответствии", Number = "ЕАЭС N RU Д-П2", DateText = "01.02.2026", SheetCount = 4 }).Item;
        var passport = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "б/н", DateText = "б/д", SheetCount = 2 }).Item;
        var oldCert = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат соответствия", Number = "СТАРЫЙ-1", SheetCount = 1 }).Item;
        m.IsLibraryMode = false;
        await Idle();
        m.SelectedCandidate = m.Candidates.First(c => c.Value.Id == card.Id);
        m.AddFromLibraryCommand.Execute(null);
        await Idle();
        var om = m.ObjectMaterials!.Table.Rows.Single(r => r.Item.MaterialId == card.Id);
        var matView = Grid(m.ObjectMaterials);
        matView.Table.FocusCell(om, "DisplayName");
        await Idle();
        var docsView = Grid(m.ObjectDocuments!);
        var oldRow = m.ObjectDocuments!.Table.RowOf(oldCert)!;
        Check("7. Материал из общей библиотеки на объекте: видны все общие документы карточки", m.ObjectDocuments.Table.Rows.Count == 3, string.Join("; ", m.ObjectDocuments.Table.Rows.Select(r => r["Kind"])));
        oldRow["UsedOnObject"] = "нет";
        await Idle();
        Check("8. Общий документ исключён только на этом объекте (в библиотеке остался)", om.Item.ExcludedDocumentIds.Contains(oldCert.Id) && card.Documents.Contains(oldCert) && oldRow["UsedOnObject"] == "нет",
            CellText(matView, om, "Docs"));
        m.ObjectDocuments.AddRowCommand.Execute(null);
        await Idle();
        var batch = m.ObjectDocuments.Table.Rows.Single(r => r.Item.Scope == MaterialDocumentScope.Object);
        batch["Kind"] = "Паспорт партии";
        batch["Number"] = "ПП-2";
        batch["Sheets"] = "3";
        m.ObjectDocuments.SelectRow(batch, "Kind");
        await Idle();

        // 5. Файл документа материала: «Файл на диске» в таблице — сразу.
        string batchPdf = Path.Combine(files, "Паспорт партии ПП-2.pdf");
        using (var pdfBuilder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder())
        {
            pdfBuilder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            File.WriteAllBytes(batchPdf, pdfBuilder.Build());
        }
        string before = CellText(docsView, batch, "FileState");
        await m.AttachFileFromDiskAsync(batchPdf, batch.Item);
        await Idle();
        string after = CellText(docsView, batch, "FileState");
        Check("5. Файл документа материала: статус в таблице обновился сразу (без повторного открытия)", before == "нет файла" && after == "есть" && CellText(docsView, batch, "File") == "Паспорт партии ПП-2.pdf",
            $"{before} → {after}; сводка материала: {CellText(matView, om, "Docs")}");

        // 6. Отметка «Требует внимания».
        var passportRow = m.ObjectDocuments.Table.RowOf(passport)!;
        passportRow["Attention"] = "! Требует внимания";
        passportRow["AttentionNote"] = "запросить паспорт новой версии";
        await Idle();
        string attentionCell = CellText(docsView, passportRow, "Attention");
        var passportContainer = (DataGridRow?)docsView.Table.Grid.ItemContainerGenerator.ContainerFromItem(passportRow);
        string tip = passportContainer?.ToolTip as string ?? "—";
        var background = (passportContainer?.Background as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "—";
        Check("6. Отметка «Требует внимания»: текст в ячейке, подсветка и подсказка строки", passportRow.IsMarked && attentionCell == "! Требует внимания"
                && tip == "Требует внимания: запросить паспорт новой версии" && background == ((System.Windows.Media.SolidColorBrush)window.FindResource("WarningSoftBrush")).Color.ToString(),
            $"ячейка «{attentionCell}»; подсказка «{tip}»; фон {background}");
        await Shot("p2-05-документы-материала.png");

        // 10–13. АОСР: только материалы объекта, исключённый документ не предлагается, выбор подмножества для акта.
        shell.Section = ShellSection.Acts;
        await Idle();
        Acts.AddRowCommand.Execute(null);
        await Idle();
        var act = Acts.CurrentRow!;
        var editor = Acts.ActEditor!;
        editor.Row!.WorkName = "Монтаж выключателей";
        editor.MaterialPicker.SearchText = string.Empty;
        editor.MaterialPicker.Refresh();
        var offered = editor.MaterialPicker.Results.Select(r => r.Text).ToList();
        Check("10–11. АОСР создан; в выборе — только материалы объекта", offered.SequenceEqual([data.Catalog.ObjectNameOf(om.Item)]), string.Join("; ", offered));
        editor.AddMaterial(om.Item.Id);
        var item = editor.Materials.Single();
        var offeredDocs = item.Documents.Select(d => d.DocumentId).ToList();
        Check("12. Документ, исключённый на объекте, в АОСР не предлагается; объектный — есть", !offeredDocs.Contains(oldCert.Id) && offeredDocs.Contains(batch.Item.Id) && offeredDocs.Count == 3,
            string.Join("; ", item.Documents.Select(d => (d.NeedsAttention ? "! " : string.Empty) + d.Text)));
        item.Documents.Single(d => d.DocumentId == batch.Item.Id).IsIncluded = false;
        Check("13. Подмножество документов для акта", act.Act.Materials[0].DocumentIds.SetEquals([decl.Id, passport.Id]), item.Summary);
        var scheme = data.Schemes.Editor.AddRow();
        scheme.Number = "1-ЭОМ";
        scheme.Title = "Расположение выключателей";
        scheme.DateText = "05.10.2026";
        scheme.SheetsText = "2";
        editor.AddSupporting(scheme.Document.Id);
        Check("Сохранено", Acts.Save(), Acts.StatusMessage);
        await CaptureEditorTabsAsync("p2-7");

        // 14–15. Сформировать АОСР: число листов в «Приложениях».
        Acts.GenerateCurrent();
        var outcome = Acts.LastGeneration;
        var lines = outcome is null ? [] : DocSet.Documents.Diagnostics.DocxSnapshot.Load(outcome.FullPath).TextLines;
        string declText = AosrProjection.MaterialDocumentText(decl);
        string passportText = AosrProjection.MaterialDocumentText(passport);
        Check("14–15. АОСР сформирован; в «Приложениях» — число листов схемы и каждого документа материала",
            lines.Any(l => l.Contains("1-ЭОМ", StringComparison.Ordinal) && l.Contains("на 2л.", StringComparison.Ordinal))
            && lines.Any(l => l.Contains(declText + " на 4л.", StringComparison.Ordinal))
            && lines.Any(l => l.Contains(passportText + " на 2л.", StringComparison.Ordinal)),
            string.Join(" | ", lines.Where(l => l.Contains(" на ", StringComparison.Ordinal) && l.Contains("л.", StringComparison.Ordinal))));

        File.WriteAllText(Pass2Marker, string.Join("\n", act.ActId.ToString("D"), oldCert.Id.ToString("D"), passport.Id.ToString("D"), rd.Item.Id.ToString("D"), batch.Item.Id.ToString("D")));
        shell.Section = ShellSection.Materials;
        await Shot("p2-08-материалы-после-сохранения.png");
    }

    private async Task Pass2VerifyAsync()
    {
        // 16–17. Новый процесс: всё состояние на месте.
        OpenLastObject();
        await Idle();
        var ids = File.ReadAllLines(Pass2Marker).Select(Guid.Parse).ToArray();
        var (actId, oldCertId, passportId, rdId, batchId) = (ids[0], ids[1], ids[2], ids[3], ids[4]);
        var catalog = Acts.Session!.Catalog;
        Check("16. Открыт тот же объект после перезапуска", catalog.Site.Name == Pass2Object, catalog.Site.Name);
        var om = catalog.ObjectMaterials.Single();
        var passport = catalog.AllDocumentsOf(om).Single(d => d.Id == passportId);
        var batch = om.Documents.Single(d => d.Id == batchId);
        var act = Acts.Editor.Rows.Single(r => r.ActId == actId).Act;
        var org = catalog.Organizations.Single(o => o.Name == "ООО «Длинные реквизиты»");
        Check("17. Сохранено: исключение на объекте, отметка, файл, подмножество акта, длинный текст, РД PDF, число листов",
            om.ExcludedDocumentIds.SetEquals([oldCertId]) && passport.NeedsAttention && passport.AttentionNote == "запросить паспорт новой версии"
            && batch.FilePath is not null && batch.SheetCount == 3 && act.Materials[0].DocumentIds.Count == 2 && !act.Materials[0].DocumentIds.Contains(oldCertId)
            && org.Requisites.Contains("СРО-С-000-01012010", StringComparison.Ordinal) && catalog.DesignDocument(rdId)?.FilePath is not null
            && catalog.Site.Settings.SheetCountInAppendix,
            $"исключено {om.ExcludedDocumentIds.Count}; отметка {passport.NeedsAttention}; документов в акте {act.Materials[0].DocumentIds.Count}");

        shell.Section = ShellSection.Materials;
        await Idle();
        var m = shell.Materials;
        var row = m.ObjectMaterials!.Table.Rows.Single();
        Grid(m.ObjectMaterials).Table.FocusCell(row, "DisplayName");
        await Idle();
        var docsView = Grid(m.ObjectDocuments!);
        var passportRow = m.ObjectDocuments!.Table.RowOf(passport)!;
        Check("17*. После перезапуска в таблице: отметка и «Используется на объекте»",
            CellText(docsView, passportRow, "Attention") == "! Требует внимания" && m.ObjectDocuments.Table.Rows.Single(r => r.Item.Id == oldCertId)["UsedOnObject"] == "нет",
            CellText(docsView, passportRow, "Attention"));
        await Shot("p2-90-после-перезапуска.png");
    }

    /// <summary>Таблица раздела в окне (RecordGridView с этой моделью).</summary>
    private RecordGridView Grid(object model)
        => ExcelGridController.FindVisualChildren<RecordGridView>(window).First(g => ReferenceEquals(g.DataContext, model));

    /// <summary>Текст, который DataGrid показывает в ячейке (а не значение модели).</summary>
    private static string CellText(RecordGridView view, IGridRow row, string key)
    {
        var grid = view.Table.Grid;
        grid.ScrollIntoView(row);
        grid.UpdateLayout();
        var column = grid.Columns.First(c => c.SortMemberPath == key);
        grid.ScrollIntoView(row, column);
        grid.UpdateLayout();
        if (grid.ItemContainerGenerator.ContainerFromItem(row) is not DataGridRow container)
        {
            return "(строка не показана)";
        }

        return column.GetCellContent(container) switch
        {
            TextBlock t => t.Text,
            ComboBox c => c.SelectedItem as string ?? c.Text,
            ContentPresenter p => ExcelGridController.FindVisualChildren<TextBlock>(p).FirstOrDefault()?.Text ?? string.Empty,
            var other => other?.ToString() ?? string.Empty,
        };
    }

    /// <summary>Ответить в модальном окне полного текста, когда оно откроется: ввести текст и нажать «Сохранить» (или «Отмена»).</summary>
    private static void AutoAnswerDialog(string titlePrefix, string text, bool cancel = false)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            var dialog = System.Windows.Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title.StartsWith(titlePrefix, StringComparison.Ordinal) && w.IsLoaded);
            if (dialog is null)
            {
                return;
            }

            timer.Stop();
            var box = ExcelGridController.FindVisualChildren<TextBox>(dialog).First();
            box.Text = text;
            var button = ExcelGridController.FindVisualChildren<Button>(dialog).First(b => (b.Content as string) == (cancel ? "Отмена" : "Сохранить"));
            if (cancel)
            {
                dialog.DialogResult = false;
            }
            else
            {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
        };
        timer.Start();
    }

    private static IntPtr PackPoint(Point screen)
        => new(((long)(ushort)(short)screen.Y << 16) | (ushort)(short)screen.X);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
