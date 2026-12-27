using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.Updates;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Pdf;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using UglyToad.PdfPig;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public static int RunInstallerCycle(string output, string setup, string nextAssets, string baselineVersion, string targetVersion)
    {
        Require(System.Version.TryParse(baselineVersion, out var baseline) &&
            System.Version.TryParse(targetVersion, out var target) && baseline < target,
            "Installer acceptance requires an upgrade from an older version.");
        Directory.CreateDirectory(output);
        string install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet.Desktop.UpdateTest");
        string currentDir = Path.Combine(install, "current");
        string executable = Path.Combine(currentDir, "DocSet.Desktop.exe");
        string feed = Path.Combine(output, "feed");
        Require(!Directory.Exists(install), "Install acceptance requires a clean test account.");
        Environment.SetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED", feed);
        using var driver = new DesktopDriver(executable, output, isolatedRuntime: true, installedTestProfile: true);
        try
        {
        var fixture = new AcceptanceCases(driver, output, Path.Combine(currentDir, "Templates"), true);
        var settings = new UiSettings(ReleaseUpdates.TestSettingsPath);
        Require(!File.Exists(settings.SettingsFilePath), "Install acceptance requires a clean DocSet profile.");
        settings.SetWorkspaceRoot(fixture._workspace.Root);
        settings.Theme = UiTheme.Light;
        settings.TableRowHeight = 30;
        settings.BaseFontSize = 13;
        var schemeNumberColumn = new GridColumnLayout(SchemeColumnKeys.Number, 0, 162, true);
        settings.SaveLayout("schemes", new GridLayout { FrozenColumnCount = 1, Columns = [schemeNumberColumn] });
        string aiDirectory = Path.Combine(ReleaseUpdates.TestDataRoot, "AI");
        var ai = new CloudProfileStore(aiDirectory);
        var profile = new CloudProfile(Guid.NewGuid(), "Synthetic update profile", CloudProviderKind.OpenRouter,
            CloudEndpoints.OpenRouter, "fixture/model");
        const string syntheticKey = "fixture-key-never-sent";
        ai.Save(ai.ReadSettings() with { Profiles = [profile] }, new Dictionary<Guid, string?> { [profile.Id] = syntheticKey });

        Run(setup, "--silent", "--log", Path.Combine(output, $"setup-{baselineVersion}.log"));
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DocSet.Desktop.UpdateTest"))
            Require(Equals(registered?.GetValue("DisplayName"), "DocSet Update Test"), "DocSet is missing from installed apps.");
        var shortcuts = Directory.EnumerateFiles(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "*.lnk",
            SearchOption.AllDirectories);
        Require(shortcuts.Any(path => Path.GetFileNameWithoutExtension(path).Contains("DocSet", StringComparison.OrdinalIgnoreCase)),
            "Start menu shortcut is missing.");
        Require(Version() == baselineVersion, "Setup did not install the baseline test version.");
        string baselineRuntimeStamp = VerifyBundledRuntime(baselineVersion);
        driver.Trace($"PASS clean install, registration and bundled runtime {baselineVersion}");

        var (location, original) = fixture.CreateInstallerFixture();
        string userNotes = Path.Combine(fixture._workspace.Root, "fixture-working-notes.txt");
        File.WriteAllText(userNotes, "Synthetic user file outside the document registry.");
        fixture.CheckInstallerFixture(StartInstalled(), location, original);
        VerifyBatchWithSetting(location, Path.Combine(output, $"batch-{baselineVersion}"));
        driver.Trace($"PASS installed {baselineVersion} DOCX/XLSX/PDF release without host Python or LibreOffice");
        fixture.CheckInstallerFixture(StartInstalled(), location, original);
        var before = Receipt(location);
        File.WriteAllText(Path.Combine(output, "before.json"), JsonSerializer.Serialize(before));

        var desktop = StartInstalled();
        CheckUpdate(desktop);
        Dismiss(desktop.Process, "Обновление недоступно");
        Require(Version() == baselineVersion, "The missing feed changed the installation.");
        driver.Trace("PASS unavailable feed and offline reopen");

        Directory.CreateDirectory(feed);
        foreach (var file in Directory.EnumerateFiles(nextAssets).Where(file =>
                     file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file) == "releases.win-x64-test.json"))
            File.Copy(file, Path.Combine(feed, Path.GetFileName(file)));

        Open(desktop.Main, location.Name);
        ShowActs(desktop.Main);
        Invoke(desktop.Main, "Добавить акт", byName: true);
        Download(desktop);
        Dismiss(desktop.Process, "Сохраните изменения");
        Require(Version() == baselineVersion && !desktop.Process.HasExited, "The updater closed a window with pending input.");
        driver.Trace("PASS unsaved input blocks restart");

        ((WindowPattern)desktop.Main.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Invoke(Notice(desktop.Process, "Есть несохранённые изменения"), "7"); // Discard the synthetic edit.
        Require(desktop.Process.WaitForExit(15000) && desktop.Process.ExitCode == 0, "DocSet did not close after discarding a test draft.");
        desktop = StartInstalled();
        Require(Version() == baselineVersion, "Velopack applied a downloaded package without confirmation.");
        Download(desktop);
        var confirm = Notice(desktop.Process, $"Установить DocSet {targetVersion}", "Обновление DocSet");
        Invoke(confirm, "7"); // Windows IDNO
        Until("declining the update closes the prompt", () => DesktopDriver.Windows(desktop.Process).All(w => w.Current.ClassName != "#32770"));
        Require(!desktop.Process.HasExited && Version() == baselineVersion, "Declining the update closed the application.");

        Download(desktop);
        confirm = Notice(desktop.Process, $"Установить DocSet {targetVersion}", "Обновление DocSet");
        Invoke(confirm, "6"); // Windows IDYES
        Require(desktop.Process.WaitForExit(15000), "DocSet did not close gracefully for the update.");
        var restarted = Wait("updated application restarted", () => Process.GetProcessesByName("DocSet.Desktop")
            .FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero &&
                string.Equals(p.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)), 60);
        _ = restarted.Handle; // Keep the OS handle for the exit receipt of the updater's child process.
        driver.Track(restarted);
        fixture.CheckInstallerFixture((restarted, Window(restarted, "DocSet", seconds: 60)), location, original);
        Require(Version() == targetVersion, $"The update did not install version {targetVersion}.");
        Require(!File.Exists(Path.Combine(install, ".docset-update-handoff")), "Restart left the installation handoff active.");
        string targetRuntimeStamp = VerifyBundledRuntime(targetVersion);
        VerifyReceipt("after-update", location, before);
        VerifyBatchWithSetting(location, Path.Combine(output, $"batch-{targetVersion}"));
        var afterBatch = Receipt(location);
        File.WriteAllText(Path.Combine(output, "after-update-pdf.json"), JsonSerializer.Serialize(afterBatch));
        foreach (var entry in before.Where(pair => pair.Key != "settings"))
            Require(afterBatch.TryGetValue(entry.Key, out string? currentHash) && currentHash == entry.Value,
                $"Workspace file changed during {targetVersion} batch PDF check: {entry.Key}");
        driver.Trace($"PASS confirmed update, bundled runtime {targetVersion}, DOCX/XLSX/PDF, automatic restart, SQLite and file hashes");

        Run(Path.Combine(install, "Update.exe"), "--uninstall", "--silent", "--log", Path.Combine(output, "uninstall.log"));
        // Velopack removes the root from a separate process after Update.exe exits.
        Until("test installation root removed", () => !Directory.Exists(install), 60);
        VerifyReceipt("after-uninstall", location, afterBatch);
        // Use the new installer so reinstall and update are independently exercised.
        Run(Path.Combine(nextAssets, "DocSet Update Test-win-x64-Setup.exe"), "--silent",
            "--log", Path.Combine(output, $"setup-{targetVersion}.log"));
        Require(Version() == targetVersion, $"Reinstallation did not restore version {targetVersion}.");
        VerifyBundledRuntime(targetVersion);
        fixture.CheckInstallerFixture(StartInstalled(), location, original);
        VerifyReceipt("after-reinstall", location, afterBatch);
        driver.Trace("PASS uninstall and reinstall retain workspace and settings");

        string initialRoot = Path.Combine(ReleaseUpdates.TestDataRoot, "Workspace");
        Require(!Directory.Exists(initialRoot), "The installer test default folder was already initialized.");
        File.Move(settings.SettingsFilePath, Path.Combine(output, "saved-profile.json"));
        var cleanLaunch = driver.Launch();
        var setupDialog = Window(cleanLaunch, "Рабочая папка DocSet", seconds: 60);
        var pathField = Find(setupDialog, "WorkspaceSetupPath");
        var pathValue = (ValuePattern)pathField.GetCurrentPattern(ValuePattern.Pattern);
        Require(pathValue.Current.Value == initialRoot && !Directory.Exists(initialRoot), "First launch did not preview the test folder before writing.");
        var setupWindow = (WindowPattern)setupDialog.GetCurrentPattern(WindowPattern.Pattern);
        Focus(setupDialog, pathField);
        Require(setupWindow.WaitForInputIdle(5000), "First-run dialog did not reach input idle.");
        driver.Capture();
        setupWindow.Close();
        Require(cleanLaunch.WaitForExit(15000) && !File.Exists(settings.SettingsFilePath) && !Directory.Exists(initialRoot),
            "Cancelling setup changed the profile or workspace.");
        cleanLaunch = driver.Launch();
        Invoke(Window(cleanLaunch, "Рабочая папка DocSet", seconds: 60), "WorkspaceSetupConfirm");
        var cleanMain = Window(cleanLaunch, "DocSet", seconds: 60);
        Find(cleanMain, "CreateWorkingObject");
        Require(new UiSettings(settings.SettingsFilePath).WorkspaceRoot == initialRoot &&
            File.Exists(Path.Combine(initialRoot, "_library", "library.docset")), "Confirming setup did not initialize the selected workspace.");
        ((WindowPattern)cleanMain.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Require(cleanLaunch.WaitForExit(15000), "DocSet did not exit after first-run verification.");
        driver.Trace("PASS clean profile previews, cancels and confirms setup");

        File.WriteAllText(Path.Combine(output, "installer-cycle-receipt.json"), JsonSerializer.Serialize(new
        {
            status = "passed",
            installedVersionBefore = baselineVersion,
            installedVersionAfter = targetVersion,
            bundledRuntimeBefore = baselineRuntimeStamp,
            bundledRuntimeAfter = targetRuntimeStamp,
            isolatedRuntimeEnvironment = true,
            pdfAndOfficeVerifiedBeforeUpdate = true,
            pdfAndOfficeVerifiedAfterUpdate = true,
            workspaceIntegrityVerified = true,
            aiProfileVerified = true,
            firstRunVerified = true,
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;

        string Version() => FileVersionInfo.GetVersionInfo(Path.Combine(currentDir, "DocSet.Desktop.dll"))
            .ProductVersion!.Split('+', 2)[0];

        string VerifyBundledRuntime(string expectedStamp)
        {
            string manifestPath = Path.Combine(currentDir, "Runtime", "runtime-manifest.json");
            Require(File.Exists(manifestPath), $"Missing bundled runtime manifest for {expectedStamp}.");
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            string stamp = manifest.RootElement.GetProperty("bundleStamp").GetString() ?? "";
            Require(stamp == expectedStamp, $"Unexpected bundled runtime stamp: {stamp}, expected {expectedStamp}.");
            var resolved = LocalPdfBatchEngine.Resolve(
                baseDirectory: currentDir,
                explicitLibreOffice: null,
                explicitPython: null,
                allowSystemFallback: false,
                pathVariable: "");
            Require(resolved.LibreOffice.Source == PdfComponentSource.Bundled &&
                    resolved.LibreOffice.Path.StartsWith(currentDir, StringComparison.OrdinalIgnoreCase),
                "Installed app did not resolve bundled LibreOffice inside current/Runtime.");
            Require(resolved.Python.Source == PdfComponentSource.Bundled &&
                    resolved.Python.Path.StartsWith(currentDir, StringComparison.OrdinalIgnoreCase),
                "Installed app did not resolve bundled Python inside current/Runtime.");
            return stamp;
        }

        (Process Process, AutomationElement Main) StartInstalled()
        {
            var process = driver.Launch();
            var main = Window(process, "DocSet", seconds: 60);
            Find(main, "CreateWorkingObject");
            return (process, main);
        }

        void VerifyBatchWithSetting(ObjectLocation selected, string batchOut)
        {
            Directory.CreateDirectory(batchOut);
            var batchSettings = new UiSettings(ReleaseUpdates.TestSettingsPath);
            batchSettings.LastBatchOutputFolder = batchOut;
            fixture.VerifyInstalledBatchPdf(StartInstalled(), selected, batchOut);
            var restoreSettings = new UiSettings(ReleaseUpdates.TestSettingsPath);
            restoreSettings.LastBatchOutputFolder = null;
        }

        void Download((Process Process, AutomationElement Main) app)
        {
            CheckUpdate(app);
            var notes = Window(app.Process, "Изменения в обновлении DocSet");
            Require(Text(notes).Contains($"Доступная версия: {targetVersion}"), "Update details do not show the target release.");
            Invoke(notes, "DownloadUpdateButton");
        }

        SortedDictionary<string, string> Receipt(ObjectLocation selected)
        {
            var receipt = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var savedSettings = new UiSettings(ReleaseUpdates.TestSettingsPath);
            Require(savedSettings.WorkspaceRoot == fixture._workspace.Root && savedSettings.Theme == UiTheme.Light &&
                savedSettings.TableRowHeight == 30 && savedSettings.BaseFontSize == 13,
                "The installed application lost the selected workspace or appearance settings.");
            Require(savedSettings.Layout("schemes") is { FrozenColumnCount: 1 } savedLayout &&
                savedLayout.Columns.Contains(schemeNumberColumn), "The installed application lost the scheme grid layout.");
            Require(ai.ReadSettings().Profiles?.Single() == profile && ai.Read(profile) == syntheticKey,
                "The installed application lost the test AI profile or its protected key.");
            receipt["ai-profile"] = Hash(Path.Combine(aiDirectory, "profiles.json"));
            receipt[Path.GetFileName(userNotes)] = Hash(userNotes);
            foreach (var db in new[] { FileSystemObjectWorkspace.DatabasePath(selected), Path.Combine(fixture._workspace.LibraryFolder, "library.docset") })
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = db, Pooling = false, Mode = SqliteOpenMode.ReadOnly
                }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA integrity_check";
                Require(Equals(command.ExecuteScalar(), "ok"), "SQLite integrity_check failed.");
                command.CommandText = "PRAGMA foreign_key_check";
                using var foreignKeys = command.ExecuteReader();
                Require(!foreignKeys.Read(), "SQLite foreign_key_check failed.");
                receipt[Path.GetFileName(db)] = "ok";
            }
            foreach (var path in Directory.EnumerateFiles(fixture._workspace.Root, "*", SearchOption.AllDirectories)
                         .Where(path => Path.GetExtension(path) is ".pdf" or ".docx" or ".xlsx"))
                receipt[Path.GetRelativePath(fixture._workspace.Root, path)] = Hash(path);
            receipt["settings"] = Hash(settings.SettingsFilePath);
            return receipt;
        }

        void VerifyReceipt(string stage, ObjectLocation selected, SortedDictionary<string, string> expected)
        {
            var actual = Receipt(selected);
            File.WriteAllText(Path.Combine(output, stage + ".json"), JsonSerializer.Serialize(actual));
            Require(expected.Where(pair => pair.Key != "settings").SequenceEqual(actual.Where(pair => pair.Key != "settings")),
                $"SQLite or workspace file receipt changed at {stage}.");
        }
        }
        catch
        {
            try { driver.Capture(); }
            catch (Exception capture) { driver.Trace($"Diagnostic capture failed: {capture}"); }
            throw;
        }
    }

    private (ObjectLocation Location, string Original) CreateInstallerFixture()
    {
        var location = ObjectSetup.Create(_workspace, "R.0 synthetic object", "Synthetic address saved in DocSet",
            templates, "Synthetic construction card");
        string original = Pdf("certificate.pdf", "Synthetic material certificate");
        using var session = Read(_workspace, location);
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var materials = data.AddObjectMaterialsFromText(string.Join(Environment.NewLine,
            "Synthetic pipe", "Synthetic valve", "Synthetic flange", "Synthetic gasket", "Synthetic bolt", "Synthetic primer"));
        var material = materials[0];
        var stored = session.Files.Import(original, location.Folder);
        var attachment = data.AttachRecognizableDocument(MaterialDocumentScope.Object, material.Id, original, stored);
        attachment.Document.Kind = "Сертификат";
        attachment.Document.Number = "QA-101";
        attachment.Document.SheetCount = 1;
        var act = new Act { ObjectId = session.Catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic pipe installation" };
        act.Materials.Add(new ActMaterial { ObjectMaterialId = material.Id, DocumentIds = [attachment.Document.Id] });
        foreach (var extra in materials.Skip(1))
            act.Materials.Add(new ActMaterial { ObjectMaterialId = extra.Id });
        session.Save(NoLibraryChanges, new([act], [], session.Catalog));
        return (location, original);
    }

    private void VerifyInstalledBatchPdf((Process Process, AutomationElement Main) desktop, ObjectLocation location, string batchOut)
    {
        Directory.CreateDirectory(batchOut);
        Open(desktop.Main, location.Name);
        ShowActs(desktop.Main);
        var batch = OpenBatchPick(desktop);
        Choose(Find(batch, "Mode"), "Только черновики (без официального выпуска)");
        SetChecked(Find(batch, "Pdf"), true);
        Until("PDF options expanded", () => Locate(batch, "Combined") is not null, 15);
        SetChecked(Find(batch, "Combined"), true);
        Require(Value(Find(batch, "Destination")) == batchOut, "BatchReleaseWindow did not load the isolated destination folder.");
        Invoke(batch, "ReviewNext");
        Until("installed PDF preflight ready", () => Locate(batch, "Generate", enabled: true) is not null, 90);
        Invoke(batch, "Generate");
        var verified = Wait("installed batch PDF completed", () => Locate(batch, "VerifyOutput", enabled: true), 120);
        Invoke(verified);
        Until("installed batch checksums verified", () => Text(batch).Contains("Контрольные суммы совпали"), 30);
        CloseBatch(batch);
        Close(desktop.Process, desktop.Main);

        string[] docxFiles = Directory.GetFiles(batchOut, "*.docx", SearchOption.AllDirectories);
        string[] xlsxFiles = Directory.GetFiles(batchOut, "*.xlsx", SearchOption.AllDirectories);
        string[] pdfFiles = Directory.GetFiles(batchOut, "*.pdf", SearchOption.AllDirectories);
        Require(docxFiles.Length >= 1, "Installed batch did not generate DOCX.");
        Require(xlsxFiles.Length >= 1, "Installed batch did not generate XLSX registry.");
        Require(pdfFiles.Length >= 2, "Installed batch did not generate act PDF and combined PDF.");
        foreach (string pdfFile in pdfFiles)
        {
            using var document = PdfDocument.Open(pdfFile);
            Require(document.NumberOfPages >= 1, $"Generated PDF has no pages: {pdfFile}");
        }
        string[] manifests = Directory.GetFiles(batchOut, AosrGenerationService.ManifestName, SearchOption.AllDirectories);
        Require(manifests.Length >= 1, $"Installed batch did not write {AosrGenerationService.ManifestName}.");
        using var kitDoc = JsonDocument.Parse(File.ReadAllText(manifests[0]));
        string engine = kitDoc.RootElement.GetProperty("Pdf").GetProperty("Engine").GetString() ?? "";
        Require(engine.Split("[встроенный]", StringSplitOptions.None).Length == 3 &&
                !engine.Contains("[системный]", StringComparison.Ordinal) &&
                !engine.Contains("[явный путь]", StringComparison.Ordinal),
            $"Installed PDF batch did not execute strictly via bundled LibreOffice and Python: {engine}");
    }

    private void CheckInstallerFixture((Process Process, AutomationElement Main) desktop, ObjectLocation location, string original)
    {
        Open(desktop.Main, location.Name);
        Invoke(desktop.Main, "Object");
        Require(Value(Find(desktop.Main, "ObjectName")) == "Synthetic construction card" &&
                Value(Find(desktop.Main, "ObjectAddress")) == "Synthetic address saved in DocSet",
            "The installed DocSet did not reopen the saved object.");
        Close(desktop.Process, desktop.Main);

        using var session = Read(_workspace, location);
        var act = session.InitialActs.Single();
        var material = session.Catalog.ObjectMaterials.Single(m => m.Documents.Count == 1);
        var cert = material.Documents.Single();
        Require(act.WorkName == "Synthetic pipe installation" &&
                act.Materials.Any(m => m.ObjectMaterialId == material.Id && m.DocumentIds.Contains(cert.Id)),
            "The act lost its link to the synthetic material or certificate.");
        Require(cert.Kind == "Сертификат" && cert.Number == "QA-101" && cert.FilePath is not null &&
                Hash(Path.Combine(location.Folder, cert.FilePath)) == Hash(original),
            "The certificate metadata or original changed.");
    }

    private static void CheckUpdate((Process Process, AutomationElement Main) app)
    {
        // The published 0.1.4 baseline has a context menu; newer builds expose the menu inline or via CompactMenuButton.
        var legacyMenu = Locate(app.Main, "AppMenuButton", enabled: true, pattern: InvokePattern.Pattern);
        if (legacyMenu is not null)
            Invoke(legacyMenu);
        else if (Locate(app.Main, "CompactMenuButton", enabled: true, pattern: ExpandCollapsePattern.Pattern) is { } compactMenu)
            ((ExpandCollapsePattern)compactMenu.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        var help = InProcessById(app.Process, "MenuCategoryHelp", ControlType.MenuItem);
        ((ExpandCollapsePattern)help.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        Invoke(InProcessById(app.Process, "MenuCheckUpdates", ControlType.MenuItem));
    }

    private static void Dismiss(Process process, string expected) =>
        Invoke(Notice(process, expected, "Обновление DocSet"), "2");

    private static void Run(string executable, params string[] arguments)
    {
        // UseShellExecute = true prevents Velopack's detached self-delete cmd.exe/choice child
        // from inheriting redirected stdout/stdin pipes when test-installer pipes through Tee-Object.
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Installer process failed to start.");
        Require(process.WaitForExit(600000), $"Installer did not exit: {Path.GetFileName(executable)}.");
        Require(process.ExitCode == 0, $"Installer exited with code {process.ExitCode}: {Path.GetFileName(executable)}.");
    }
}
