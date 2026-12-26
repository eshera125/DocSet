using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

/// <summary>
/// Второй пакет пользовательских исправлений 1D: правка длинного текста, статус файла сразу в таблице (документы
/// материалов, РД), отметка «Требует внимания», уровни «общая библиотека → объект → акт», курсор полей поиска,
/// горизонтальная прокрутка таблиц.
/// </summary>
public sealed class SecondPassTests
{
    // ===== Статус файла =====

    [Fact]
    public void MaterialDocument_FileState_UpdatesInTableImmediately_AttachReplaceDetach() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var h = new DesktopHarness();
            h.Shell.CreateObject("Объект", "адрес");
            var (m, a) = OneMaterial(h);
            m.ObjectMaterials!.SelectRow(a);
            m.ObjectDocuments!.AddRow();
            var row = Assert.Single(m.ObjectDocuments.Table.Rows);
            m.ObjectDocuments.SelectRow(row);

            // Ячейки привязаны так же, как в окне («[ключ]»): значение должно смениться без повторного открытия.
            var state = Bound(row, "FileState");
            var file = Bound(row, "File");
            var summary = Bound(a, "Docs");
            Assert.Equal("нет файла", state.Text);
            Assert.False(m.OpenFileCommand.CanExecute(null));

            string firstPdf = PdfFile(h, "паспорт.pdf", "PDF-1");
            await m.AttachFileFromDiskAsync(firstPdf, row.Item);
            Assert.Equal("есть", state.Text);
            const string displayName = "Труба гофрированная ДУ20 DKC — Документ.pdf";
            Assert.Equal(displayName, file.Text);
            Assert.Contains("файлов 1/1", summary.Text, StringComparison.Ordinal);
            Assert.True(m.OpenFileCommand.CanExecute(null));
            Assert.True(m.FileCommands.Export.CanExecute(null));
            var data = h.Acts.Data!;
            Assert.Equal("есть", data.FileState(row.Item)); // одно состояние для всех мест показа
            Assert.Equal(File.ReadAllBytes(firstPdf), File.ReadAllBytes(data.FullPath(row.Item)!));

            string secondPdf = PdfFile(h, "паспорт-2.pdf", "PDF-2");
            await m.AttachFileFromDiskAsync(secondPdf, row.Item); // замена через единый AttachmentRequest
            Assert.Equal(displayName, file.Text);
            Assert.Equal(File.ReadAllBytes(secondPdf), File.ReadAllBytes(data.FullPath(row.Item)!));
            Assert.Equal("есть", state.Text);

            m.DetachFile();
            Assert.Equal("нет файла", state.Text);
            Assert.Equal(string.Empty, file.Text);
            Assert.False(m.OpenFileCommand.CanExecute(null));
            Assert.False(m.FileCommands.Export.CanExecute(null));
            Assert.Contains("файлов 0/1", summary.Text, StringComparison.Ordinal);
        }));

    [Fact]
    public void SharedDocument_FileChanges_KeepObjectSnapshotIndependent() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var h = new DesktopHarness();
            h.Shell.CreateObject("Объект", "адрес");
            var (m, a) = OneMaterial(h, "Сертификат соответствия");
            var snapshot = Assert.Single(a.Item.CardSnapshot!.Documents);
            var shared = Assert.Single(h.Acts.Data!.CardOf(a.Item)!.Documents);
            Assert.Equal(shared.Id, snapshot.Id);
            Assert.NotSame(shared, snapshot);
            m.ObjectMaterials!.SelectRow(a);
            var objectRow = Assert.Single(m.ObjectDocuments!.Table.Rows);
            Assert.Same(snapshot, objectRow.Item);
            m.ObjectDocuments.SelectRow(objectRow);
            var inObject = Bound(objectRow, "FileState");

            // Попытка перезаписать снимок общего документа из объекта отклоняется (TZ §3.4).
            Assert.Null(await m.AttachFileFromDiskAsync(PdfFile(h, "серт.pdf", "S"), snapshot));
            Assert.Equal("нет файла", inObject.Text);
            Assert.Null(snapshot.FileHash);
            Assert.Null(shared.FilePath);
            Assert.Null(shared.FileHash);

            m.IsLibraryMode = true;
            m.Library!.SelectRow(m.Library.Table.RowOf(h.Acts.Data!.CardOf(a.Item)!)!);
            h.Acts.Data!.SelectCard(h.Acts.Data.CardOf(a.Item));
            m.CardDocuments!.SelectRow(m.CardDocuments.Table.RowOf(shared)!);
            var inLibrary = Bound(m.CardDocuments.Table.RowOf(shared)!, "FileState");
            await m.AttachFileFromDiskAsync(PdfFile(h, "новый-серт.pdf", "S2"), shared);
            Assert.Equal("есть", inLibrary.Text);
            Assert.NotNull(shared.FileHash);
            Assert.Null(snapshot.FileHash);
            Assert.Null(snapshot.FilePath);
            Assert.Equal("нет файла", inObject.Text);
        }));

    [Fact]
    public void DesignPdf_RowAndOpenCommand_UpdateImmediately() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Shell.Section = ShellSection.Design;
        var section = h.Shell.Design!;
        var grid = (RecordGridViewModel<DesignDocument>)section.Grid;
        Attach(grid);
        var data = h.Acts.Data!;
        var row = data.Design.Add(new DesignDocument { ObjectId = h.Acts.Session!.Catalog.Site.Id, Code = "ЭОМ-01", Section = "Электроосвещение", Sheets = "1-5" });
        grid.SelectRow(row);
        var file = Bound(row, "File");
        var state = Bound(row, "FileState");
        Assert.False(section.OpenFileCommand!.CanExecute(null));

        section.AttachFileTo!(SourceFile(h, "ЭОМ-01.pdf", "RD"));

        Assert.Equal("ЭОМ-01 - Электроосвещение - 1-5.pdf", file.Text);
        Assert.Equal("ЭОМ-01.pdf", Path.GetFileName(data.FullPath(row.Item.FilePath)));
        Assert.Equal("есть", state.Text);
        Assert.True(section.OpenFileCommand.CanExecute(null));
        Assert.True(section.DetachFileCommand!.CanExecute(null));

        section.DetachFileCommand.Execute(null);
        Assert.Equal(string.Empty, file.Text);
        Assert.Equal("нет файла", state.Text);
        Assert.False(section.OpenFileCommand.CanExecute(null));
    });

    [Fact]
    public void DesignDeletion_UndoRedoBeforeSave_PreservesPointFlagsAndRevisionPointer() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Синтетический объект", "");
        var data = h.Acts.Data!;
        var old = data.Design.Add(new DesignDocument { ObjectId = data.Catalog.Site.Id, Code = "Р-1" }).Item;
        var next = data.NewDesignRevision(old, "2");
        h.Acts.AddRow();
        var a = h.Acts.CurrentRow!.Act;
        a.AddDesign(old.Id, true, false);
        a.AddDesign(next.Id, false, true);
        h.Acts.AddRow();
        var b = h.Acts.CurrentRow!.Act;
        b.AddDesign(next.Id, true, false);
        Assert.True(h.Acts.Save());
        var repo = h.Acts.Session!.Repository;
        var first = a.DesignRefs.ToArray();
        var second = b.DesignRefs.ToArray();
        Assert.Equal(first, repo.LoadAct(a.Id)!.DesignRefs);
        data.Design.DeleteRows([data.Design.RowOf(next)!]);
        Assert.Null(old.SupersededById);
        Assert.Empty(b.DesignRefs);
        Assert.Equal(second, repo.LoadAct(b.Id)!.DesignRefs);
        Assert.True(data.Design.Undo());
        Assert.Equal(next.Id, old.SupersededById);
        Assert.Equal(first, a.DesignRefs);
        Assert.Equal(second, b.DesignRefs);
        Assert.True(data.Design.Redo());
        Assert.True(h.Acts.Save());
        Assert.False(data.Design.Undo());
        Assert.Null(repo.LoadCatalog().DesignDocument(old.Id)!.SupersededById);
        Assert.Equal(first.Single(link => link.DesignDocumentId == old.Id), Assert.Single(repo.LoadAct(a.Id)!.DesignRefs));
        Assert.Empty(repo.LoadAct(b.Id)!.DesignRefs);
    });

    // ===== Длинный текст =====

    [Fact]
    public void LongText_SaveUpdatesTable_CancelKeepsValue_ReadOnlyIsViewOnly() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Shell.Section = ShellSection.Organizations;
        var grid = (RecordGridViewModel<Organization>)h.Shell.Organizations!.Grid;
        Attach(grid);
        grid.AddRow();
        var row = grid.Table.Rows.Last();
        var column = grid.Columns.All.Single(c => c.Key == "Requisites");
        var shown = Bound(row, "Requisites");
        string text = "ОГРН 1234567890123, ИНН 7701234567,\nг. Москва, ул. Длинная, д. 1, стр. 2, офис 345,\nСРО «Строители» № 0001";

        Assert.Null(LongTextEditing.Edit(row, column, viewReadOnly: false, request =>
        {
            Assert.False(request.IsReadOnly);
            return text;
        }));
        Assert.Equal(text, row.Item.Requisites);
        Assert.Equal(text, shown.Text); // таблица показывает новое значение сразу

        LongTextEditing.Edit(row, column, viewReadOnly: false, _ => null); // «Отмена»
        Assert.Equal(text, row.Item.Requisites);

        grid.UndoCommand.Execute(null); // правка из окна — в истории отмены, как ввод в ячейку
        Assert.NotEqual(text, row.Item.Requisites);

        // Снимок общего документа в объекте: окно только для просмотра с причиной.
        var (m, a) = OneMaterial(h, "Паспорт");
        var shared = Assert.Single(a.Item.CardSnapshot!.Documents);
        m.ObjectMaterials!.SelectRow(a);
        var docRow = Assert.Single(m.ObjectDocuments!.Table.Rows);
        Assert.Same(shared, docRow.Item);
        var number = m.ObjectDocuments.Columns.All.Single(c => c.Key == "Number");
        LongTextRequest? seen = null;
        LongTextEditing.Edit(docRow, number, viewReadOnly: false, request =>
        {
            seen = request;
            return "ИЗМЕНЕНО";
        });
        Assert.True(seen!.IsReadOnly);
        Assert.Contains("Снимок документа объекта защищён", seen.ReadOnlyReason, StringComparison.Ordinal);
        Assert.NotEqual("ИЗМЕНЕНО", shared.Number);
    });

    // ===== Отметка «Требует внимания» и уровни Global → Object → Act =====

    [Fact]
    public void AttentionMark_And_ObjectApplicability_PersistAfterRestart() => Sta(() =>
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-second-pass-" + Guid.NewGuid().ToString("N"));
        Guid excludedId, keptId, objectDocId;
        try
        {
            using (var h = new DesktopHarness(root))
            {
                h.Shell.CreateObject("Объект", "адрес");
                var (m, a) = OneMaterial(h, "Паспорт", "Сертификат A", "Сертификат B");
                var docs = a.Item.CardSnapshot!.Documents;
                (keptId, excludedId) = (docs[0].Id, docs[2].Id);
                m.ObjectMaterials!.SelectRow(a);
                m.ObjectDocuments!.AddRow();
                var objectDoc = m.ObjectDocuments.Table.Rows.Single(r => r.Item.Scope == MaterialDocumentScope.Object);
                objectDoc["Kind"] = "Паспорт партии";
                objectDocId = objectDoc.Item.Id;

                // Уровень B: на объекте видны все общие документы; «Сертификат B» на этом объекте не используется.
                Assert.Equal(4, m.ObjectDocuments.Table.Rows.Count);
                var b = m.ObjectDocuments.Table.RowOf(docs[2])!;
                Assert.Equal("да", b["UsedOnObject"]);
                b["UsedOnObject"] = "нет";
                Assert.Equal("нет", b["UsedOnObject"]);
                Assert.False(objectDoc.TrySetCellText("UsedOnObject", "нет", out _)); // объектный документ — всегда на объекте
                Assert.Contains("общих 2 из 3", a["Docs"], StringComparison.Ordinal);

                // Отметка «Требует внимания» — у общего документа прямо в контексте объекта.
                var kept = m.ObjectDocuments.Table.RowOf(docs[0])!;
                kept["Attention"] = "! Требует внимания";
                kept["AttentionNote"] = "заменить паспорт — истёк срок";
                Assert.True(kept.IsMarked);
                Assert.Equal("Требует внимания: заменить паспорт — истёк срок", kept.Mark);
                Assert.Contains("! 1", a["Docs"], StringComparison.Ordinal);

                // Уровень C: акт видит только материалы объекта и доступные на объекте документы.
                h.Acts.Data!.CreateCard("Кабель только в библиотеке");
                h.Acts.AddRow();
                var editor = h.Acts.ActEditor!;
                editor.MaterialPicker.SearchText = string.Empty;
                editor.MaterialPicker.Refresh();
                Assert.Equal([a.Item.Id], editor.MaterialPicker.Results.Select(r => r.Value));
                editor.AddMaterial(a.Item.Id);
                var item = Assert.Single(editor.Materials);
                Assert.Equal([keptId, docs[1].Id, objectDocId], item.Documents.Select(d => d.DocumentId));
                Assert.True(item.Documents[0].NeedsAttention);
                Assert.Contains("заменить паспорт", item.Documents[0].AttentionText, StringComparison.Ordinal);
                item.Documents[1].IsIncluded = false; // подмножество для конкретного акта
                Assert.Equal(new[] { keptId, objectDocId }.Order(), h.Acts.CurrentRow!.Act.Materials[0].DocumentIds.Order());

                Assert.True(h.Acts.Save());
                h.Shell.CloseObjectCommand.Execute(null);
            }

            using (var restarted = new DesktopHarness(root))
            {
                restarted.OpenRecent();
                var catalog = restarted.Acts.Session!.Catalog;
                var om = Assert.Single(catalog.ObjectMaterials);
                Assert.Equal([excludedId], om.ExcludedDocumentIds);
                Assert.DoesNotContain(catalog.DocumentsOf(om), d => d.Id == excludedId);
                Assert.Contains(catalog.AllDocumentsOf(om), d => d.Id == excludedId); // в библиотеке документ остался
                var kept = catalog.AllDocumentsOf(om).Single(d => d.Id == keptId);
                Assert.True(kept.NeedsAttention);
                Assert.Equal("заменить паспорт — истёк срок", kept.AttentionNote);
                var act = Assert.Single(restarted.Acts.Session.InitialActs);
                Assert.Equal(new[] { keptId, objectDocId }.Order(), act.Materials[0].DocumentIds.Order());

                // Другой объект с той же карточкой: свой набор (исключение первого объекта на него не влияет).
                restarted.Shell.CreateObject("Объект 2", "адрес");
                var m2 = restarted.Shell.Materials;
                m2.LibrarySearch = "Труба";
                m2.SelectedCandidate = m2.Candidates.First(c => c.Value.Id == om.MaterialId);
                m2.AddFromLibraryCommand.Execute(null);
                var om2 = Assert.Single(restarted.Acts.Session!.Catalog.ObjectMaterials);
                Assert.Equal(3, restarted.Acts.Session.Catalog.DocumentsOf(om2).Count);
                restarted.Shell.CloseObjectCommand.Execute(null);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    });

    [Fact]
    public void ExcludingDocumentUsedInAct_AsksAndRemovesItFromAct() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var (m, a) = OneMaterial(h, "Паспорт", "Декларация");
        var docs = a.Item.CardSnapshot!.Documents;
        h.Acts.AddRow();
        var act = h.Acts.CurrentRow!.Act;
        h.Acts.ActEditor!.AddMaterial(a.Item.Id);
        Assert.Contains(docs[1].Id, act.Materials[0].DocumentIds);

        string? asked = null;
        m.ConfirmAction = text =>
        {
            asked = text;
            return false; // отказ — ничего не меняется
        };
        m.ObjectMaterials!.SelectRow(a);
        var row = m.ObjectDocuments!.Table.RowOf(docs[1])!;
        row["UsedOnObject"] = "нет";
        Assert.Contains("выбран в актах", asked, StringComparison.Ordinal);
        Assert.Equal("да", row["UsedOnObject"]);
        Assert.Contains(docs[1].Id, act.Materials[0].DocumentIds);

        m.ConfirmAction = _ => true;
        row["UsedOnObject"] = "нет";
        Assert.DoesNotContain(docs[1].Id, act.Materials[0].DocumentIds);
        Assert.DoesNotContain(AosrProjection.MaterialDocumentText(docs[1]), AosrProjection.Build(act, h.Acts.Session!.Catalog).Materials, StringComparison.Ordinal);
    });

    // ===== Поля поиска и прокрутка =====

    [Fact]
    public void SearchBox_CaretStartsAtLeft_NextToHint() => Sta(() =>
    {
        var dict = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri("/DocSet.Desktop;component/Resources/Controls.xaml", UriKind.Relative));
        var box = new TextBox { Style = (Style)dict["SearchBox"], Width = 220, Tag = "Поиск" };
        var window = Offscreen(box);
        try
        {
            double caret = box.GetRectFromCharacterIndex(0).X;
            // Подсказка начинается с 28 px (+1 px рамки); курсор — там же, а не «в середине» поля (было 55 px).
            // Диапазон расширен до 25–33 для учёта изменений отступов в H.3.4 (SearchBox с Tag).
            Assert.InRange(caret, 25, 33);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void HorizontalWheel_ScrollsWideGrid_WithoutTouchingVerticalOrSelection() => Sta(() =>
    {
        var grid = new DataGrid { AutoGenerateColumns = false, Width = 500, Height = 300, ItemsSource = Enumerable.Range(1, 50).Select(i => new { N = i }).ToList() };
        for (int c = 0; c < 40; c++)
        {
            grid.Columns.Add(new DataGridTextColumn { Header = "Колонка " + c, Binding = new Binding("N"), Width = 120 });
        }

        var window = Offscreen(grid);
        try
        {
            grid.SelectedIndex = 3;
            var viewer = HorizontalScrolling.FindHorizontalScroller(FirstCell(grid))!;
            Assert.NotNull(viewer);
            Assert.True(viewer.ScrollableWidth > 1000);
            var point = grid.PointToScreen(new Point(200, 120));

            // Настоящее сообщение окна WM_MOUSEHWHEEL (жест тачпада / колесо MX Master): вправо на две «ступени».
            Assert.Equal(new IntPtr(1), SendHWheel(window, point, 240));
            Flush();
            Assert.Equal(120, viewer.HorizontalOffset, 1);
            Assert.Equal(0, viewer.VerticalOffset);
            Assert.Equal(3, grid.SelectedIndex);

            Assert.True(HorizontalScrolling.HandleHorizontalWheel(window, point, -120)); // влево
            Flush();
            Assert.Equal(60, viewer.HorizontalOffset, 1);

            HorizontalScrolling.HandleHorizontalWheel(window, point, 1_000_000); // у правого края — без «скачков»
            Flush();
            Assert.Equal(viewer.ScrollableWidth, viewer.HorizontalOffset, 1);
            Assert.False(HorizontalScrolling.Scroll(viewer, 120));
            HorizontalScrolling.HandleHorizontalWheel(window, point, -1_000_000);
            Flush();
            Assert.Equal(0, viewer.HorizontalOffset, 1);
            Assert.False(HorizontalScrolling.Scroll(viewer, -120)); // у левого края
            Assert.Equal(3, grid.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    });

    // ===== Помощники =====

    private static (MaterialsViewModel M, RecordRow<ObjectMaterial> A) OneMaterial(DesktopHarness h, params string[] kinds)
    {
        h.Shell.Section = ShellSection.Materials;
        var m = h.Shell.Materials;
        Attach(m.ObjectMaterials!);
        Attach(m.ObjectDocuments!);
        Attach(m.Library!);
        Attach(m.CardDocuments!);
        // Документы библиотеки создаются ДО добавления карточки на объект.
        m.IsLibraryMode = true;
        m.NewCardName = "Труба гофрированная ДУ20 DKC";
        m.CreateCardCommand.Execute(null);
        var card = m.Library!.Current!;
        for (int i = 0; i < kinds.Length; i++)
            m.CardDocuments!.Table.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = kinds[i], Number = "Н-" + (i + 1), SheetCount = i + 1 });
        m.IsLibraryMode = false;
        m.SelectedCandidate = m.Candidates.Single(c => c.Value.Id == card.Id);
        m.AddFromLibraryCommand.Execute(null);
        var a = Assert.Single(m.ObjectMaterials!.Table.Rows);
        Assert.Equal(kinds.Length, a.Item.CardSnapshot!.Documents.Count);
        Assert.All(a.Item.CardSnapshot.Documents, d => Assert.NotSame(card.Documents.Single(c => c.Id == d.Id), d));
        return (m, a);
    }

    private static TextBlock Bound(object row, string key)
    {
        var block = new TextBlock { DataContext = row };
        block.SetBinding(TextBlock.TextProperty, new Binding("[" + key + "]") { Mode = BindingMode.OneWay });
        return block;
    }

    private static string SourceFile(DesktopHarness h, string name, string content)
    {
        string dir = Path.Combine(h.Root, "source-files");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string PdfFile(DesktopHarness h, string name, string marker)
    {
        string dir = Path.Combine(h.Root, "source-files");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        using var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        pdf.AddPage(PageSize.A4).AddText(marker, 18, new PdfPoint(40, 740), font);
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private static void RunOnDispatcher(Func<Task> action)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var task = action();
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static Window Offscreen(UIElement content)
    {
        var window = new Window
        {
            Content = content, Width = 600, Height = 400, Left = -3000, Top = -3000, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        HorizontalScrolling.Attach(window);
        window.UpdateLayout();
        return window;
    }

    private static DependencyObject FirstCell(DataGrid grid)
    {
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        return row;
    }

    private static void Flush()
        => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

    private static IntPtr SendHWheel(Window window, Point screen, int delta)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        long wParam = (long)(ushort)(short)delta << 16;
        long lParam = ((long)(ushort)(short)screen.Y << 16) | (ushort)(short)screen.X;
        return SendMessage(hwnd, HorizontalScrolling.WmMouseHWheel, new IntPtr(wParam), new IntPtr(lParam));
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
