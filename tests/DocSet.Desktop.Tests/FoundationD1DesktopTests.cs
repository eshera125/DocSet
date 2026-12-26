using DocSet.Application.Commands;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

/// <summary>
/// Регрессионные Desktop-тесты Foundation D.1 (D-03, D-08, D-09 и режимы пакетного выпуска):
/// отсутствие двойного создания копий, запрет редактирования отменённых актов,
/// обновление статуса в «Готов» после окончательного выпуска и явное разграничение смешанного и чисто чернового пакетного режима.
/// </summary>
public sealed class FoundationD1DesktopTests
{
    [Fact]
    public void BatchReleaseWindow_explicitly_communicates_mixed_DraftsAllowed_and_pure_DraftOnly_modes() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Batch UI", "Адрес");
        var session = h.Acts.Session!;
        var site = session.Catalog.Site;
        var org = new Organization { Name = "ООО «Подрядчик»" };
        var person = new Person { FullName = "Инженеров И.И." };
        var assignment = new PersonAssignment { PersonId = person.Id, OrganizationId = org.Id, ObjectId = site.Id, Position = "Инженер" };
        session.Catalog.AddOrganization(org);
        session.Catalog.AddPerson(person);
        session.Catalog.AddAssignment(assignment);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1", Section = "ВК" };
        session.Catalog.AddDesignDocument(design);

        var readyAct = session.Commands.CreateAct().Value!;
        readyAct.NumberBase = 1;
        readyAct.WorkName = "Готовая работа";
        readyAct.StartDate = new DateOnly(2026, 10, 1);
        readyAct.EndDate = new DateOnly(2026, 10, 2);
        readyAct.ActDate = new DateOnly(2026, 10, 3);
        readyAct.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        readyAct.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        readyAct.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        readyAct.AddDesign(design.Id, true, true);

        var draftAct = session.Commands.CreateAct().Value!;
        draftAct.NumberBase = 2;
        draftAct.WorkName = "Неготовая работа";

        Assert.True(session.Commands.SaveWorkingSet(
            new LibraryChanges([], [], [org], [person], [], [], []),
            session.Catalog,
            [readyAct, draftAct],
            [readyAct, draftAct],
            []).IsSuccess);

        var plan = session.Generation.PlanBatch([readyAct.Id, draftAct.Id]);
        string mixedText = BatchReleaseWindow.DescribeMode(BatchReleaseMode.DraftsAllowed, plan);
        Assert.Contains("Смешанный режим", mixedText);
        Assert.Contains("готовые акты (1) выпускаются официально", mixedText);
        Assert.Contains("неготовые (1) — черновиками", mixedText);

        string draftOnlyText = BatchReleaseWindow.DescribeMode(BatchReleaseMode.DraftOnly, plan);
        Assert.Contains("Исключительно черновое формирование", draftOnlyText);
        Assert.Contains("официальный выпуск не регистрируется", draftOnlyText);
    });
    [Fact]
    public void D08_D09_D03_Desktop_uses_single_command_source_blocks_cancelled_edits_and_sets_Ready_on_release() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("D1 Desktop", "Адрес");
        var session = h.Acts.Session!;
        var site = session.Catalog.Site;
        var org = new Organization { Name = "ООО «Подрядчик»" };
        var person = new Person { FullName = "Инженеров И.И." };
        var assignment = new PersonAssignment { PersonId = person.Id, OrganizationId = org.Id, ObjectId = site.Id, Position = "Инженер" };
        session.Catalog.AddOrganization(org);
        session.Catalog.AddPerson(person);
        session.Catalog.AddAssignment(assignment);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1", Section = "ВК" };
        session.Catalog.AddDesignDocument(design);

        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        row.NumberText = "1";
        row.WorkName = "Работы для выпуска";
        row.StartDateText = "01.10.2026";
        row.EndDateText = "02.10.2026";
        row.ActDateText = "03.10.2026";
        row.Act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        row.Act.AddDesign(design.Id, true, true);
        Assert.True(h.Acts.Save());

        // D-09: Окончательный выпуск переводит строку и сохранённый акт в статус «Готов»!
        h.Acts.GenerateCurrent();
        Assert.Equal(ActStatus.Ready, row.Act.Status);
        Assert.Equal("Готов", row.Status);

        // D-08: Копирование через UI не создаёт повторного набора идентификаторов — Undo/Redo сохраняет тот же ActId!
        h.ActsSurface.Selected.Clear();
        h.ActsSurface.Selected.Add(row);
        h.Acts.DuplicateSelectedRows();
        Assert.Equal(2, h.Acts.Editor.Rows.Count);
        var copiedRow = h.Acts.Editor.Rows[1];
        Guid copiedId = copiedRow.ActId;
        Assert.NotEqual(row.ActId, copiedId);
        Assert.True(h.Acts.Editor.Undo());
        Assert.Single(h.Acts.Editor.Rows);
        Assert.True(h.Acts.Editor.Redo());
        Assert.Equal(copiedId, h.Acts.Editor.Rows[1].ActId);
        Assert.True(h.Acts.Editor.Undo());

        // D-03: Отменённый акт нельзя редактировать в таблице или массовыми параметрами без возврата в Черновик!
        row.Status = "Отменён";
        Assert.Equal(ActStatus.Cancelled, row.Act.Status);
        row.WorkName = "Запрещённая правка отменённого акта";
        Assert.Equal("Работы для выпуска", row.WorkName);
        h.Acts.ApplyParameters([row], "9", "ОВ", "Окраска");
        Assert.NotEqual("9", row.Act.Copies);
    });
}
