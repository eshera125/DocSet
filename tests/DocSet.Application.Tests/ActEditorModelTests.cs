using DocSet.Application.Acts;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Tests;

/// <summary>Редактор АОСР без WPF: связи меняют акт, помечают строку изменённой, библиотека не меняется.</summary>
public class ActEditorModelTests
{
    [Fact]
    public void Imported_unnamed_material_is_reported_before_generation()
    {
        var (catalog, row, _, _) = Sample();
        var material = new ObjectMaterial { ObjectId = catalog.Site.Id };
        catalog.AddObjectMaterial(material);
        row.Act.AddMaterial(material.Id, []);
        Assert.Contains(AosrChecks.Check(row.Act, catalog), issue => issue.Message.Contains("у материала акта не указано наименование", StringComparison.Ordinal));
    }

    private static (ObjectCatalog Catalog, ActRow Row, Material Material, PersonAssignment Engineer) Sample()
    {
        var site = new ObjectSite { Name = "Объект" };
        var org = new Organization { Name = "ООО «Альфа»" };
        var person = new Person { FullName = "Петров П.П." };
        var engineer = new PersonAssignment { PersonId = person.Id, OrganizationId = org.Id, Position = "Инженер", RoleHints = { SignatoryRole.GeneralContractorSupervisor } };
        var material = new Material
        {
            Name = "Сифон",
            Documents = { new MaterialDocument { Kind = "Паспорт", Number = "1" }, new MaterialDocument { Kind = "Сертификат", Number = "2" } },
        };
        var rd = new DesignDocument { Section = "Р1", Sheets = "1-2" };
        var ntd = new NormativeDocument { Designation = "СП 73.13330.2016", Title = "Внутренние санитарно-технические системы зданий" };
        var catalog = new ObjectCatalog(site, [org], [person], [engineer], [material], [], [], [rd], [ntd]);
        var row = new ActRow(new Act { WorkName = "Монтаж" }, ActRowContext.For(catalog));
        return (catalog, row, material, engineer);
    }

    [Fact]
    public void Signatory_choice_writes_to_act_and_marks_row_dirty()
    {
        var (catalog, row, _, engineer) = Sample();
        var editor = new ActEditorModel(catalog);
        editor.Load(row);
        int changed = 0;
        editor.ActChanged += (_, _) => changed++;

        var slot = editor.Signatories.Single(s => s.Role == SignatoryRole.GeneralContractorSupervisor);
        Assert.Equal(engineer.Id, slot.Options[1].Value); // подходящий по роли — первым после «не выбран»
        slot.Selected = slot.Options[1];

        Assert.Equal(engineer.Id, row.Act.Signatories[SignatoryRole.GeneralContractorSupervisor]);
        Assert.True(row.IsDirty);
        Assert.Equal(1, changed);

        // Выбор не по подсказке роли не запрещается, но подсвечивается.
        var other = editor.Signatories.Single(s => s.Role == SignatoryRole.Other1);
        other.Selected = other.Options.Single(o => o.Value == engineer.Id);
        Assert.Equal("обычно в другой роли", other.Warning);
        Assert.Equal(engineer.Id, row.Act.Signatories[SignatoryRole.Other1]);
    }

    [Fact]
    public void Material_picker_filters_ready_and_warns_without_blocking()
    {
        var (catalog, row, _, _) = Sample();
        var ready = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Готовый", IsReadyForAosr = true };
        var pending = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Не готов" };
        catalog.AddObjectMaterial(ready);
        catalog.AddObjectMaterial(pending);
        var editor = new ActEditorModel(catalog);
        editor.Load(row);
        editor.OnlyReadyMaterials = true;
        Assert.Equal(ready.Id, Assert.Single(editor.MaterialPicker.Results).Value);
        ready.NeedsAttention = true;
        editor.MaterialPicker.Refresh();
        Assert.Empty(editor.MaterialPicker.Results);
        editor.OnlyReadyMaterials = false;
        editor.AddMaterial(pending.Id);
        Assert.Contains(pending.Id, row.Act.Materials.Select(m => m.ObjectMaterialId));
        Assert.Equal("Не отмечены как готовые к АОСР: 1.", editor.MaterialWarning);
    }

    [Fact]
    public void Material_documents_can_be_excluded_for_this_act_only()
    {
        var (catalog, row, material, _) = Sample();
        var editor = new ActEditorModel(catalog);
        editor.Load(row);
        editor.MaterialPicker.SearchText = "сиф";
        Assert.Empty(editor.MaterialPicker.Results); // карточка общей библиотеки не на объекте — в акте не предлагается

        // Материал сначала добавляется на объект (раздел «Материалы»): ссылкой на карточку, без копии.
        catalog.AddObjectMaterial(new ObjectMaterial { ObjectId = catalog.Site.Id, MaterialId = material.Id });
        editor.MaterialPicker.Refresh();
        Assert.Single(editor.MaterialPicker.Results);
        editor.AddMaterialCommand.Execute(null);

        var item = Assert.Single(editor.Materials);
        item.Documents[0].IsIncluded = false;

        Assert.Equal([material.Documents[1].Id], row.Act.Materials[0].DocumentIds);
        Assert.Single(catalog.ObjectMaterials);
        Assert.Equal(2, material.Documents.Count);
        Assert.Equal("выбрано 1 из 2 · без файла 1", item.Summary);
        Assert.Equal(["Сифон — Сертификат № 2"], editor.Attachments);
    }

    [Fact]
    public void Design_and_normative_refs_are_added_from_library_or_as_text()
    {
        var (catalog, row, _, _) = Sample();
        var editor = new ActEditorModel(catalog);
        editor.Load(row);

        editor.DesignPicker.SearchText = "р1";
        editor.AddDesignCommand.Execute(null);
        editor.NormativePicker.SearchText = "СП 73";
        editor.AddNormativeCommand.Execute(null);
        editor.NormativePicker.SearchText = "ППР-12";
        editor.AddNormativeTextCommand.Execute(null);

        Assert.Single(row.Act.DesignDocumentIds);
        Assert.Equal("Р1 л.1-2", row.DesignDoc);
        Assert.Equal(2, editor.NormativeRefs.Count);
        Assert.NotNull(row.Act.NormativeRefs[0].NormativeDocumentId);
        Assert.Equal(new ActNormativeRef(null, "ППР-12"), row.Act.NormativeRefs[1]);
        Assert.Empty(editor.DesignPicker.Results); // уже выбранное в пикере не предлагается

        editor.RemoveNormativeCommand.Execute(editor.NormativeRefs[0]);
        Assert.Equal("ППР-12", Assert.Single(row.Act.NormativeRefs).Text);
    }
}
