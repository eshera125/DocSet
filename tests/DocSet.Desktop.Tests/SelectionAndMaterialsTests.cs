using System.IO;
using DocSet.Application.Acts;
using DocSet.Application.Library;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Library;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

/// <summary>
/// Регрессия первого пользовательского теста 1D: новый акт выбран и редактируется; выбор переживает сброс представления,
/// переключение, удаление и отмену; документы материала не теряются при переключении материалов и после перезапуска.
/// </summary>
public sealed class SelectionAndMaterialsTests
{
    [Fact]
    public void SelectedActs_ReceiveStatusTogether_AndUndoTogether() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        var first = h.Acts.CurrentRow!;
        h.Acts.AddRow();
        var second = h.Acts.CurrentRow!;
        h.Acts.AddRow();
        var third = h.Acts.CurrentRow!;
        h.ActsSurface.Selected.AddRange([first, second]);
        h.Acts.ApplyStatus("Готов");
        Assert.Equal("Готов", first.Status);
        Assert.Equal("Готов", second.Status);
        Assert.Equal("Черновик", third.Status);
        h.Acts.Undo();
        Assert.Equal("Черновик", first.Status);
        Assert.Equal("Черновик", second.Status);
    });

    [Fact]
    public void MarkedActs_ReceiveStatusTogether_AndUndoTogether() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        var first = h.Acts.CurrentRow!;
        h.Acts.AddRow();
        var second = h.Acts.CurrentRow!;
        h.Acts.AddRow();
        var third = h.Acts.CurrentRow!;
        first.IsSelected = second.IsSelected = true;
        h.Acts.ApplyMarkedStatus("Готов");
        Assert.Equal("Готов", first.Status);
        Assert.Equal("Готов", second.Status);
        Assert.Equal("Черновик", third.Status);
        h.Acts.Undo();
        Assert.Equal("Черновик", first.Status);
        Assert.Equal("Черновик", second.Status);
    });

    [Fact]
    public void NewAct_IsSelected_AndEditable() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Shell.Section = ShellSection.Acts;

        h.Acts.AddRow();

        var row = Assert.Single(h.Acts.Editor.Rows);
        Assert.Same(row, h.Acts.CurrentRow);
        Assert.True(h.Acts.ActEditor!.HasAct);
        Assert.Same(row, h.Acts.ActEditor.Row);
        Assert.NotEqual("Акт не выбран", h.Acts.ActEditor.Title);

        h.Acts.ActEditor.Row!.WorkName = "Монтаж кабельных лотков";
        h.Acts.ActEditor.NextWorks = "Прокладка кабеля";
        Assert.Equal("Монтаж кабельных лотков", row.Act.WorkName);
        Assert.Equal("Прокладка кабеля", row.Act.NextWorks);
    });

    [Fact]
    public void GridReportingNoRow_DoesNotCloseOpenAct() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;

        // DataGrid при сортировке, фильтре или переходе фокуса сообщает «нет текущей строки».
        h.ActsSurface.ReportNoRow();
        h.Acts.SetSort([new DocSet.Application.Grid.ColumnSort(ColumnKeys.Number, true)]);
        h.Acts.Save();

        Assert.Same(row, h.Acts.CurrentRow);
        Assert.Same(row, h.Acts.ActEditor!.Row);

        // Повторный «щелчок» по той же строке после сброса открывает её (а не игнорируется).
        h.ActsSurface.FocusCell(row, ColumnKeys.WorkName);
        Assert.Same(row, h.Acts.ActEditor.Row);
    });

    [Fact]
    public void SwitchActs_KeepsUnsavedData_AndAddsAfterCurrent() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        var a = h.Acts.CurrentRow!;
        h.Acts.ActEditor!.Row!.WorkName = "Работа A";
        h.Acts.AddRow();
        var b = h.Acts.CurrentRow!;
        Assert.NotSame(a, b);
        h.Acts.ActEditor.Row!.WorkName = "Работа B";

        h.Acts.SelectRow(a);
        Assert.Equal("Работа A", h.Acts.ActEditor.Row!.WorkName);
        h.Acts.SelectRow(b);
        Assert.Equal("Работа B", h.Acts.ActEditor.Row!.WorkName);
        Assert.True(h.Acts.HasUnsavedChanges);
    });

    [Fact]
    public void DeleteSelectedAct_SelectsNeighbour_LastDeleteClosesEditor() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        var first = h.Acts.CurrentRow!;
        h.Acts.AddRow();
        var second = h.Acts.CurrentRow!;

        h.Acts.SelectRow(first);
        h.Acts.DeleteSelectedRows();
        Assert.Same(second, h.Acts.CurrentRow);
        Assert.Same(second, h.Acts.ActEditor!.Row);

        h.Acts.DeleteSelectedRows();
        Assert.Null(h.Acts.CurrentRow);
        Assert.False(h.Acts.ActEditor.HasAct);
    });

    [Fact]
    public void UndoOfAddedAct_ClosesEditor() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        h.Acts.AddRow();
        h.Acts.Undo();
        Assert.Empty(h.Acts.Editor.Rows);
        Assert.False(h.Acts.ActEditor!.HasAct);
    });

    [Fact]
    public void Material_ABA_ObjectDocumentPersists_SaveAndRestart() => Sta(() =>
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-desktop-tests-" + Guid.NewGuid().ToString("N"));
        using (var h = new DesktopHarness(root))
        {
            h.Shell.CreateObject("Объект", "адрес");
            var (m, a, b) = TwoMaterials(h);

            m.ObjectMaterials!.SelectRow(a);
            m.ObjectDocuments!.AddRow();
            var doc = Assert.Single(m.ObjectDocuments.Table.Rows);
            doc["Kind"] = "Паспорт партии";
            doc["Number"] = "П-1";

            m.ObjectMaterials.SelectRow(b);
            Assert.Empty(m.ObjectDocuments.Table.Rows);
            m.ObjectMaterials.SelectRow(a);
            var again = Assert.Single(m.ObjectDocuments.Table.Rows);
            Assert.Equal("П-1", again["Number"]);

            // Таблица материалов сообщает «нет строки» (сортировка/фокус) — документы не пропадают.
            s_materialsSurface!.ReportNoRow();
            Assert.Single(m.ObjectDocuments.Table.Rows);

            Assert.True(h.Acts.Save());
            h.Shell.CloseObjectCommand.Execute(null);
        }

        try
        {
            using var restarted = new DesktopHarness(root);
            restarted.OpenRecent();
            var om = Assert.Single(restarted.Acts.Session!.Catalog.ObjectMaterials, x => x.DisplayName == "Кабель ВВГнг 3х2,5");
            var persisted = Assert.Single(om.Documents);
            Assert.Equal(("Паспорт партии", "П-1", MaterialDocumentScope.Object), (persisted.Kind, persisted.Number, persisted.Scope));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
    });

    [Fact]
    public void AddingObjectDocument_WithoutSelectedMaterial_IsRefused() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var (m, _, _) = TwoMaterials(h);
        m.ObjectMaterials!.SelectRow(null);

        m.ObjectDocuments!.AddRow();

        Assert.Empty(m.ObjectDocuments.Table.Rows);
        Assert.Contains("выберите материал", m.ObjectDocuments.StatusMessage, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public void CanonicalName_IsDefaultObjectName_EditDoesNotChangeCard() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var (_, a, _) = TwoMaterials(h);
        var card = h.Acts.Data!.CardOf(a.Item)!;

        Assert.Equal("Кабель ВВГнг 3х2,5", a.Item.DisplayName);
        Assert.Equal("Кабель ВВГнг 3х2,5", a["DisplayName"]);

        a["DisplayName"] = "Кабель 3х2,5 по смете";
        Assert.Equal("Кабель 3х2,5 по смете", h.Acts.Session!.Catalog.ObjectNameOf(a.Item));
        Assert.Equal("Кабель ВВГнг 3х2,5", card.Name);
    });

    [Fact]
    public void SharedCardDocument_IsExplicit_AndAvailableOnlyToNewSnapshots() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var (m, a, _) = TwoMaterials(h);
        string? asked = null;
        m.ConfirmAction = text =>
        {
            asked = text;
            return true;
        };

        m.ObjectMaterials!.SelectRow(a);
        m.AddSharedDocumentCommand.Execute(null);

        Assert.NotNull(asked);
        Assert.Contains("при последующем добавлении карточки на объект", asked, StringComparison.Ordinal);
        Assert.True(m.IsLibraryMode);
        var shared = Assert.Single(m.CardDocuments!.Table.Rows);
        shared["Kind"] = "Сертификат соответствия";
        shared["Number"] = "С-1";
        m.CardDocuments.Table.RowOf(shared.Item)!["Date"] = "01.10.2026";

        m.IsLibraryMode = false;
        m.ObjectMaterials.SelectRow(a);
        var docs = m.ObjectDocuments!.Table.Rows;
        Assert.Empty(docs);
        Assert.Empty(a.Item.CardSnapshot!.Documents);
        Assert.Single(h.Acts.Data!.CardOf(a.Item)!.Documents);
        Assert.True(h.Acts.Save());

        // Новый объект получает новый снимок; прежний не обновляется автоматически.
        Guid cardId = a.Item.MaterialId;
        h.Shell.CreateObject("Новый объект", "адрес");
        m = h.Shell.Materials;
        Attach(m.ObjectMaterials!);
        Attach(m.ObjectDocuments!);
        m.SelectedCandidate = m.Candidates.Single(c => c.Value.Id == cardId);
        m.AddFromLibraryCommand.Execute(null);
        var visible = Assert.Single(m.ObjectDocuments!.Table.Rows);
        Assert.Equal(shared.Item.Id, visible.Item.Id);
        Assert.NotSame(shared.Item, visible.Item);
        Assert.Equal(MaterialDocumentScope.Shared, visible.Item.Scope);
        Assert.Equal("С-1", visible["Number"]);

        // Реквизиты снимка защищены; правки общей карточки не меняют этот снимок.
        Assert.False(visible.TrySetCellText("Number", "X", out var reason));
        Assert.Contains("Снимок документа объекта защищён", reason, StringComparison.Ordinal);
    });

    [Fact]
    public void TwoObjects_ObjectDocumentsIndependent_TwoActsSelectionIndependent() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект 1", "адрес");
        h.Shell.Section = ShellSection.Materials;
        var m = h.Shell.Materials;
        Attach(m.ObjectMaterials!);
        Attach(m.ObjectDocuments!);
        var data = h.Acts.Data!;
        var card = data.CreateCard("Материал");
        data.SelectCard(card);
        var shared = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "общий" }).Item;
        var om = data.AddToObject(card);
        var a = m.ObjectMaterials!.Table.RowOf(om)!;
        Assert.NotSame(shared, Assert.Single(om.CardSnapshot!.Documents));
        m.ObjectMaterials!.SelectRow(a);
        m.ObjectDocuments!.AddRow();
        m.ObjectDocuments.Table.Rows.Single(r => r.Item.Scope == MaterialDocumentScope.Object)["Number"] = "только объект 1";

        // Два АОСР: выбор документов материала в одном акте не меняет другой акт и карточку.
        h.Acts.AddRow();
        var act1 = h.Acts.CurrentRow!;
        h.Acts.ActEditor!.AddMaterial(a.Item.Id);
        h.Acts.AddRow();
        var act2 = h.Acts.CurrentRow!;
        h.Acts.ActEditor.AddMaterial(a.Item.Id);
        var objectDoc = a.Item.Documents.Single();
        h.Acts.SelectRow(act1);
        h.Acts.ActEditor.SetMaterialDocumentIncluded(a.Item.Id, objectDoc.Id, false);
        Assert.DoesNotContain(objectDoc.Id, act1.Act.Materials.Single().DocumentIds);
        Assert.Contains(objectDoc.Id, act2.Act.Materials.Single().DocumentIds);
        Assert.Equal([shared.Id], act1.Act.Materials.Single().DocumentIds);
        Assert.Equal(new[] { shared.Id, objectDoc.Id }.Order(), act2.Act.Materials.Single().DocumentIds.Order());
        Assert.Equal(2, h.Acts.Session!.Catalog.DocumentsOf(a.Item).Count);
        Assert.True(h.Acts.Save());

        // Второй объект с той же карточкой: общий документ виден, объектный документ первого объекта — нет.
        h.Shell.CreateObject("Объект 2", "адрес");
        var m2 = h.Shell.Materials;
        m2.SelectedCandidate = m2.Candidates.Single(c => c.Value.Id == card.Id);
        m2.AddFromLibraryCommand.Execute(null);
        var om2 = Assert.Single(h.Acts.Session!.Catalog.ObjectMaterials);
        Assert.Equal(["общий"], h.Acts.Session.Catalog.DocumentsOf(om2).Select(d => d.Number));
    });

    private static FakeSurface? s_materialsSurface;

    private static (MaterialsViewModel M, RecordRow<ObjectMaterial> A, RecordRow<ObjectMaterial> B) TwoMaterials(DesktopHarness h)
    {
        h.Shell.Section = ShellSection.Materials;
        var m = h.Shell.Materials;
        s_materialsSurface = Attach(m.ObjectMaterials!);
        Attach(m.ObjectDocuments!);
        Attach(m.Library!);
        Attach(m.CardDocuments!);
        foreach (string name in new[] { "Кабель ВВГнг 3х2,5", "Труба гофрированная ДУ20" })
        {
            m.NewCardName = name;
            m.CreateCardCommand.Execute(null);
        }

        var rows = m.ObjectMaterials!.Table.Rows;
        return (m, rows[0], rows[1]);
    }
}
