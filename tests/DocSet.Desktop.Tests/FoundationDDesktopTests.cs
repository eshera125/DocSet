using DocSet.Application.Commands;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

public sealed class FoundationDDesktopTests
{
    [Fact]
    public void DuplicateSelectedRows_uses_copy_options_remembers_choice_and_resets_number_and_status() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Копирование", "Адрес");
        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        row.NumberText = "15";
        row.Suffix = "ВК";
        row.WorkName = "Монтаж трубопровода";
        row.StartDateText = "01.10.2026";
        row.EndDateText = "02.10.2026";
        row.ActDateText = "03.10.2026";
        row.VolumeText = "12,5";
        row.Unit = "м";
        row.IsSelected = true;

        var customOptions = ActCopyOptions.Full with { VolumesAndUnits = false };
        h.Acts.SuppressDialogs = false;
        h.Acts.AskCopyOptions = (count, initial) =>
        {
            Assert.Equal(1, count);
            Assert.True(initial.Dates);
            return customOptions;
        };

        h.ActsSurface.Selected.Add(row);
        h.Acts.DuplicateSelectedRows();

        Assert.Equal(2, h.Acts.Editor.Rows.Count);
        var copy = h.Acts.Editor.Rows[1];
        Assert.NotEqual(row.ActId, copy.ActId);
        Assert.Equal(string.Empty, copy.FinalNumber);
        Assert.Equal(string.Empty, copy.NumberText);
        Assert.Equal(string.Empty, copy.Suffix);
        Assert.Equal("Черновик", copy.Status);
        Assert.False(copy.IsSelected);
        Assert.Equal("01.10.2026", copy.StartDateText);
        Assert.Equal("02.10.2026", copy.EndDateText);
        Assert.Equal("03.10.2026", copy.ActDateText);
        Assert.Equal(string.Empty, copy.VolumeText);
        Assert.Equal(string.Empty, copy.Unit);
        // Настройки запомнены в UiSettings.
        Assert.False(UiSettings.Current.ActCopyOptions.VolumesAndUnits);
    });

    [Fact]
    public void Signed_act_editing_prompts_once_respects_decline_and_preserves_signed_history_on_confirm() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Подписание", "Адрес");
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
        row.WorkName = "Исходные работы";
        row.StartDateText = "01.10.2026";
        row.EndDateText = "02.10.2026";
        row.ActDateText = "03.10.2026";
        row.Act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        row.Act.AddDesign(design.Id, true, true);
        Assert.True(h.Acts.Save());

        // Окончательный выпуск и регистрация подписания.
        h.Acts.GenerateCurrent();
        Assert.NotNull(h.Acts.LastGeneration);
        row.Status = "Подписан";
        Assert.Equal(ActStatus.Signed, row.Act.Status);
        Assert.True(h.Acts.Save());

        // Отказ от редактирования -> акт не изменён и остаётся Подписан.
        int prompts = 0;
        h.Acts.ConfirmOperation = req =>
        {
            prompts++;
            Assert.Equal(ActLifecycleRules.SignedEditConfirmationCode, req.Code);
            return false;
        };
        row.WorkName = "Отменённая правка";
        Assert.Equal(1, prompts);
        Assert.Equal("Исходные работы", row.WorkName);
        Assert.Equal(ActStatus.Signed, row.Act.Status);

        // Подтверждение -> перевод в Черновик (ред. 2), повторные правки в этой редакции не спрашивают снова.
        h.Acts.ConfirmOperation = _ => { prompts++; return true; };
        row.WorkName = "Исправленное наименование";
        Assert.Equal(2, prompts);
        Assert.Equal("Исправленное наименование", row.WorkName);
        Assert.Equal(ActStatus.Draft, row.Act.Status);
        Assert.Equal(2, row.Act.Lifecycle.RevisionNumber);
        Assert.Single(row.Act.Lifecycle.SignedHistory);

        row.Note = "Вторая правка без повторного диалога";
        Assert.Equal(2, prompts);
        Assert.Equal("Вторая правка без повторного диалога", row.Note);
    });

    [Fact]
    public void Draft_generation_works_on_incomplete_act_without_changing_status() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Черновик", "Адрес");
        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        row.NumberText = "";
        row.WorkName = "";

        h.Acts.GenerateCurrentDraft();
        Assert.NotNull(h.Acts.LastGeneration);
        Assert.Equal("Draft", h.Acts.LastGeneration!.Manifest!.ReleaseKind);
        Assert.Equal(ActStatus.Draft, row.Act.Status);
        Assert.Empty(h.Acts.Session!.Repository.LoadGeneratedArtifacts(row.ActId));
    });

    [Fact]
    public void Status_transition_marks_unsaved_changes_and_enables_save_command() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Статусы", "Адрес");
        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        row.WorkName = "Отменяемая работа";
        Assert.True(h.Acts.Save());
        Assert.False(h.Acts.HasUnsavedChanges);
        Assert.False(h.Acts.SaveCommand.CanExecute(null));

        row.Status = ActStatuses.Title(ActStatus.Cancelled);
        Assert.Equal(ActStatus.Cancelled, row.Act.Status);
        Assert.True(h.Acts.HasUnsavedChanges);
        Assert.True(h.Acts.SaveCommand.CanExecute(null));
        Assert.True(h.Acts.Save());
        Assert.Equal(ActStatus.Cancelled, h.Acts.Session!.Repository.LoadAct(row.ActId)!.Status);
    });
}
