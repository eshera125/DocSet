using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Automation;
using System.Windows.Input;
using System.Xml.Linq;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public void SharedLibrary()
    {
        var a = Seed("Shared A");
        var b = Seed("Shared B");
        var card = new Material { Name = "Original material" };
        var document = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "QA-shared", SheetCount = 1 };
        card.Documents.Add(document);
        using (var library = _workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([card], [], [], [])));

        var left = Start();
        var right = Start();
        var leftCard = OpenSharedCard(left.Main, a.Name);
        var rightCard = OpenSharedCard(right.Main, b.Name);
        string winner = Pdf("winner.pdf", "Committed PDF");
        string pending = Pdf("pending.pdf", "Conflicting PDF");
        EditCell(left.Main, leftCard, 0, 0, "Winner material");
        ReplaceSharedPdf(left, winner);
        EditCell(right.Main, rightCard, 0, 0, "Pending material");
        ReplaceSharedPdf(right, pending);

        Invoke(right.Main, "SaveObject");
        ExpectSaveConflict(right.Main, "Общая библиотека изменилась");
        Invoke(right.Main, "Materials");
        Require(Text(leftCard).Contains("Winner material") && Text(rightCard).Contains("Pending material"),
            "The conflicted window did not retain its edited material.");

        using (var library = _workspace.OpenLibrary())
        {
            var saved = library.Load().Materials.Single();
            var stored = saved.Documents.Single();
            Require(saved.Name == "Winner material" && stored.FilePath is not null &&
                string.Equals(stored.FileHash, Hash(winner), StringComparison.OrdinalIgnoreCase) &&
                Hash(Path.Combine(library.Folder, stored.FilePath)) == Hash(winner),
                "The first save did not preserve its card and PDF in the library.");
        }
        driver.Kill(right.Process);
        Close(left.Process, left.Main);
        // A stale library is rejected before the save journal starts.
        Require(!new FileSystemDocumentFiles().ReadOperations(b.Folder)
            .Any(operation => operation.Kind == "save" && operation.State != "Completed"),
            "The rejected library edit left an unfinished save for recovery.");
        var reopened = Start();
        Invoke(Working(reopened.Main, b.Name));
        var opening = Wait("opened object or draft decision", () =>
            FindDraftDialog(reopened.Process) ?? Locate(reopened.Main, "SaveObject"));
        if (opening.Current.Name == "Черновики объекта") Invoke(opening, "KeepDraft");
        Find(reopened.Main, "SaveObject");
        var reopenedGrid = SharedGrid(reopened.Main);
        Until("only the winning card is visible after reopening", () =>
        {
            string cards = Text(reopenedGrid);
            return cards.Contains("Winner material") && !cards.Contains("Pending material");
        });
        Close(reopened.Process, reopened.Main);
    }

    private static AutomationElement OpenSharedCard(AutomationElement main, string name)
    {
        Open(main, name);
        return SharedGrid(main);
    }

    private static AutomationElement SharedGrid(AutomationElement main)
    {
        Invoke(main, "Materials");
        Invoke(main, "Общая библиотека", byName: true);
        return Find(Find(main, "LibraryRows"), "Grid");
    }

    private static void EditCell(AutomationElement main, AutomationElement grid, int row, int column, string value, bool organization = false)
    {
        var cell = SelectCell(main, grid, row, column);
        Keys(main, cell, Key.F2);
        var editor = Wait("active grid editor", () => AutomationElement.FocusedElement is { } focus &&
            focus.Current.ControlType == ControlType.Edit && cell.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)).Cast<AutomationElement>()
                .Any(e => e.GetRuntimeId().SequenceEqual(focus.GetRuntimeId())) ? focus : null);
        ((ValuePattern)editor.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Until("grid editor contains input", () => Value(editor) == value);
        Keys(main, editor, Key.Enter);
        Until("grid editor closed after commit", () =>
            Cell(grid, row, column).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)) is null);
        if (organization)
            UntilOrganizationState("committed text", grid, 1, value);
        else
            Until("committed grid cell text", () => Text(Cell(grid, row, column)) == value);
    }

    private static void ReplaceSharedPdf((Process Process, AutomationElement Main) desktop, string pdf)
    {
        if (Locate(desktop.Main, "DocumentMode") is { } mode)
            ((TogglePattern)mode.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        var documents = Find(desktop.Main, "LibraryDocuments");
        var grid = Find(documents, "Grid");
        SelectCell(desktop.Main, grid, 0, 0);
        var actions = Find(documents, "Действия с файлом выбранной записи", byName: true, enabled: true);
        Keys(desktop.Main, actions, Key.Space);
        Invoke(InProcess(desktop.Process, "Прикрепить или заменить…", ControlType.MenuItem));
        FolderOrFile(desktop.Process, "Файл документа", pdf);
        // Attachment now saves the working set itself, including any pending card edit.
        Until("shared attachment report", () =>
            Locate(desktop.Main, "MaterialAttachmentReopenReportButton") is not null ||
            Locate(desktop.Main, "MaterialAttachmentDismissButton") is not null, 60);
        if (Locate(desktop.Main, "DocumentMode") is { } toggle)
            ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
    }

    public void WorkspaceMigration()
    {
        var location = Seed("Previous workspace");
        string db = FileSystemObjectWorkspace.DatabasePath(location);
        Guid objectId, actId, designId;
        string kitPath, kitHash;
        using (var session = Read(_workspace, location))
        {
            session.Catalog.Site.Address = "Previous address";
            objectId = session.Catalog.Site.Id;
            var org = new DocSet.Domain.Objects.Organization { Name = "Previous Contractor LLC", Requisites = "TIN 7700000001" };
            var person = new DocSet.Domain.People.Person { FullName = "Previous Engineer" };
            var assignment = new DocSet.Domain.People.PersonAssignment
            {
                PersonId = person.Id, OrganizationId = org.Id, ObjectId = objectId,
                Position = "Engineer", AuthorityDocument = "Order 1",
                ValidFrom = new(2026, 1, 1), ValidTo = new(2026, 12, 31),
            };
            session.Catalog.AddOrganization(org);
            session.Catalog.AddPerson(person);
            session.Catalog.AddAssignment(assignment);
            session.Catalog.Site.CustomerId = org.Id;
            session.Catalog.Site.GeneralContractorId = org.Id;
            var design = new DesignDocument { ObjectId = objectId, Code = "QA-OLD-RD", Section = "Previous design" };
            designId = design.Id;
            session.Catalog.AddDesignDocument(design);
            var act = new Act
            {
                ObjectId = objectId, NumberBase = 8, WorkName = "Previous installation",
                StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 2), ActDate = new(2026, 10, 3), Copies = "3",
            };
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
            act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
            act.AddDesign(designId, true, true);
            actId = act.Id;
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));
            string kit = session.Generation.Generate(actId).FullPath;
            kitPath = Path.GetRelativePath(location.Folder, kit);
            kitHash = Hash(kit);
        }
        string libraryPath = Path.Combine(Directory.CreateDirectory(_workspace.LibraryFolder).FullName, SqliteLibrary.FileName);
        using (var library = _workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([new Material { Name = "Previous material" }], [], [], [])));
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            // Downgrade synthetic DB from schema 15 (Foundation D) back to schema 13 for upgrade verification.
            Execute(connection, "ALTER TABLE act DROP COLUMN lifecycle_json; ALTER TABLE act DROP COLUMN created_at; DROP TABLE applied_operation; DROP TABLE save_revision; PRAGMA user_version = 13;");
        }
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = libraryPath, Pooling = false }.ToString()))
        {
            connection.Open();
            Execute(connection, "DROP TABLE material_file_binding; DROP TABLE applied_operation; DROP TABLE save_revision; PRAGMA user_version = 6;");
        }
        string objectHash = Hash(db), libraryHash = Hash(libraryPath);
        var destination = new FileSystemObjectWorkspace(Path.Combine(root, "copy"));
        var upgrade = driver.Launch("--upgrade-workspace", _workspace.Root, destination.Root);
        Invoke(Notice(upgrade, "Копия рабочей области готова", "DocSet — обновление копии"), "2");
        Require(upgrade.WaitForExit(15000) && upgrade.ExitCode == 0, "Release upgrade process did not succeed.");

        var opened = Start(destination);
        Open(opened.Main, location.Name);
        Invoke(opened.Main, "Object");
        Require(Value(Find(opened.Main, "ObjectAddress")) == "Previous address", "Migrated card could not be read in Release.");
        Invoke(opened.Main, "Acts");
        Until("migrated act shown", () => Text(Find(opened.Main, "ActsGrid")).Contains("Previous installation"));
        Close(opened.Process, opened.Main);
        var copiedLocation = destination.ListObjects().Single();
        using var saved = Read(destination, copiedLocation);
        var migratedAct = saved.InitialActs.Single();
        Require(saved.Catalog.Site.Id == objectId && migratedAct.Id == actId &&
            migratedAct.DesignRefs.Single().DesignDocumentId == designId &&
            saved.Catalog.DesignDocument(designId)?.Code == "QA-OLD-RD" &&
            saved.Library.Load().Materials.Single().Name == "Previous material", "Upgrade lost the object, act, design link or shared material.");
        Require(Hash(Path.Combine(copiedLocation.Folder, kitPath)) == kitHash && Hash(Path.Combine(location.Folder, kitPath)) == kitHash,
            "Upgrade changed or lost the previous kit.");
        Require(Hash(db) == objectHash && Hash(libraryPath) == libraryHash, "Upgrade changed the source databases.");
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void ExpectSaveConflict(AutomationElement main, string reason)
    {
        Invoke(main, "Acts");
        Until("save conflict displayed", () => Text(main).Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    public void ConstructionArchive()
    {
        var site = _workspace.CreateConstructionSite("Archive construction");
        var baseA = Seed("Archive A");
        var b = _workspace.SetConstructionSite(Seed("Archive B"), site.Id);
        var desktop = Start();
        Open(desktop.Main, baseA.Name);
        ((TogglePattern)Find(desktop.Main, "ObjectPicker").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Invoke(InProcess(desktop.Process, "Строительство…", ControlType.Button));
        var assignment = Window(desktop.Process, "Выбор строительства");
        Choose(Find(assignment, "site"), site.Name);
        Confirm(assignment);
        Find(desktop.Main, "SaveObject");
        Until("construction assignment saved", () => _workspace.ListObjects().Single(o => o.Name == baseA.Name).ConstructionSiteId == site.Id);
        Close(desktop.Process, desktop.Main);

        desktop = Start();
        OpenContextMenu(desktop.Process, desktop.Main, Working(desktop.Main, baseA.Name), "Переименовать…");
        var rename = Window(desktop.Process, "Переименовать рабочий объект");
        Value(rename, "name", "Renamed Archive A");
        Confirm(rename);
        // The rename refreshes the recent list after moving the directory. Wait for the UI
        // before reading the workspace so we cannot open the database at its old path.
        var recent = Wait("recent object points to the renamed folder", () =>
            Locate(desktop.Main, "RecentObject") is { } entry && entry.Current.Name.Contains("Renamed Archive A")
                ? entry : null);
        var renamed = _workspace.ListObjects().Single(o => o.Name == "Renamed Archive A");
        Require(!Directory.Exists(baseA.Folder) && renamed.ObjectId == baseA.ObjectId && renamed.ConstructionSiteId == site.Id,
            "Renaming did not preserve object identity and construction.");
        Invoke(recent);
        Find(desktop.Main, "SaveObject");

        var stale = Start();
        Open(stale.Main, b.Name);
        AddDesign(desktop.Main, "QA-RD-001");
        AddDesign(stale.Main, "QA-RD-002");
        Save(desktop.Main, renamed);
        Invoke(stale.Main, "SaveObject");
        ExpectSaveConflict(stale.Main, "архив");
        var archive = _workspace.OpenConstructionDesign(renamed)!.Load();
        Require(archive.Documents.Single().Code == "QA-RD-001", "The archive did not keep the first committed revision.");
        driver.Kill(stale.Process);
        Close(desktop.Process, desktop.Main);
        var reopened = Start();
        Invoke(Working(reopened.Main, b.Name));
        var opened = Wait("saved archive or draft decision", () => FindDraftDialog(reopened.Process) ?? Locate(reopened.Main, "SaveObject"));
        if (opened.Current.Name == "Черновики объекта")
        {
            Require(!Find(opened, "RestoreDraft").Current.IsEnabled, "A draft from the older archive revision can be restored.");
            Invoke(opened, "KeepDraft");
        }
        Find(reopened.Main, "SaveObject");
        Invoke(reopened.Main, "Design");
        Until("published design visible in second database", () => Text(Find(reopened.Main, "Grid")).Contains("QA-RD-001"));
        Close(reopened.Process, reopened.Main);
    }

    private static void AddDesign(AutomationElement main, string code)
    {
        Invoke(main, "Design");
        Invoke(main, "Запись РД", byName: true);
        EditCell(main, Find(main, "Grid"), 0, 0, code);
    }

    public void RecoveryDiagnostics()
    {
        var location = Seed("Recovery case");
        const string work = "Recovered synthetic work";
        Guid actId;
        using (var session = Read(_workspace, location))
        {
            var act = new Act { ObjectId = session.Catalog.Site.Id, NumberBase = 1, WorkName = work };
            actId = act.Id;
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));
        }
        var primer = Start();
        Open(primer.Main, location.Name);
        driver.Kill(primer.Process);
        string journal = Directory.CreateDirectory(Path.Combine(location.Folder, ".operations")).FullName;
        string record = Path.Combine(journal, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(record, "{invalid synthetic JSON");
        string hash = Hash(record);
        var reopened = Start();
        Invoke(Working(reopened.Main, location.Name));
        Invoke(Notice(reopened.Process, record), "2");
        Find(reopened.Main, "Журнал требует проверки", byName: true);
        ShowActs(reopened.Main);
        Until("saved act is visible after recovery", () => Text(Find(reopened.Main, "ActsGrid")).Contains(work));
        Close(reopened.Process, reopened.Main);
        Require(Hash(record) == hash, "Unreadable recovery record was changed.");
        using var saved = Read(_workspace, location);
        Require(saved.InitialActs.Single().Id == actId && saved.RecoveryIssues.Single().Contains(record),
            "The saved act or the diagnostic was lost after reopening.");
    }

    public void ReleaseHistory()
    {
        var location = Seed("Release case");
        string source = Pdf("support.pdf", "Synthetic supporting evidence");
        Guid actId;
        using (var session = Read(_workspace, location))
        {
            var act = new Act
            {
                ObjectId = session.Catalog.Site.Id, NumberBase = 14, WorkName = "Synthetic release installation",
                StartDate = new(2026, 10, 1), EndDate = new(2026, 10, 2), ActDate = new(2026, 10, 3), Copies = "3",
            };
            actId = act.Id;
            var file = session.Files.Import(source, location.Folder);
            for (int i = 1; i <= 6; i++)
            {
                var item = new SupportingDocument
                {
                    ObjectId = act.ObjectId, Number = i.ToString(), Title = "Synthetic support " + i,
                    SheetCount = 1, Kind = SupportingDocumentKind.ExecutiveScheme, Date = act.ActDate,
                    FilePath = file.RelativePath, FileHash = file.Hash,
                };
                session.Catalog.AddSupportingDocument(item);
                act.SupportingDocumentIds.Add(item.Id);
            }
            session.Save(NoLibraryChanges, new([act], [], session.Catalog));
        }

        string target = Directory.CreateDirectory(Path.Combine(_workspace.Root, "Release output")).FullName;
        string blocked = Directory.CreateDirectory(Path.Combine(_workspace.Root, "Blocked output")).FullName;
        var desktop = Start();
        var main = desktop.Main;
        Open(main, location.Name);
        ShowActs(main);
        SelectCell(main, Find(main, "ActsGrid"), 0, 0);
        var batch = OpenBatchPick(desktop);
        Choose(Find(batch, "Mode"), "Разрешить черновики");
        if (generatePdf)
            ((TogglePattern)Find(batch, "Pdf").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Invoke(batch, "Обзор…", byName: true);
        FolderOrFile(desktop.Process, "Папка назначения для выпусков АОСР", target);
        var preflight = System.Diagnostics.Stopwatch.StartNew();
        Invoke(batch, "ReviewNext");
        Until("single batch preflight completed", () =>
            Locate(batch, "Generate", enabled: true) is not null &&
            Locate(batch, "StatusText")?.Current.Name.StartsWith("Готовы ", StringComparison.Ordinal) == true &&
            Locate(batch, "CancelWork", enabled: true) is null, 90);
        if (generatePdf)
        {
            Require(Find(batch, "PublicationSummary").Current.Name.Contains("PDF актов", StringComparison.Ordinal),
                "The single-pass publication plan does not include PDF output.");
            driver.Trace($"Single-pass PDF preflight with local tools: {preflight.Elapsed.TotalMilliseconds:F1} ms");
        }
        Invoke(batch, "Generate");
        Invoke(Wait("completed batch with checksum verification", () => Locate(batch, "VerifyOutput", enabled: true), 120));
        Until("verified batch checksums", () => Text(batch).Contains("Контрольные суммы совпали"), 45);
        var artifacts = Directory.GetFiles(target, "*", SearchOption.AllDirectories);
        string docx = artifacts.Single(path => path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase));
        string xlsx = artifacts.Single(path => path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
        Require(OfficeText(docx, "word/document.xml").Contains("Synthetic release installation"), "DOCX misses the act text.");
        Require(OfficeText(xlsx, "xl/worksheets/sheet1.xml").Contains("Synthetic support 6") ||
            OfficeText(xlsx, "xl/sharedStrings.xml").Contains("Synthetic support 6"), "XLSX misses the final supporting record.");
        Require(artifacts.Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).Any(p => Hash(p) == Hash(source)),
            "Release has no verified copy of the attached PDF.");
        if (generatePdf)
        {
            string rendered = artifacts.Single(path => path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && Hash(path) != Hash(source));
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(rendered);
            string content = string.Concat(pdf.GetPages().Select(page => page.Text));
            Require(pdf.NumberOfPages > 1 && WithoutSpaces(content).Contains("Syntheticreleaseinstallation"),
                "Rendered PDF misses the act or its contents.");
        }
        string historicHash = Hash(docx);
        CloseBatch(batch);

        OpenActEditor(main);
        Choose(Find(main, "ActStatus"), "Отменён");
        Save(main, location);
        int previousDocxCount = Directory.GetFiles(location.GeneratedActsFolder, "*.docx", SearchOption.AllDirectories).Length;
        Keys(main, Find(main, "ActStatus"), Key.F9);
        var releaseNotice = Window(desktop.Process, "DocSet", native: true);
        if (releaseNotice.Current.Name == "DocSet — проверка акта")
        {
            Require(Text(releaseNotice).Contains("Сформировать акт?"), "Unexpected confirmation during single release.");
            int confirmationHandle = releaseNotice.Current.NativeWindowHandle;
            Invoke(releaseNotice, "1");
            Until("single release confirmation closed", () => !WindowVisible(confirmationHandle));
        }
        var blockedRelease = Notice(desktop.Process, "Новый выпуск отменённого акта запрещён");
        int blockedHandle = blockedRelease.Current.NativeWindowHandle;
        Invoke(blockedRelease, "2");
        Until("cancelled release notice closed", () => !WindowVisible(blockedHandle));
        Require(Directory.GetFiles(location.GeneratedActsFolder, "*.docx", SearchOption.AllDirectories).Length == previousDocxCount,
            "Single release created a new DOCX for a cancelled act.");

        batch = OpenBatchPick(desktop);
        Choose(Find(batch, "Mode"), "Разрешить черновики");
        Invoke(batch, "Обзор…", byName: true);
        FolderOrFile(desktop.Process, "Папка назначения для выпусков АОСР", blocked);
        Invoke(batch, "ReviewNext");
        Until("cancelled act in batch diagnostics", () => Value(Find(batch, "Diagnostics")).Contains("отмен", StringComparison.OrdinalIgnoreCase));
        Invoke(batch, "Generate");
        Find(batch, "ResultsStep");
        Until("batch cancelled result", () => Text(batch).Contains("пропущен", StringComparison.OrdinalIgnoreCase) ||
            Text(batch).Contains("не выпущен", StringComparison.OrdinalIgnoreCase));
        Require(!Directory.EnumerateFiles(blocked, "*.docx", SearchOption.AllDirectories).Any(), "Cancelled act generated a new DOCX.");

        Select(Find(batch, "HistoryStep", enabled: true));
        var history = Find(batch, "History");
        var itemInHistory = Wait("auto-loaded historical release", () =>
            history.Current.IsEnabled
                ? history.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().LastOrDefault()
                : null);
        Select(itemInHistory);
        Invoke(batch, "ShowHistory");
        Invoke(batch, "VerifyOutput");
        Until("verified historical batch checksums", () => Text(batch).Contains("Контрольные суммы совпали"), 45);
        Require(Hash(docx) == historicHash, "History modified the bytes of the previous release.");
        CloseBatch(batch);
        Close(desktop.Process, main);
        using var saved = Read(_workspace, location);
        Require(saved.InitialActs.Single().Id == actId && saved.InitialActs.Single().Status == ActStatus.Cancelled,
            "Cancelled state did not persist in SQLite.");
    }

    private static AutomationElement OpenBatchPick((Process Process, AutomationElement Main) desktop)
    {
        var details = Find(desktop.Main, "DetailsSwitch");
        if (details.Current.Name == "К реестру")
            Invoke(details);
        Invoke(desktop.Main, "OpenBatchRelease");
        var batch = Window(desktop.Process, "Пакетный выпуск АОСР");
        Invoke(batch, "Все акты объекта", byName: true);
        return batch;
    }

    private static AutomationElement OpenBatch((Process Process, AutomationElement Main) desktop)
    {
        var batch = OpenBatchPick(desktop);
        Invoke(batch, "ReviewNext");
        return batch;
    }

    private static void CloseBatch(AutomationElement batch)
    {
        int handle = batch.Current.NativeWindowHandle;
        Invoke(batch, "CloseWizard");
        Until("batch window closed", () => !WindowVisible(handle));
    }

    private static string OfficeText(string path, string member)
    {
        using var package = ZipFile.OpenRead(path);
        using var contents = package.GetEntry(member)?.Open();
        return contents is null ? "" : string.Concat(XDocument.Load(contents).Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
    }

    private static string WithoutSpaces(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
}
