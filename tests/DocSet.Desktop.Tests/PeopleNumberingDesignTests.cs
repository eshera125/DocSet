using System.IO;
using DocSet.Application.Library;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

/// <summary>
/// Уточнённые требования первого пользовательского теста: текущие данные человека и исторические назначения,
/// пустое новое назначение, вывод реквизитов по настройке объекта, онбординг карточки объекта, номер/суффикс, редакции РД.
/// </summary>
public sealed class PeopleNumberingDesignTests
{
    [Fact]
    public void NewAssignment_IsEmpty_NoRandomPerson_AndSaveIsBlocked() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var data = h.Acts.Data!;
        data.Persons.Add(new Person { FullName = "Первый Человек" });
        data.Organizations.Add(new Organization { Name = "ООО Первая" });

        var row = data.Assignments.AddRow();

        Assert.Equal(Guid.Empty, row.Item.PersonId);
        Assert.Equal(Guid.Empty, row.Item.OrganizationId);
        Assert.Equal(string.Empty, row["Person"]);
        Assert.Equal("Выберите человека", row.Errors["Person"]);
        Assert.Equal("Выберите организацию", row.Errors["Organization"]);
        Assert.False(h.Acts.Save());
        Assert.StartsWith("Не сохранено", h.Acts.StatusMessage, StringComparison.Ordinal);
        Assert.Empty(h.Acts.Session!.Catalog.SuggestSignatories(SignatoryRole.GeneralContractor, null));
    });

    [Fact]
    public void PersonDefaults_FillNewAssignment_AndChangingPersonKeepsHistoricalAssignment() => Sta(() =>
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-desktop-tests-" + Guid.NewGuid().ToString("N"));
        Guid assignmentId;
        using (var h = new DesktopHarness(root))
        {
            h.Shell.CreateObject("Объект", "адрес");
            var data = h.Acts.Data!;
            var company = data.Organizations.Add(new Organization { Name = "ООО Компания" }).Item;
            var other = data.Organizations.Add(new Organization { Name = "ООО Другая компания" }).Item;
            var person = data.Persons.Add(new Person { FullName = "Иванов Иван Иванович", CurrentOrganizationId = company.Id, CurrentPosition = "Главный инженер" }).Item;

            var row = data.Assignments.AddRow();
            row["Person"] = "Иванов Иван Иванович";
            Assert.Equal(company.Id, row.Item.OrganizationId);
            Assert.Equal("Главный инженер", row.Item.Position);
            Assert.Null(row.Errors["Organization"]);
            assignmentId = row.Item.Id;
            Assert.True(h.Acts.Save());

            // Через пять лет: у человека другая организация и должность.
            data.Persons.RowOf(person)!["CurrentOrganization"] = "ООО Другая компания";
            data.Persons.RowOf(person)!["CurrentPosition"] = "Руководитель";
            Assert.Equal(other.Id, person.CurrentOrganizationId);
            var historical = h.Acts.Session!.Catalog.Assignment(assignmentId)!;
            Assert.Equal((company.Id, "Главный инженер"), (historical.OrganizationId, historical.Position));

            // Новое назначение берёт новые текущие данные (их можно изменить).
            var fresh = data.Assignments.AddRow();
            fresh["Person"] = "Иванов Иван Иванович";
            Assert.Equal((other.Id, "Руководитель"), (fresh.Item.OrganizationId, fresh.Item.Position));
            fresh["Position"] = "Технический директор";
            Assert.Equal("Руководитель", person.CurrentPosition);
            Assert.True(h.Acts.Save());
            h.Shell.CloseObjectCommand.Execute(null);
        }

        using (var restarted = new DesktopHarness(root))
        {
            restarted.OpenRecent();
            var catalog = restarted.Acts.Session!.Catalog;
            var a = catalog.Assignment(assignmentId)!;
            Assert.Equal("ООО Компания", catalog.Organization(a.OrganizationId)!.Name);
            Assert.Equal("Главный инженер", a.Position);
            var p = catalog.Persons.Single(x => x.FullName == "Иванов Иван Иванович");
            Assert.Equal(("ООО Другая компания", "Руководитель"), (catalog.Organization(p.CurrentOrganizationId!.Value)!.Name, p.CurrentPosition));
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    });

    [Fact]
    public void ObjectCard_AddOrganizationAndRepresentativeFromContext() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var card = h.Shell.Card!;

        var org = card.AddOrganization("ООО «Генподрядчик»", "ОГРН 1, ИНН 2", "GeneralContractor");
        Assert.Equal(org.Id, h.Acts.Session!.Catalog.Site.GeneralContractorId);
        Assert.Equal(org.Id, card.GeneralContractor!.Value);

        var a = card.AddRepresentative(SignatoryRole.GeneralContractor, new RepresentativeRequest("Петров Пётр Петрович", "С-1", "ООО «Генподрядчик»", "Прораб", "Приказ № 5 от 01.10.2026"));
        var catalog = h.Acts.Session.Catalog;
        Assert.Equal(("Петров Пётр Петрович", org.Id, "Прораб"), (catalog.Person(a.PersonId)!.FullName, a.OrganizationId, a.Position));
        Assert.Equal(a.Id, catalog.Site.Settings.DefaultSignatories[SignatoryRole.GeneralContractor]);
        Assert.Contains(SignatoryRole.GeneralContractor, a.RoleHints);
        Assert.Equal(org.Id, catalog.Person(a.PersonId)!.CurrentOrganizationId);

        // Новый АОСР получает этого представителя.
        h.Acts.AddRow();
        Assert.Equal(a.Id, h.Acts.CurrentRow!.Act.Signatories[SignatoryRole.GeneralContractor]);
        Assert.True(h.Acts.Save());
    });

    [Fact]
    public void Requisites_AreOutputByObjectSettingPerRole_DataComesFromOrganization() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var card = h.Shell.Card!;
        var org = card.AddOrganization("ООО «Технадзор»", "ОГРН 123, ИНН 456", "Customer");
        var a = card.AddRepresentative(SignatoryRole.CustomerSupervisor, new RepresentativeRequest("Сидоров С.С.", string.Empty, org.Name, "Инженер СК", "Приказ № 1"));
        h.Acts.AddRow();
        var act = h.Acts.CurrentRow!.Act;
        var catalog = h.Acts.Session!.Catalog;

        Assert.Null(AosrDocumentMapper.Map(act, catalog).Signatories[SignatoryRole.CustomerSupervisor].OrganizationRequisites);

        card.RequisitesRoles.Single(r => r.Role == SignatoryRole.CustomerSupervisor).IsOn = true;
        Assert.False(a.IncludeOrganizationRequisites); // в назначение ничего не копируется
        Assert.Equal("ОГРН 123, ИНН 456", AosrDocumentMapper.Map(act, catalog).Signatories[SignatoryRole.CustomerSupervisor].OrganizationRequisites);
    });

    [Fact]
    public void NumberAndSuffix_DefaultSuffixMaskPreviewAndLiveTable() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект", "адрес");
        var card = h.Shell.Card!;
        card.DefaultSuffix = "ЭОМ";
        card.Mask[0].Field = ActNumberFields.Suffix;
        card.Mask[1].Literal = "-";
        card.Mask[1].Field = ActNumberFields.Number;

        Assert.Contains("ЭОМ-1", card.NumberPreview, StringComparison.Ordinal);

        for (int i = 0; i < 11; i++)
        {
            h.Acts.AddRow();
        }

        Assert.Contains("ЭОМ-12", card.NumberPreview, StringComparison.Ordinal);
        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        Assert.Equal(("ЭОМ", 12, "ЭОМ-12"), (row.Act.NumberSuffix, row.Act.NumberBase, row.FinalNumber));

        // Маска меняется — номер в таблице сразу другой (без повторного открытия объекта).
        card.Mask[1].Literal = "/";
        Assert.Equal("ЭОМ/12", row.FinalNumber);

        // Быстрый фильтр по системе.
        row.Suffix = "ВК";
        h.Acts.RefreshSuffixes();
        Assert.Contains("ВК", h.Acts.Suffixes);
        h.Acts.SuffixFilter = "ВК";
        Assert.Equal(1, h.Acts.RowsView.Count);
        h.Acts.SuffixFilter = ActsViewModel.AllSuffixes;
        Assert.Equal(12, h.Acts.RowsView.Count);
    });

    [Fact]
    public void DesignRevision_OldActKeepsItsRevision_NewActsGetNewOne() => Sta(() =>
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-desktop-tests-" + Guid.NewGuid().ToString("N"));
        Guid oldId, actId;
        using (var h = new DesktopHarness(root))
        {
            h.Shell.CreateObject("Объект", "адрес");
            var data = h.Acts.Data!;
            var rd = data.Design.Add(new DesignDocument { ObjectId = h.Acts.Session!.Catalog.Site.Id, Code = "ЭОМ-01", Section = "Электроосвещение", Sheets = "1-5", Revision = "Изм. 0", IssueDate = "01.09.2026" }).Item;
            oldId = rd.Id;
            h.Acts.AddRow();
            actId = h.Acts.CurrentRow!.ActId;
            h.Acts.ActEditor!.AddDesign(rd.Id);
            Assert.Equal("ЭОМ-01 Электроосвещение, л.1-5", h.Acts.ActEditor.Preview.Point2);
            Assert.True(h.Acts.Save());

            var next = data.NewDesignRevision(rd, "Изм. 1");
            next.Sheets = "1-6";
            Assert.True(rd.IsSuperseded);
            Assert.Equal("Изм. 0", rd.Revision);

            h.Acts.AddRow();
            var picker = h.Acts.ActEditor.DesignPicker;
            picker.Refresh();
            Assert.DoesNotContain(picker.Results, i => i.Value == oldId);
            Assert.Contains(picker.Results, i => i.Value == next.Id);
            Assert.True(h.Acts.Save());
            h.Shell.CloseObjectCommand.Execute(null);
        }

        using (var restarted = new DesktopHarness(root))
        {
            restarted.OpenRecent();
            var catalog = restarted.Acts.Session!.Catalog;
            var act = restarted.Acts.Editor.Rows.Single(r => r.ActId == actId).Act;
            var used = catalog.DesignDocument(act.DesignRefs.Single().DesignDocumentId)!;
            Assert.Equal((oldId, "Изм. 0", "1-5", "01.09.2026"), (used.Id, used.Revision, used.Sheets, used.IssueDate));
            Assert.True(used.IsSuperseded);
            Assert.Equal(2, catalog.DesignDocuments.Count);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    });
}
