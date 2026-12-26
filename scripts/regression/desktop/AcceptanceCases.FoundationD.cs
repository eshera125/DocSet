using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Workspace;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public void ActCopyOptions()
    {
        var location = Seed("Copy options");
        Guid sourceId;
        DateOnly start = new(2026, 10, 1);
        DateOnly end = new(2026, 10, 2);
        DateOnly actDate = new(2026, 10, 3);
        using (var session = Read(_workspace, location))
        {
            var seeded = SeedFoundationDReadyAct(session, 10, "Original copyable work", actDate);
            seeded.Act.StartDate = start;
            seeded.Act.EndDate = end;
            seeded.Act.ActDate = actDate;
            seeded.Act.Quantity = 42.5m;
            seeded.Act.Unit = "м";
            seeded.Act.Note = "Synthetic note";
            seeded.Act.ManualAppendices = "Manual app";
            sourceId = seeded.Act.Id;
            session.Save(NoLibraryChanges, new([seeded.Act], [], session.Catalog));
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        var cell = SelectCell(main, grid, 0, 5);
        OpenContextMenu(desktop.Process, main, cell, "Копировать акты…");

        var dialog = Window(desktop.Process, "Копирование акта");
        var datesBox = Find(dialog, "CopyDates");
        var materialsBox = Find(dialog, "CopyMaterials");
        var materialDocsBox = Find(dialog, "CopyMaterialDocuments");
        var volumesBox = Find(dialog, "CopyVolumes");
        var protocolsBox = Find(dialog, "CopyProtocols");
        var signatoriesBox = Find(dialog, "CopySignatories");
        var basicBox = Find(dialog, "CopyBasicRequisites");

        Require(IsChecked(datesBox) && IsChecked(materialsBox) && IsChecked(materialDocsBox),
            "Default copy dialog options must include dates, materials and material documents.");

        // Проверка «Снять всё» / «Выбрать всё».
        Invoke(dialog, "ClearAllCopyOptions");
        Until("all options cleared", () => !IsChecked(basicBox) && !IsChecked(datesBox) && !IsChecked(materialsBox) && !materialDocsBox.Current.IsEnabled);
        Invoke(dialog, "SelectAllCopyOptions");
        Until("all options selected", () => IsChecked(basicBox) && IsChecked(datesBox) && IsChecked(materialsBox) && IsChecked(materialDocsBox) && materialDocsBox.Current.IsEnabled);

        // Проверка зависимости Материалы -> Документы материалов.
        SetChecked(materialsBox, false);
        Until("material documents disabled when materials unchecked", () => !IsChecked(materialDocsBox) && !materialDocsBox.Current.IsEnabled);
        SetChecked(materialsBox, true);
        Until("material documents enabled when materials re-checked", () => materialDocsBox.Current.IsEnabled);
        SetChecked(materialDocsBox, true);

        // Частичный выбор: без объёмов, без протоколов, без подписантов; даты и схемы/РД/материалы сохраняем.
        SetChecked(volumesBox, false);
        SetChecked(protocolsBox, false);
        SetChecked(signatoriesBox, false);
        int dialogHandle = dialog.Current.NativeWindowHandle;
        Invoke(dialog, "ConfirmCopyActs");
        Until("copy dialog closed", () => !WindowVisible(dialogHandle));

        Until("copied row added", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 2);
        Save(main, location);

        // Повторное открытие диалога подтверждает запоминание последних настроек.
        var cellAgain = SelectCell(main, grid, 0, 5);
        OpenContextMenu(desktop.Process, main, cellAgain, "Копировать акты…");
        var remembered = Window(desktop.Process, "Копирование акта");
        Require(IsChecked(Find(remembered, "CopyDates")) &&
                !IsChecked(Find(remembered, "CopyVolumes")) &&
                !IsChecked(Find(remembered, "CopyProtocols")) &&
                !IsChecked(Find(remembered, "CopySignatories")),
            "Copy dialog did not remember the last selected options.");
        int rememberedHandle = remembered.Current.NativeWindowHandle;
        Invoke(remembered, "CancelCopyActs");
        Until("remembered dialog closed", () => !WindowVisible(rememberedHandle));

        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        Require(saved.InitialActs.Count == 2, "Expected 2 acts in SQLite after copy.");
        var original = saved.InitialActs.Single(a => a.Id == sourceId);
        var copy = saved.InitialActs.Single(a => a.Id != sourceId);
        Require(original.NumberBase == 10 && original.Quantity == 42.5m && original.Signatories.Count > 0,
            "Original act was unexpectedly modified.");
        Require(copy.NumberBase is null && copy.NumberSuffix == "" && copy.Status == ActStatus.Draft,
            "Copied act must be Draft with empty number.");
        Require(copy.StartDate == start && copy.EndDate == end && copy.ActDate == actDate,
            "Copied act must preserve all three business dates.");
        Require(copy.Quantity is null && copy.Unit == "", "Unchecked volumes were copied.");
        Require(copy.Signatories.Count == 0, "Unchecked signatories were copied.");
        Require(copy.Materials.Count == 1 && copy.Materials[0].DocumentIds.Count == 1, "Checked materials/documents were not copied.");
        Require(copy.DesignRefs.Count == 1, "Checked design documents were not copied.");
        Require(copy.SupportingDocumentIds.Count == 1 &&
                saved.Catalog.SupportingDocument(copy.SupportingDocumentIds[0])?.Kind == SupportingDocumentKind.ExecutiveScheme,
            "Expected only executive scheme (not protocol) to be copied.");
        Require(copy.Lifecycle.ReleaseHistory.Count == 0 && copy.Lifecycle.SignedHistory.Count == 0,
            "Release or signing history leaked into copy.");
    }

    public void ActCopyIndependence()
    {
        var location = Seed("Copy independence");
        Guid sourceId;
        string originalKitPath, originalKitHash;
        int filesBefore;
        using (var session = Read(_workspace, location))
        {
            var seeded = SeedFoundationDReadyAct(session, 15, "Signed original act");
            sourceId = seeded.Act.Id;
            session.Save(NoLibraryChanges, new([seeded.Act], [], session.Catalog));
            var release = session.Commands.ReleaseFinal(sourceId);
            Require(release.IsSuccess, "Seed final release failed.");
            originalKitPath = release.Value!.FullPath;
            originalKitHash = Hash(originalKitPath);

            var releasedAct = session.Repository.LoadAct(sourceId)!;
            Require(session.Commands.RegisterActSigning(releasedAct, [releasedAct]).IsSuccess, "Seed signing failed.");
            session.Save(NoLibraryChanges, new([releasedAct], [], session.Catalog));
            filesBefore = Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).Length;
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        OpenContextMenu(desktop.Process, main, SelectCell(main, grid, 0, 5), "Копировать акты…");
        var dialog = Window(desktop.Process, "Копирование акта");
        Invoke(dialog, "SelectAllCopyOptions");
        int handle = dialog.Current.NativeWindowHandle;
        Invoke(dialog, "ConfirmCopyActs");
        Until("copy dialog closed", () => !WindowVisible(handle));
        Until("second row created", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 2);

        // Редактируем копию (строка 1): наименование работ и собственный номер 16.
        EditCell(main, grid, 1, 5, "Independent edited copy");
        EditCell(main, grid, 1, 3, "16");
        Save(main, location);
        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        var original = saved.InitialActs.Single(a => a.Id == sourceId);
        var copy = saved.InitialActs.Single(a => a.Id != sourceId);
        Require(original.WorkName == "Signed original act" && original.NumberBase == 15 && original.Status == ActStatus.Signed &&
                original.Lifecycle.CurrentSigning is not null, "Original signed act changed after editing copy.");
        Require(copy.WorkName == "Independent edited copy" && copy.NumberBase == 16 && copy.Status == ActStatus.Draft &&
                copy.Lifecycle.CurrentSigning is null && copy.Lifecycle.ReleaseHistory.Count == 0,
            "Copied act did not save independently.");
        Require(Hash(originalKitPath) == originalKitHash, "Historical kit bytes changed after copying/editing.");
        Require(Directory.GetFiles(location.FilesFolder, "*", SearchOption.AllDirectories).Length == filesBefore,
            "Copying an act unexpectedly duplicated canonical file blobs.");
    }

    public void ConstructionNumberUniqueness()
    {
        var site = _workspace.CreateConstructionSite("Unique numbers construction");
        var contractorA = _workspace.SetConstructionSite(Seed("Contractor A"), site.Id);
        var contractorB = _workspace.SetConstructionSite(Seed("Contractor B"), site.Id);
        using (var sA = Read(_workspace, contractorA))
        {
            var actA = new Act { ObjectId = sA.Catalog.Site.Id, NumberBase = null, WorkName = "Work A", StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 2), ActDate = new(2026, 10, 3) };
            sA.Save(NoLibraryChanges, new([actA], [], sA.Catalog));
        }
        using (var sB = Read(_workspace, contractorB))
        {
            var actB = new Act { ObjectId = sB.Catalog.Site.Id, NumberBase = null, WorkName = "Work B", StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 2), ActDate = new(2026, 10, 3) };
            sB.Save(NoLibraryChanges, new([actB], [], sB.Catalog));
        }

        var left = Start();
        var right = Start();
        Open(left.Main, contractorA.Name);
        Open(right.Main, contractorB.Name);
        ShowActs(left.Main);
        ShowActs(right.Main);

        var gridA = Find(left.Main, "ActsGrid");
        var gridB = Find(right.Main, "ActsGrid");

        // Окно 1 занимает № 101 и сохраняет.
        EditCell(left.Main, gridA, 0, 3, "101");
        Save(left.Main, contractorA);

        // Окно 2 пытается занять тот же № 101 -> получает конфликт строительства, ревизия БД B не растёт.
        long revB = Revision(contractorB);
        EditCell(right.Main, gridB, 0, 3, "101");
        Invoke(right.Main, "SaveObject");
        var conflict = Notice(right.Process, "уже занят");
        Require(Text(conflict).Contains(contractorA.Name, StringComparison.OrdinalIgnoreCase),
            "Conflict dialog did not identify the conflicting contractor database.");
        int conflictHandle = conflict.Current.NativeWindowHandle;
        Invoke(conflict, "2");
        Until("conflict notice closed", () => !WindowVisible(conflictHandle));
        Require(Revision(contractorB) == revB, "Conflicting number save unexpectedly modified Contractor B SQLite.");

        // Назначаем свободный № 102 в окне 2 -> сохранение проходит.
        EditCell(right.Main, gridB, 0, 3, "102");
        Save(right.Main, contractorB);

        Close(left.Process, left.Main);
        Close(right.Process, right.Main);

        using var savedA = Read(_workspace, contractorA);
        using var savedB = Read(_workspace, contractorB);
        Require(savedA.InitialActs.Single().NumberBase == 101 && savedB.InitialActs.Single().NumberBase == 102,
            "Persisted numbers across construction databases do not match.");
    }

    public void SignedActEditing()
    {
        var location = Seed("Signed editing");
        Guid actId;
        string rev1Path, rev1Hash;
        using (var session = Read(_workspace, location))
        {
            var seeded = SeedFoundationDReadyAct(session, 20, "Signed original work");
            actId = seeded.Act.Id;
            session.Save(NoLibraryChanges, new([seeded.Act], [], session.Catalog));
            var release = session.Commands.ReleaseFinal(actId);
            Require(release.IsSuccess, "Seed final release failed.");
            rev1Path = release.Value!.FullPath;
            rev1Hash = Hash(rev1Path);

            var released = session.Repository.LoadAct(actId)!;
            Require(session.Commands.RegisterActSigning(released, [released], "Initial signing").IsSuccess, "Seed signing failed.");
            session.Save(NoLibraryChanges, new([released], [], session.Catalog));
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        SelectCell(main, grid, 0, 5);
        OpenActEditor(main);
        Until("lifecycle summary shows signed rev 1", () =>
        {
            var text = Find(main, "ActLifecycleSummary").Current.Name;
            return text.Contains("Подписан", StringComparison.OrdinalIgnoreCase) && text.Contains("Редакция 1", StringComparison.OrdinalIgnoreCase);
        });
        CloseActEditorIfCompact(main);

        // 1. Попытка правки подписанного акта с отказом (Cancel = "2") оставляет статус и текст без изменений.
        grid = Find(main, "ActsGrid");
        StartCellEditAndCommit(main, grid, 0, 5, "Declined signed edit");
        var declinePrompt = Notice(desktop.Process, "Подписан", "DocSet — Редактирование подписанного акта");
        int declineHandle = declinePrompt.Current.NativeWindowHandle;
        Invoke(declinePrompt, "2");
        Until("decline prompt closed", () => !WindowVisible(declineHandle));
        Require(Text(grid).Contains("Signed original work") && !Text(grid).Contains("Declined signed edit"),
            "Declined signed edit modified the act.");
        OpenActEditor(main);
        Require(Find(main, "ActLifecycleSummary").Current.Name.Contains("Подписан", StringComparison.OrdinalIgnoreCase),
            "Declined signed edit changed the signed status.");
        CloseActEditorIfCompact(main);

        // 2. Попытка правки с подтверждением (OK = "1") переводит в Черновик ред. 2.
        grid = Find(main, "ActsGrid");
        StartCellEditAndCommit(main, grid, 0, 5, "Corrected signed work");
        var confirmPrompt = Notice(desktop.Process, "Черновик", "DocSet — Редактирование подписанного акта");
        int confirmHandle = confirmPrompt.Current.NativeWindowHandle;
        Invoke(confirmPrompt, "1");
        Until("confirm prompt closed", () => !WindowVisible(confirmHandle));
        Until("confirmed edit applied", () => Text(grid).Contains("Corrected signed work"));
        OpenActEditor(main);
        Until("lifecycle moved to Draft rev 2", () =>
            Find(main, "ActLifecycleSummary").Current.Name.Contains("Черновик", StringComparison.OrdinalIgnoreCase) &&
            Find(main, "ActLifecycleSummary").Current.Name.Contains("Редакция 2", StringComparison.OrdinalIgnoreCase));
        CloseActEditorIfCompact(main);

        Until("acts grid returns after closing compact editor", () => Locate(main, "ActsGrid") is not null);

        grid = Find(main, "ActsGrid");
        var editedCell = SelectCell(main, grid, 0, 5);
        Keys(main, editedCell, Key.LeftCtrl, Key.Z);
        Until("unsaved field edit undone", () => Text(grid).Contains("Signed original work"));
        Keys(main, editedCell, Key.LeftCtrl, Key.Z);
        OpenActEditor(main);
        Until("signed baseline restored", () =>
            Find(main, "ActLifecycleSummary").Current.Name.Contains("Редакция 1 · Статус: Подписан", StringComparison.OrdinalIgnoreCase));
        CloseActEditorIfCompact(main);
        editedCell = SelectCell(main, Find(main, "ActsGrid"), 0, 5);
        Keys(main, editedCell, Key.LeftCtrl, Key.Y);
        var repeatPrompt = Notice(desktop.Process, "Черновик", "DocSet — Редактирование подписанного акта");
        int repeatHandle = repeatPrompt.Current.NativeWindowHandle;
        Invoke(repeatPrompt, "1");
        Until("fresh confirmation closed", () => !WindowVisible(repeatHandle));
        Keys(main, editedCell, Key.LeftCtrl, Key.Y);
        Until("field edit redone after new confirmation", () => Text(grid).Contains("Corrected signed work"));

        // 3. Повторное редактирование в той же рабочей редакции НЕ вызывает повторного подтверждения.
        grid = Find(main, "ActsGrid");
        EditCell(main, grid, 0, 5, "Corrected signed work v2");
        Save(main, location);
        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        var act = saved.InitialActs.Single();
        Require(act.Id == actId, "ActId changed during signed correction.");
        Require(act.Status == ActStatus.Draft && act.Lifecycle.RevisionNumber == 2, "Expected Draft revision 2 in SQLite.");
        Require(act.Lifecycle.CurrentSigning is null && act.Lifecycle.SignedHistory.Count == 1 && act.Lifecycle.Corrections.Count == 1,
            "Signed history or correction audit trail was lost.");
        Require(act.WorkName == "Corrected signed work v2", "Second edit was not persisted.");
        Require(Hash(rev1Path) == rev1Hash, "Historical signed kit bytes changed.");
    }

    public void DraftDocumentGeneration()
    {
        var location = Seed("Draft generation");
        Guid actId, readyCandidateId;
        using (var session = Read(_workspace, location))
        {
            var incomplete = new Act
            {
                ObjectId = session.Catalog.Site.Id,
                NumberBase = null,
                WorkName = "Incomplete draft work",
                Status = ActStatus.Draft,
            };
            actId = incomplete.Id;
            var readySeeded = SeedFoundationDReadyAct(session, 25, "Ready candidate kept as draft");
            readyCandidateId = readySeeded.Act.Id;
            session.Save(NoLibraryChanges, new([incomplete, readySeeded.Act], [], session.Catalog));
        }

        string batchDraftOut = Directory.CreateDirectory(Path.Combine(_workspace.Root, "Batch drafts only")).FullName;
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        SelectCell(main, Find(main, "ActsGrid"), 0, 5);
        OpenActEditor(main);
        var timing = Stopwatch.StartNew();
        Invoke(main, "GenerateDraftButton");

        string draftDocx = WaitPublishedKitDocx(location.GeneratedDraftsFolder, "Draft");
        driver.Trace($"Single draft generation to published DOCX: {timing.Elapsed.TotalMilliseconds:F1} ms");
        Require(OfficeText(draftDocx, "word/document.xml").Contains("Incomplete draft work"),
            "Draft DOCX does not contain current working act text.");
        Require(!Directory.Exists(location.GeneratedActsFolder) ||
                Directory.GetFiles(location.GeneratedActsFolder, "*.docx", SearchOption.AllDirectories).Length == 0,
            "Draft generation wrote into official generated/acts folder.");

        // Проверка 3-шагового мастера пакетного выпуска: явное описание смешанного режима DraftsAllowed и чисто черновой режим DraftOnly.
        var batch = OpenBatchPick(desktop);
        Choose(Find(batch, "Mode"), "Разрешить черновики");
        Until("mixed mode description shown", () =>
        {
            string desc = Find(batch, "ModeDescription").Current.Name;
            return desc.Contains("Смешанный режим", StringComparison.OrdinalIgnoreCase) &&
                   desc.Contains("выпускаются официально", StringComparison.OrdinalIgnoreCase) &&
                   desc.Contains("черновиками", StringComparison.OrdinalIgnoreCase);
        });

        Choose(Find(batch, "Mode"), "Только черновики (без официального выпуска)");
        Until("draft-only mode description shown", () =>
            Find(batch, "ModeDescription").Current.Name.Contains("официальный выпуск не регистрируется", StringComparison.OrdinalIgnoreCase));
        Invoke(batch, "Обзор…", byName: true);
        FolderOrFile(desktop.Process, "Папка назначения для выпусков АОСР", batchDraftOut);
        timing.Restart();
        Invoke(batch, "ReviewNext");
        Until("draft-only preflight ready", () => Locate(batch, "Generate", enabled: true) is not null, 45);
        Invoke(batch, "Generate");
        var verifiedOutput = Wait("completed draft-only batch", () => Locate(batch, "VerifyOutput", enabled: true), 60);
        driver.Trace($"Two drafts to verifiable batch: {timing.Elapsed.TotalMilliseconds:F1} ms");
        Invoke(verifiedOutput);
        Until("verified draft-only batch checksums", () => Text(batch).Contains("Контрольные суммы совпали"), 30);
        Require(Directory.GetFiles(batchDraftOut, "*.docx", SearchOption.AllDirectories).Length == 2,
            "DraftOnly batch did not produce draft DOCX files for both acts.");
        CloseBatch(batch);

        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        var act = saved.Repository.LoadAct(actId)!;
        var readyCandidate = saved.Repository.LoadAct(readyCandidateId)!;
        Require(act.Status == ActStatus.Draft && act.Lifecycle.CurrentRelease is null &&
                ((IActInputVersions)saved.Repository).LoadActInput(actId) is null &&
                saved.Repository.LoadGeneratedArtifacts(actId).Count == 0,
            "Draft generation modified official release state or pinned inputs.");
        Require(readyCandidate.Status == ActStatus.Draft &&
                readyCandidate.Lifecycle.CurrentRelease is null &&
                readyCandidate.Lifecycle.ReleaseHistory.Count == 0 &&
                ((IActInputVersions)saved.Repository).LoadActInput(readyCandidateId) is null &&
                saved.Repository.LoadGeneratedArtifacts(readyCandidateId).Count == 0 &&
                (!Directory.Exists(location.GeneratedActsFolder) ||
                 Directory.GetFiles(location.GeneratedActsFolder, "*.docx", SearchOption.AllDirectories).Length == 0),
            "DraftOnly batch unexpectedly registered an official release or altered ready act history/status.");
    }

    public void FinalReleaseValidation()
    {
        var location = Seed("Final validation");
        Guid actId;
        using (var session = Read(_workspace, location))
        {
            var seeded = SeedFoundationDReadyAct(session, 30, "Validated release work", new DateOnly(2026, 10, 12));
            seeded.Act.StartDate = new DateOnly(2026, 10, 10);
            seeded.Act.EndDate = new DateOnly(2026, 10, 5); // Нарушение хронологии: окончание раньше начала!
            actId = seeded.Act.Id;
            session.Save(NoLibraryChanges, new([seeded.Act], [], session.Catalog));
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        var grid = Find(main, "ActsGrid");
        SelectCell(main, grid, 0, 5);
        OpenActEditor(main);

        // 1. Попытка окончательного выпуска блокируется уровнем 3.
        Invoke(main, "ReleaseFinalButton");
        var blocked = Notice(desktop.Process, "Окончательный выпуск остановлен");
        Require(Text(blocked).Contains("раньше", StringComparison.OrdinalIgnoreCase),
            "Blocked release notice did not report the chronology error.");
        int blockedHandle = blocked.Current.NativeWindowHandle;
        Invoke(blocked, "2");
        Until("blocked release notice closed", () => !WindowVisible(blockedHandle));
        Require(!Directory.Exists(location.GeneratedActsFolder) ||
                Directory.GetFiles(location.GeneratedActsFolder, "*.docx", SearchOption.AllDirectories).Length == 0,
            "Blocked release created an official DOCX.");

        // 2. Исправляем дату окончания в карточке акта и сохраняем -> выпуск проходит.
        Value(main, "ActEndDate", "11.10.2026");
        Focus(main, Find(main, "ActWorkName"));
        Save(main, location);
        Invoke(main, "ReleaseFinalButton");

        string officialDocx = WaitPublishedKitDocx(location.GeneratedActsFolder, "Final");
        Require(OfficeText(officialDocx, "word/document.xml").Contains("Validated release work"),
            "Official DOCX misses act content.");
        Until("lifecycle summary shows Ready status after final release", () =>
            Find(main, "ActLifecycleSummary").Current.Name.Contains("Готов", StringComparison.OrdinalIgnoreCase));

        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        var act = saved.Repository.LoadAct(actId)!;
        Require(act.Status == ActStatus.Ready &&
                act.Lifecycle.CurrentRelease is not null &&
                ((IActInputVersions)saved.Repository).LoadActInput(actId) is not null,
            "Official release did not persist Ready status, lifecycle release record or pinned input.");
    }

    public void HistoricalRevisionRelease()
    {
        var location = Seed("Historical revision");
        Guid actId;
        string rev1Path, rev1Hash;
        using (var session = Read(_workspace, location))
        {
            var seeded = SeedFoundationDReadyAct(session, 40, "Historical revision V1");
            actId = seeded.Act.Id;
            session.Save(NoLibraryChanges, new([seeded.Act], [], session.Catalog));

            var release1 = session.Commands.ReleaseFinal(actId);
            Require(release1.IsSuccess, "Release 1 failed.");
            rev1Path = release1.Value!.FullPath;
            rev1Hash = Hash(rev1Path);

            var act1 = session.Repository.LoadAct(actId)!;
            Require(session.Commands.RegisterActSigning(act1, [act1]).IsSuccess, "Signing rev 1 failed.");
            var prompt = session.Commands.BeginSignedCorrection(act1);
            Require(session.Commands.BeginSignedCorrection(act1, prompt.Confirmation!.Fingerprint, "Revision 2 update").IsSuccess,
                "Correction to rev 2 failed.");
            act1.WorkName = "Historical revision V2";
            session.Save(NoLibraryChanges, new([act1], [], session.Catalog));

            var release2 = session.Commands.ReleaseFinal(actId);
            Require(release2.IsSuccess, "Release 2 failed.");
        }

        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        SelectCell(main, Find(main, "ActsGrid"), 0, 5);
        OpenActEditor(main);
        Invoke(main, "OutlineExtra");

        var list = Find(main, "HistoricalRevisionsList");
        var rev1Item = Wait("historical revision 1 item", () => list.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>()
            .FirstOrDefault(item => Text(item).Contains("Ред. 1", StringComparison.Ordinal) || item.Current.Name.Contains("Ред. 1", StringComparison.Ordinal)));
        Select(rev1Item);
        Invoke(main, "ReproduceHistoricalButton");

        string historicalDocx = WaitPublishedKitDocx(location.GeneratedHistoricalFolder, "Historical");
        string text = OfficeText(historicalDocx, "word/document.xml");
        Require(text.Contains("Historical revision V1") && !text.Contains("Historical revision V2"),
            "Reproduced historical DOCX did not render revision 1 content.");
        Require(Hash(rev1Path) == rev1Hash, "Reproducing historical revision altered the original revision 1 kit bytes.");

        Close(desktop.Process, main);

        using var saved = Read(_workspace, location);
        Require(saved.Repository.LoadAct(actId)!.WorkName == "Historical revision V2",
            "Reproducing historical revision unexpectedly overwrote current revision 2.");
    }

    private (Act Act, PersonAssignment Assignment, SupportingDocument Scheme, SupportingDocument Protocol, ObjectMaterial Material, MaterialDocument MaterialDoc, DesignDocument Design)
        SeedFoundationDReadyAct(ObjectSession session, int number, string workName, DateOnly? actDate = null)
    {
        var site = session.Catalog.Site;
        var org = session.Catalog.Organizations.FirstOrDefault() ?? new Organization { Name = "Synthetic Contractor LLC", Requisites = "TIN 7700000001" };
        if (session.Catalog.Organization(org.Id) is null) session.Catalog.AddOrganization(org);
        site.CustomerId ??= org.Id;
        site.GeneralContractorId ??= org.Id;

        var person = session.Catalog.Persons.FirstOrDefault() ?? new Person { FullName = "Synthetic Engineer" };
        if (session.Catalog.Person(person.Id) is null) session.Catalog.AddPerson(person);

        var date = actDate ?? new DateOnly(2026, 10, 3);
        var assignment = session.Catalog.Assignments.FirstOrDefault() ?? new PersonAssignment
        {
            PersonId = person.Id,
            OrganizationId = org.Id,
            ObjectId = site.Id,
            Position = "Engineer",
            AuthorityDocument = "Order 1",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
            RoleHints = { SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor },
        };
        if (session.Catalog.Assignment(assignment.Id) is null) session.Catalog.AddAssignment(assignment);

        var data = new ObjectData(session.Catalog, () => [], session.Files, session.Location.Folder, session.Library.Folder, session.ConstructionDesign);
        var card = session.Catalog.Materials.FirstOrDefault() ?? data.CreateCard("Synthetic steel pipe");
        var om = session.Catalog.ObjectMaterials.FirstOrDefault() ?? data.AddToObject(card);
        MaterialDocument matDoc;
        if (om.Documents.Count == 0)
        {
            matDoc = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "P-" + number, SheetCount = 1 };
            om.Documents.Add(matDoc);
            data.AttachFile(matDoc, Pdf($"passport-{number}-{Guid.NewGuid():N}.pdf", "Synthetic passport " + number));
        }
        else
        {
            matDoc = om.Documents[0];
        }

        var designFile = session.Files.Import(Pdf($"design-{number}-{Guid.NewGuid():N}.pdf", "Synthetic design " + number), session.Location.Folder);
        var design = new DesignDocument
        {
            ObjectId = site.Id,
            Code = "RD-" + number,
            Section = "Section",
            Revision = "1",
            FilePath = designFile.RelativePath,
            FileHash = designFile.Hash,
        };
        session.Catalog.AddDesignDocument(design);

        var schemeFile = session.Files.Import(Pdf($"scheme-{number}-{Guid.NewGuid():N}.pdf", "Synthetic scheme " + number), session.Location.Folder);
        var scheme = new SupportingDocument
        {
            ObjectId = site.Id,
            Kind = SupportingDocumentKind.ExecutiveScheme,
            Number = "ES-" + number,
            Title = "Scheme " + number,
            Date = date,
            SheetCount = 1,
            FilePath = schemeFile.RelativePath,
            FileHash = schemeFile.Hash,
        };
        session.Catalog.AddSupportingDocument(scheme);

        var protoFile = session.Files.Import(Pdf($"proto-{number}-{Guid.NewGuid():N}.pdf", "Synthetic protocol " + number), session.Location.Folder);
        var protocol = new SupportingDocument
        {
            ObjectId = site.Id,
            Kind = SupportingDocumentKind.TestReport,
            Number = "TR-" + number,
            Title = "Protocol " + number,
            Date = date,
            SheetCount = 1,
            FilePath = protoFile.RelativePath,
            FileHash = protoFile.Hash,
        };
        session.Catalog.AddSupportingDocument(protocol);

        var act = new Act
        {
            ObjectId = site.Id,
            NumberBase = number,
            WorkName = workName,
            StartDate = date.AddDays(-2),
            EndDate = date.AddDays(-1),
            ActDate = date,
            Copies = "3",
        };
        act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id, true, true);
        act.AddMaterial(om.Id, [matDoc.Id]);
        act.SupportingDocumentIds.AddRange([scheme.Id, protocol.Id]);
        return (act, assignment, scheme, protocol, om, matDoc, design);
    }

    private static bool IsChecked(AutomationElement checkBox) =>
        ((TogglePattern)checkBox.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On;

    private static void SetChecked(AutomationElement checkBox, bool desired)
    {
        var toggle = (TogglePattern)checkBox.GetCurrentPattern(TogglePattern.Pattern);
        if ((toggle.Current.ToggleState == ToggleState.On) != desired)
        {
            toggle.Toggle();
            Until($"checkbox state {desired}", () => (toggle.Current.ToggleState == ToggleState.On) == desired);
        }
    }

    private static void CloseActEditorIfCompact(AutomationElement main)
    {
        if (Locate(main, "DetailsSwitch") is { } toggle && toggle.Current.Name == "К реестру")
        {
            Invoke(toggle);
            Until("acts grid visible", () => Locate(main, "ActsGrid") is not null);
        }
    }

    private static string WaitPublishedKitDocx(string areaFolder, string expectedReleaseKind) =>
        Wait($"published {expectedReleaseKind} kit", () =>
        {
            if (!Directory.Exists(areaFolder)) return null;
            foreach (string kitDir in Directory.EnumerateDirectories(areaFolder))
            {
                string name = Path.GetFileName(kitDir);
                if (name.StartsWith(".incomplete-", StringComparison.OrdinalIgnoreCase)) continue;
                string manifestPath = Path.Combine(kitDir, ".docset-kit.json");
                if (!File.Exists(manifestPath)) continue;
                var manifest = JsonSerializer.Deserialize<KitManifest>(File.ReadAllText(manifestPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (manifest is null || !string.Equals(manifest.ReleaseKind, expectedReleaseKind, StringComparison.Ordinal))
                    continue;
                string? docx = Directory.EnumerateFiles(kitDir, "*.docx").FirstOrDefault();
                if (docx is not null) return docx;
            }
            return null;
        }, 30);

    private static void StartCellEditAndCommit(AutomationElement main, AutomationElement grid, int row, int column, string value)
    {
        var cell = SelectCell(main, grid, row, column);
        Keys(main, cell, Key.F2);
        var editor = Wait("active grid editor", () => AutomationElement.FocusedElement is { } focus &&
            focus.Current.ControlType == ControlType.Edit && focus.Current.ProcessId == main.Current.ProcessId ? focus : null);
        ((ValuePattern)editor.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Until("grid editor contains input", () => Value(editor) == value);
        Keys(main, editor, Key.Enter);
    }
}
