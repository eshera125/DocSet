using DocSet.Application.Acts;
using DocSet.Application.Library;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Tests;

/// <summary>
/// Фаза 1D без WPF: таблицы справочников (правка, ошибка ввода, отмена), материалы объекта из общей библиотеки
/// (без дублей и копий), названия трёх уровней, изменения библиотеки к сохранению; редактор — п. 2 / п. 6, название
/// для акта, порядок, несколько НТД сразу, предпросмотр состава.
/// </summary>
public class ObjectDataTests
{
    [Fact]
    public void Object_material_requires_a_name_before_save()
    {
        var (_, data, _) = Sample();
        var material = new ObjectMaterial { ObjectId = data.Catalog.Site.Id };
        data.ObjectMaterials.Add(material);
        Assert.Contains(data.ValidateForSave(), message => message.Contains("укажите наименование", StringComparison.Ordinal));
        data.ObjectMaterials.RowOf(material)!["DisplayName"] = "Новый материал";
        Assert.DoesNotContain(data.ValidateForSave(), message => message.Contains("укажите наименование", StringComparison.Ordinal));
    }

    [Fact]
    public void Excel_Material_List_Preserves_Quoted_Cells_Order_And_Duplicates()
    {
        var (_, data, _) = Sample();
        string text = "\"Имя\tс табуляцией\"\tдругая колонка\r\n\"Строка\nвторая\"\r\nПовтор\nПовтор\n\n" +
            string.Join("\n", Enumerable.Range(1, 6).Select(i => $"Позиция {i}"));
        var materials = data.AddObjectMaterialsFromText(text);
        Assert.Equal(10, materials.Count);
        Assert.Equal("Имя\tс табуляцией", materials[0].DisplayName);
        Assert.Equal("Строка\nвторая", materials[1].DisplayName);
        Assert.Equal("Повтор", materials[2].DisplayName);
        Assert.Equal("Повтор", materials[3].DisplayName);
        Assert.All(materials, m => Assert.Equal(Guid.Empty, m.MaterialId));
    }

    [Fact]
    public void Record_Row_Edits_Go_Through_Undo_And_Keep_Invalid_Input()
    {
        var (catalog, data, _) = Sample();
        var row = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Section = "1234-АР" });
        Assert.Equal(1, row.Item.LegacyId); // новая запись РД — следующий id legacy
        row["Sheets"] = "1-5";
        Assert.Equal("1-5", row.Item.Sheets);
        Assert.True(data.Design.Undo());
        Assert.Equal(string.Empty, row.Item.Sheets);

        var doc = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт" }); // без текущей карточки — просто строка
        doc["Sheets"] = "три";
        Assert.True(doc.HasErrors);
        Assert.Equal("три", doc["Sheets"]); // неверный ввод остаётся видимым
        Assert.Null(doc.Item.SheetCount);
        doc["Sheets"] = "3";
        Assert.False(doc.HasErrors);
        Assert.Equal(3, doc.Item.SheetCount);
    }

    [Fact]
    public void Library_Card_Is_Added_To_Object_Once_And_Object_Name_Does_Not_Touch_Card()
    {
        var (catalog, data, card) = Sample();
        var om = data.AddToObject(card, "Труба гофр. д20");
        Assert.Same(om, data.AddToObject(card));
        Assert.Single(catalog.ObjectMaterials);
        Assert.Equal("Труба гофр. д20", catalog.ObjectNameOf(om));
        Assert.Equal("Труба гофрированная ДУ20 DKC", card.Name);
        Assert.Equal(card.Documents.Count, catalog.DocumentsOf(om).Count); // общие документы видны без копирования

        data.ObjectMaterials.RowOf(om)!["DisplayName"] = "Труба д20 по смете";
        Assert.Equal("Труба гофрированная ДУ20 DKC", card.Name);
        Assert.Empty(data.CollectLibraryChanges().Materials); // объектное название — не изменение библиотеки

        // Общий документ в контексте объекта не правится (правка карточки — отдельное действие в библиотеке).
        data.SelectObjectMaterial(om);
        var shared = data.ObjectDocuments.Rows[0];
        Assert.False(shared.TrySetCellText("Number", "999", out var reason));
        Assert.Contains("Снимок документа", reason, StringComparison.Ordinal);

        data.SelectCard(card);
        data.CardDocuments.Rows[0]["Number"] = "П-2";
        Assert.Contains(card, data.CollectLibraryChanges().Materials);
    }

    [Fact]
    public void Search_Finds_Card_By_Manufacturer_And_By_Object_Name_And_Warns_About_Similar()
    {
        var (_, data, card) = Sample();
        data.AddToObject(card, "Труба гофр. д20");
        Assert.Single(data.SearchLibrary("DKC 20"));
        Assert.Single(data.SearchLibrary("гофр. д20"));
        Assert.Single(data.SearchObject("гофр. д20"));
        Assert.Single(data.SearchObject("DKC"));
        Assert.Contains(card, data.SimilarCards("Труба гофрированная ДУ20", "DKC"));
        Assert.Empty(data.SimilarCards("Кабель ВВГнг"));
    }

    [Fact]
    public void Library_Name_And_Archive_Are_Editable_And_Undoable()
    {
        var (_, data, card) = Sample();
        var row = data.LibraryMaterials.RowOf(card)!;
        var originalName = card.Name;
        row["Name"] = "Новое название";
        Assert.Equal("Новое название", card.Name);
        Assert.True(data.LibraryMaterials.Undo());
        Assert.Equal(originalName, card.Name);

        row["Archived"] = "Да";
        Assert.True(card.IsArchived);
        Assert.DoesNotContain(card, data.SearchLibrary(string.Empty));
        Assert.Contains(card, data.SearchLibrary(string.Empty, includeArchived: true));
        Assert.True(data.LibraryMaterials.Undo());
        Assert.Contains(card, data.SearchLibrary(string.Empty));
    }

    [Fact]
    public void Removing_Object_Material_Drops_Act_Links_On_Save_But_Keeps_Card()
    {
        var acts = new List<Act>();
        var (catalog, data, card) = Sample(acts);
        var om = data.AddToObject(card);
        var act = new Act();
        act.AddMaterial(om.Id, catalog.DocumentsOf(om).Select(d => d.Id));
        acts.Add(act);
        data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(om)!]);
        data.PrepareSave();
        Assert.Empty(act.Materials);
        Assert.Contains(card, catalog.Materials);
    }

    [Fact]
    public void Editor_Sets_Design_Purpose_Name_Override_Order_And_Several_Normatives()
    {
        var (catalog, data, card) = Sample();
        var rd1 = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Section = "1234-АР", Sheets = "1" }).Item;
        var rd2 = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Section = "1234-КР", Sheets = "2" }).Item;
        var n1 = new NormativeDocument { Designation = "СП 1", Title = "Первый" };
        var n2 = new NormativeDocument { Designation = "СП 2", Title = "Второй" };
        catalog.AddNormativeDocument(n1);
        catalog.AddNormativeDocument(n2);
        var row = new ActRow(new Act { NumberBase = 1, WorkName = "Монтаж" }, ActRowContext.For(catalog));
        var editor = new ActEditorModel(catalog);
        editor.Load(row);

        editor.AddDesign(rd1.Id);
        editor.AddDesign(rd2.Id);
        editor.DesignDocuments[0].InPoint6 = false; // АР — только п. 2
        editor.DesignDocuments[1].InPoint2 = false; // КР — только п. 6
        Assert.Equal("1234-АР, л.1", editor.Preview.Point2);
        Assert.Equal("1234-КР, л.2", editor.Preview.Point6);

        editor.NormativeWithTitle = false;
        editor.AddNormatives([n2.Id, n1.Id]);
        editor.MoveNormative(1, -1);
        Assert.Equal(["СП 1", "СП 2"], row.Act.NormativeRefs.Select(r => r.Text));
        Assert.Equal("СП 1; СП 2;1234-КР, л.2", editor.Preview.Point6);

        editor.AddMaterial(card.Id); // карточка библиотеки, не добавленная на объект, в акт не попадает
        Assert.Empty(editor.Materials);
        editor.AddMaterial(data.AddToObject(card).Id); // сначала — на объект (раздел «Материалы»), затем в акт
        var item = Assert.Single(editor.Materials);
        item.NameOverride = "Труба (для этого акта)";
        Assert.Equal("Труба (для этого акта)", row.Act.Materials[0].DisplayNameOverride);
        Assert.StartsWith("Труба (для этого акта) — ", editor.Preview.Point3, StringComparison.Ordinal);
        Assert.Contains("Материалы: 1", editor.Preview.Summary);

        editor.MoveDesign(rd2.Id, -1);
        Assert.Equal([rd2.Id, rd1.Id], row.Act.DesignDocumentIds);
        Assert.True(row.IsDirty);
    }

    private static (ObjectCatalog Catalog, ObjectData Data, Material Card) Sample(List<Act>? acts = null)
    {
        var site = new ObjectSite { Name = "Объект" };
        var card = new Material
        {
            Name = "Труба гофрированная ДУ20 DKC",
            Manufacturer = "DKC",
            Documents =
            {
                new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "б/н" },
                new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Сертификат соответствия", Number = "RU.1" },
            },
        };
        var catalog = new ObjectCatalog(site, [], [], [], [card], [], [], [], []);
        var list = acts ?? [];
        return (catalog, new ObjectData(catalog, () => list), card);
    }
}
