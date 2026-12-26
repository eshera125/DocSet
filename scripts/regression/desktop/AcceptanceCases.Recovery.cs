using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Workspace;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    private const string RecoveryTitle = "DocSet — резервирование и восстановление";

    public void DraftCrashRecovery()
    {
        var location = Seed("Draft recovery");
        var act = SeedAct(location, "Saved installation");
        long revision = Revision(location);
        var desktop = Start();
        Open(desktop.Main, location.Name);
        ShowActs(desktop.Main);
        var grid = Find(desktop.Main, "ActsGrid");
        EditCell(desktop.Main, grid, 0, 5, "Unsaved installation");

        var number = SelectCell(desktop.Main, grid, 0, 3);
        Keys(desktop.Main, number, Key.F2);
        var editor = Wait("uncommitted number editor", () => AutomationElement.FocusedElement is { } focus &&
            focus.Current.ControlType == ControlType.Edit && focus.Current.ProcessId == desktop.Process.Id ? focus : null);
        Paste(desktop.Main, editor, "7-unfinished", () =>
            ((ValuePattern)editor.GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "7-unfinished");
        Until("uncommitted number editor retains keyboard focus and value", () =>
            AutomationElement.FocusedElement is { } focus && focus.Current.ProcessId == desktop.Process.Id &&
            focus.Current.ControlType == ControlType.Edit &&
            ((ValuePattern)focus.GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "7-unfinished");
        WaitForDraft(location, draft => draft.Content.Inputs.Any(input => input.IsActive && input.Text == "7-unfinished") &&
            draft.Content.Acts.Single().WorkName == "Unsaved installation");
        Require(Value(editor) == "7-unfinished" && Revision(location) == revision, "Autosave changed editor or SQLite.");
        driver.Kill(desktop.Process);

        var recovered = Start();
        Invoke(Working(recovered.Main, location.Name));
        var prompt = DraftDialog(recovered.Process);
        Require(Text(prompt).Contains("изменено 1"), "Preview did not report the edited act.");
        Invoke(prompt, "RestoreDraft");
        ShowActs(recovered.Main);
        grid = Find(recovered.Main, "ActsGrid");
        Until("restored act and invalid number", () => Text(grid).Contains("Unsaved installation") && Text(grid).Contains("7-unfinished"));
        EditCell(recovered.Main, grid, 0, 3, "7");
        Save(recovered.Main, location);
        Until("confirmed draft retired", () => ReadDrafts(location).Count == 0);
        Close(recovered.Process, recovered.Main);
        var final = Start();
        Open(final.Main, location.Name);
        Require(FindDraftDialog(final.Process) is null, "A saved draft was offered again.");
        Close(final.Process, final.Main);
        using var saved = Read(_workspace, location);
        var restoredAct = saved.Repository.LoadAct(act.Id)!;
        Require(restoredAct.WorkName == "Unsaved installation" && restoredAct.NumberBase == 7, "Save after recovery did not persist both fields.");
    }

    public void DraftRevisionConflict()
    {
        var location = Seed("Draft conflict");
        var act = SeedAct(location, "Saved before conflict");
        var original = Start();
        Open(original.Main, location.Name);
        ShowActs(original.Main);
        EditCell(original.Main, Find(original.Main, "ActsGrid"), 0, 5, "Stale draft installation");
        WaitForDraft(location, draft => draft.Content.Acts.Single().WorkName == "Stale draft installation");
        driver.Kill(original.Process);
        using (var current = Read(_workspace, location))
        {
            var latest = current.Repository.LoadAct(act.Id)!;
            latest.WorkName = "New committed installation";
            current.Save(NoLibraryChanges, new([latest], [], current.Catalog));
        }
        var reopened = Start();
        Invoke(Working(reopened.Main, location.Name));
        var prompt = DraftDialog(reopened.Process);
        Require(Text(prompt).Contains("другой ревизии") && !Find(prompt, "RestoreDraft").Current.IsEnabled,
            "Stale draft can overwrite the current edit.");
        Invoke(prompt, "KeepDraft");
        ShowActs(reopened.Main);
        Until("latest committed record visible", () => Text(Find(reopened.Main, "ActsGrid")).Contains("New committed installation"));
        Close(reopened.Process, reopened.Main);
        Require(ReadDrafts(location).Count == 1, "Opening the saved state deleted the stale draft.");
    }

    public void WorkspaceBackup()
    {
        var location = Seed("Backup object");
        SeedAct(location, "Backup installation");
        var desktop = Start();
        Open(desktop.Main, location.Name);
        string target = Path.Combine(root, "archive");
        RunRecoveryCommand("уже открыта", 1, "--backup-workspace", _workspace.Root, target);
        Require(!Directory.Exists(target), "Active workspace was published as a backup.");
        Close(desktop.Process, desktop.Main);
        var timing = System.Diagnostics.Stopwatch.StartNew();
        RunRecoveryCommand("Проверенная копия готова", 0, "--backup-workspace", _workspace.Root, target);
        driver.Trace($"Verified backup in separate process: {timing.Elapsed.TotalMilliseconds:F1} ms");
        var manifest = JsonSerializer.Deserialize<WorkspaceBackupManifest>(File.ReadAllText(Path.Combine(target, "manifest.json")))!;
        Require(manifest.Complete && manifest.Objects.Single().ObjectId == location.ObjectId, "Backup manifest has a different object identity.");
        foreach (var file in manifest.Files)
            Require(Hash(Path.Combine(target, "workspace", file.Path)) == file.Sha256, "Backup checksum mismatch: " + file.Path);
    }

    public void WorkspaceRestore()
    {
        var location = Seed("Restore object");
        var act = SeedAct(location, "Historic synthetic installation");
        string pdf = Pdf("evidence.pdf", "Portable evidence");
        string pdfHash = Hash(pdf);
        string output, hash, relative;
        using (var session = Read(_workspace, location))
        {
            var org = new DocSet.Domain.Objects.Organization { Name = "Portable Contractor LLC", Requisites = "TIN 7700000001" };
            var person = new DocSet.Domain.People.Person { FullName = "Portable Engineer" };
            var assignment = new DocSet.Domain.People.PersonAssignment
            {
                PersonId = person.Id, OrganizationId = org.Id, ObjectId = act.ObjectId,
                Position = "Engineer", AuthorityDocument = "Order 1",
                ValidFrom = new(2026, 1, 1), ValidTo = new(2026, 12, 31),
            };
            session.Catalog.AddOrganization(org);
            session.Catalog.AddPerson(person);
            session.Catalog.AddAssignment(assignment);
            session.Catalog.Site.CustomerId = org.Id;
            session.Catalog.Site.GeneralContractorId = org.Id;
            var design = new DesignDocument { ObjectId = act.ObjectId, Code = "QA-RESTORE-RD", Section = "Portable design" };
            session.Catalog.AddDesignDocument(design);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
            act.AddDesign(design.Id, true, true);
            var file = session.Files.Import(pdf, location.Folder);
            relative = file.RelativePath;
            var support = new SupportingDocument
            {
                ObjectId = act.ObjectId, Kind = SupportingDocumentKind.ExecutiveScheme, Number = "QA-1",
                Title = "Portable evidence", SheetCount = 1, FilePath = file.RelativePath, FileHash = file.Hash,
            };
            session.Catalog.AddSupportingDocument(support);
            act.SupportingDocumentIds.Add(support.Id);
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));
            var release = session.Generation.Generate(act.Id);
            output = release.Artifact.OutputPath;
            hash = release.Artifact.OutputHash;
        }
        string archive = Path.Combine(root, "archive");
        RunRecoveryCommand("Проверенная копия готова", 0, "--backup-workspace", _workspace.Root, archive);
        Directory.Move(_workspace.Root, Path.Combine(root, "source offline"));
        string target = Path.Combine(root, "new workspace");
        RunRecoveryCommand("Проверенная копия готова", 0, "--restore-workspace", archive, target);
        var restored = new FileSystemObjectWorkspace(target);
        var desktop = Start(restored);
        Open(desktop.Main, location.Name);
        ShowActs(desktop.Main);
        Until("restored historical act shown", () => Text(Find(desktop.Main, "ActsGrid")).Contains("Historic synthetic installation"));
        Close(desktop.Process, desktop.Main);
        var moved = restored.ListObjects().Single();
        Require(moved.ObjectId == location.ObjectId && Hash(Path.Combine(moved.Folder, output)) == hash &&
            Hash(Path.Combine(moved.Folder, relative)) == pdfHash, "Restored bytes or object ID differ.");
        using var opened = Read(restored, moved);
        var pinned = ((IActInputVersions)opened.Repository).LoadActInput(act.Id);
        Require(pinned is not null, "Historical release lost its pinned input.");
        var regenerated = opened.Generation.ReproduceHistoricalRevision(act.Id, pinned!.Id);
        Require(OfficeText(regenerated.FullPath, "word/document.xml").Contains("Historic synthetic installation") &&
            Hash(Path.Combine(moved.Folder, output)) == hash, "Pinned release could not be reproduced without changing history.");
    }

    private Act SeedAct(ObjectLocation location, string name)
    {
        using var session = Read(_workspace, location);
        var act = new Act
        {
            ObjectId = session.Catalog.Site.Id, NumberBase = 1, WorkName = name,
            StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 2), ActDate = new(2026, 10, 3), Copies = "3",
        };
        session.Save(NoLibraryChanges, new([act], [], session.Catalog));
        return act;
    }

    private void RunRecoveryCommand(string message, int expectedExit, params string[] args)
    {
        var process = driver.Launch(args);
        var notice = Notice(process, message, RecoveryTitle);
        Invoke(notice, "2");
        Require(process.WaitForExit(15000) && process.ExitCode == expectedExit, "Unexpected exit from " + args[0]);
    }

    private static AutomationElement DraftDialog(Process process) =>
        Wait("working draft prompt", () => FindDraftDialog(process));

    private static AutomationElement? FindDraftDialog(Process process) =>
        DesktopDriver.Windows(process).FirstOrDefault(window => window.Current.Name == "Черновики объекта");

    private static IReadOnlyList<DraftEntry> ReadDrafts(ObjectLocation location) =>
        ((IWorkingDraftStore)new DocSet.Infrastructure.Library.FileSystemDocumentFiles()).Read(location.Folder);

    private static void WaitForDraft(ObjectLocation location, Func<WorkingDraft, bool> valid) =>
        Until("verified autosave on disk", () => ReadDrafts(location).Any(entry => entry.Draft is { } draft && valid(draft)), 65);
}
