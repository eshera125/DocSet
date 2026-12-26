using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    private CloudProfileStore FixtureProfiles => new(Path.Combine(root, "offline-ai"));
    private string FixturePosts => Path.Combine(root, "fixture-posts.txt");
    private string FixtureRequests => Path.Combine(root, "fixture-requests.jsonl");
    private string FixturePause => Path.Combine(root, "pause-response");
    private int PostCount() => File.Exists(FixturePosts) ? File.ReadLines(FixturePosts).Count() : 0;

    public void FoundationF3Batch()
    {
        var location = SeedCloudMaterial();
        var profile = SeedCloudProfile();
        var (process, main) = StartCloudFixture();
        Open(main, location.Name);
        SetCloudPolicy(process, main, AiAccessMode.UseApi, profile.Name);
        var profiles = FixtureProfiles;
        Require(profiles.ReadAutomaticProfile()?.Id == profile.Id && profiles.Snapshot.Allows(AiPurpose.MaterialRecognition),
            "Active API profile was not saved through the UI.");
        Require(PostCount() == 0, "Activation sent a request before the command.");
        var paths = Enumerable.Range(1, 3).Select(index => CloudPdf(index)).ToArray();
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", [paths[0]]);
        Until("single attached document recognized", () => ReadDocuments(location).Count(document => document.Number == "UCH-42") == 1, 60);
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", paths[1..]);
        Until("batch attached without additional transfer prompts", () =>
            ReadDocuments(location).Count(document => document.Number == "UCH-42") == 3, 90);
        RequireNoNativeDialogs(process, "Foundation F3 batch");
        Require(PostCount() == 3, $"Expected 3 fixture POSTs, got {PostCount()}.");
        var charges = profiles.Budget.Read();
        Require(charges.Settings.UserLimits.Length == 0 && charges.Charges.Count == 3 &&
            charges.Charges.All(entry => entry.Actual == .01m && !entry.HasMonetaryReserve && !entry.HasMonetaryLimit),
            "Unexpected count or accounting for the controlled no-budget path.");
        Close(process, main);
    }

    public void RecognitionMaterialMixedBatch()
    {
        var location = SeedCloudMaterial();
        var profile = SeedCloudProfile();
        var (process, main) = StartCloudFixture();
        Open(main, location.Name);
        SetCloudPolicy(process, main, AiAccessMode.UseApi, profile.Name);
        Require(PostCount() == 0, "Activation sent a request before the mixed command.");

        string pdf = CloudPdf(1);
        string png = MixedImage("mixed-photo.png", jpeg: false, 40);
        string jpg = MixedImage("mixed-photo.jpg", jpeg: true, 120);
        string jpeg = MixedImage("mixed-scan.jpeg", jpeg: true, 200);
        string duplicate = Path.Combine(_workspace.Root, "mixed-photo-copy.jpeg");
        File.Copy(jpg, duplicate);
        string brokenPdf = MixedBytes("mixed-broken.pdf", Encoding.ASCII.GetBytes("this is not a pdf document"));
        string brokenPng = MixedBytes("mixed-broken.png", Encoding.ASCII.GetBytes("this is not a png image"));
        string unavailable = Path.Combine(_workspace.Root, "mixed-locked.pdf");
        File.WriteAllBytes(unavailable, File.ReadAllBytes(pdf));
        string[] batch = [pdf, png, jpg, jpeg, duplicate, brokenPdf, brokenPng, unavailable];

        using (new FileStream(unavailable, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            OpenMaterial(main);
            AttachFromDialog(process, main, "MaterialsAttachFilesButton", batch);
            Until("four mixed originals attached and analyzed", () =>
                ReadDocuments(location).Length == 4 && PostCount() == 4, 120);
        }
        Until("mixed receipt published for all eight inputs", () =>
        {
            string text = Text(main);
            return text.Contains("Всего: 8", StringComparison.Ordinal) &&
                text.Contains("Ошибок: 3", StringComparison.Ordinal);
        }, 60);
        RequireNoNativeDialogs(process, "mixed material selection");
        string summary = Text(main);
        Require(summary.Contains("Всего: 8", StringComparison.Ordinal) &&
            summary.Contains("Сохранено: 4", StringComparison.Ordinal) &&
            summary.Contains("Дубликатов: 1", StringComparison.Ordinal) &&
            summary.Contains("Ошибок: 3", StringComparison.Ordinal) &&
            summary.Contains("Запросов API: 4", StringComparison.Ordinal), summary);
        var reportRows = Find(main, "MaterialAttachmentRowsGrid");
        Until("mixed receipt keeps one row per input", () =>
        {
            try { return ((GridPattern)reportRows.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 8; }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException) { return false; }
        }, 30);
        var stored = ReadDocuments(location);
        Require(stored.Length == 4 && stored.All(document =>
            document.FilePath is { Length: > 0 } path &&
            path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(document.FileHash)),
            "Mixed selection did not store four canonical PDF originals with hashes.");

        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", [pdf, png, jpg, jpeg]);
        Until("repeat receipt published for four duplicates", () =>
        {
            string text = Text(main);
            return text.Contains("Всего: 4", StringComparison.Ordinal) &&
                text.Contains("Сохранено: 0", StringComparison.Ordinal) &&
                text.Contains("Дубликатов: 4", StringComparison.Ordinal) &&
                text.Contains("Запросов API: 0", StringComparison.Ordinal);
        }, 60);
        RequireNoNativeDialogs(process, "mixed repeat selection");
        Require(ReadDocuments(location).Length == 4, "A repeated mixed selection created another document.");
        Require(PostCount() == 4, "A repeated mixed selection sent another request.");
        Close(process, main);
    }

    public void CloudManualProfilePages()
    {
        var location = SeedCloudMaterial();
        var profile = SeedCloudProfile();
        var (process, main) = StartCloudFixture();
        Open(main, location.Name);
        SetCloudPolicy(process, main, AiAccessMode.UseApi, profile.Name);
        string source = CloudPdf(9, secondPage: true);
        OpenMaterial(main);
        Invoke(main, "Распознать документ…", byName: true);
        PickFiles(process, "Выберите документ материала", [source]);
        var dialog = Window(process, "Распознать документ");
        try
        {
            var pages = Find(dialog, "CloudRecognitionPagesList");
            AutomationElement[] Items() => pages.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().ToArray();
            Until("two manual pages prepared", () => Items().Length == 2, 60);
            Require(SelectedNames(Find(dialog, "CloudRecognitionProfileCombo")).Contains(profile.Name, StringComparison.Ordinal),
                "The default manual profile differs from the active profile.");
            var boxes = Items().Select(item => item.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox))).ToArray();
            var run = Find(dialog, "CloudRecognitionRunButton", pattern: InvokePattern.Pattern);
            Until("manual preview never sends", () => PostCount() == 0 && run.Current.IsEnabled, 60);
            Require(!Text(dialog).Contains("Разрешаю отправить", StringComparison.Ordinal),
                "The manual cloud dialog still asks for transfer consent.");

            foreach (var box in boxes) SetChecked(box, false);
            Until("empty page selection blocks the request", () => !run.Current.IsEnabled, 30);
            Require(PostCount() == 0, "An empty page selection reached the transport.");

            SetChecked(boxes[1], true);
            Select(Items()[1]);
            Until("exactly one page is ready to send", () => run.Current.IsEnabled, 30);
            Invoke(run);
            var review = Window(process, "Проверка распознанного документа");
            Until("one request for the selected page", () => PostCount() == 1, 60);
            var log = FixtureLog();
            Require(log.Length == 1 && log[0].Model == profile.Model && log[0].Images == 1 &&
                log[0].Labels.Any(label => label.StartsWith("Страница оригинала 2.", StringComparison.Ordinal)) &&
                log[0].Labels.All(label => !label.StartsWith("Страница оригинала 1.", StringComparison.Ordinal)),
                "The fixture did not receive exactly the second physical page.");
            RequireNoNativeDialogs(process, "manual cloud request");
            CloseDialog(review);
        }
        finally { CloseDialog(dialog); }

        OpenMaterial(main);
        Invoke(main, "Распознать документ…", byName: true);
        PickFiles(process, "Выберите документ материала", [source]);
        var cached = Window(process, "Распознать документ");
        try
        {
            var reviewButton = Find(cached, "CloudRecognitionReviewButton", enabled: true, pattern: InvokePattern.Pattern);
            Until("compatible saved answer is available without a request", () => reviewButton.Current.IsEnabled, 60);
            Require(PostCount() == 1, "Opening a saved manual result sent a new request.");
            Invoke(reviewButton);
            var review = Window(process, "Проверка распознанного документа");
            Require(PostCount() == 1, "The cached manual result was sent again.");
            RequireNoNativeDialogs(process, "cached manual result");
            CloseDialog(review);
        }
        finally { CloseDialog(cached); }
        Close(process, main);
    }

    private string MixedBytes(string name, byte[] bytes)
    {
        string path = Path.Combine(_workspace.Root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string MixedImage(string name, bool jpeg, byte tone)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var canvas = visual.RenderOpen())
        {
            System.Windows.Media.Brush background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(tone, (byte)(255 - tone), 128));
            canvas.DrawRectangle(background, null, new System.Windows.Rect(0, 0, 600, 800));
            var text = new System.Windows.Media.FormattedText("Synthetic material scan " + name,
                CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface("Arial"), 26, System.Windows.Media.Brushes.Black, 1);
            canvas.DrawText(text, new System.Windows.Point(40, 80));
        }
        var raster = new System.Windows.Media.Imaging.RenderTargetBitmap(600, 800, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        raster.Render(visual);
        System.Windows.Media.Imaging.BitmapEncoder encoder = jpeg
            ? new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 }
            : new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(raster));
        string path = Path.Combine(_workspace.Root, name);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private sealed record FixtureRequest(string Model, int Images, string[] Labels);

    private FixtureRequest[] FixtureLog()
    {
        if (!File.Exists(FixtureRequests)) return [];
        return File.ReadAllLines(FixtureRequests).Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            return new FixtureRequest(
                root.GetProperty("model").GetString() ?? "",
                root.GetProperty("images").GetInt32(),
                root.GetProperty("labels").EnumerateArray().Select(item => item.GetString() ?? "").ToArray());
        }).ToArray();
    }

    public void FoundationF3Revocation()
    {
        var location = SeedCloudMaterial();
        var profile = SeedCloudProfile();
        MakeLegacyStrictPolicy(profile);
        var (process, main) = StartCloudFixture();
        Open(main, location.Name);
        var settings = OpenPolicySettings(process, main);
        Value(settings, "SettingsSearchBox", "доступность расходы");
        Until("legacy strict migration requires explicit activation", () =>
            Locate(settings, "SettingsAiModeBadge")?.Current.Name == "Требуется подтверждение" &&
            FixtureProfiles.Snapshot.UnavailableReason == AiAccessUnavailableReason.MigrationConfirmationRequired, 30);
        CloseDialog(settings);
        Require(PostCount() == 0, "Legacy strict migration sent a request before activation.");
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", [CloudPdf(1)]);
        Until("local attachment before explicit activation", () => ReadDocuments(location).Length == 1, 60);
        Require(PostCount() == 0, "An unactivated legacy profile reached the transport.");
        RequireNoNativeDialogs(process, "legacy local attachment");

        SetCloudPolicy(process, main, AiAccessMode.UseApi, profile.Name);
        RequireNoNativeDialogs(process, "legacy strict activation");
        Require(FixtureProfiles.ReadAutomaticProfile()?.Id == profile.Id &&
            FixtureProfiles.Snapshot.Allows(AiPurpose.MaterialRecognition),
            "Explicit activation did not enable the active API profile.");
        string pause = FixturePause;
        File.WriteAllText(pause, "");
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", [CloudPdf(2)]);
        Until("simulated POST started", () => PostCount() == 1, 45);
        // This driver is a separate Windows process reading and changing the real DPAPI profile store.
        FixtureProfiles.SetProcessingMode(CloudProcessingMode.LocalOnly);
        Until("transport cancelled and possible spend retained", () => FixtureProfiles.Budget.Read().Charges is
            [{ State: CloudChargeState.Unknown, Failure: CloudFailure.ConsentRevoked }], 15);
        File.Delete(pause);
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", [CloudPdf(3)]);
        Until("local attachment after revocation", () => ReadDocuments(location).Length == 3, 45);
        Require(PostCount() == 1, "A new send occurred after revocation.");
        Require(ReadDocuments(location).All(document => document.Number != "UCH-42"),
            "A late cloud application occurred after revocation.");
        RequireNoNativeDialogs(process, "revoked local attachment");
        Close(process, main);
    }

    public void FoundationF3CrashAndCleanup()
    {
        var location = SeedCloudMaterial();
        var profile = SeedCloudProfile();
        var paths = new[] { CloudPdf(1), CloudPdf(2) };
        string crash = Path.Combine(root, "crash-in-save");
        File.WriteAllText(crash, "");
        var (process, main) = StartCloudFixture();
        Open(main, location.Name);
        SetCloudPolicy(process, main, AiAccessMode.UseApi, profile.Name);
        OpenMaterial(main);
        AttachFromDialog(process, main, "MaterialsAttachFilesButton", paths);
        Until("reached the real save journal inside the application", () => File.Exists(crash + ".reached"), 65);
        var history = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var batch = history.ReadBatches().Single();
        var first = batch.Targets.Single(target => history.ReadCheckpoint(target.JobId).Progress == MaterialRecognitionProgress.Applying);
        Require(PostCount() == 1 && history.ReadCheckpoint(first.JobId).AppliedFingerprint is not null,
            "The crash did not occur between the response and completion.");
        process.Kill();
        Require(process.WaitForExit(15000), "The application did not exit.");
        File.Delete(crash);
        (process, main) = StartCloudFixture();
        Open(main, location.Name);
        OpenMaterial(main);
        Invoke(main, "MaterialAttachmentResumeButton");
        Until("recovered batch without repeating the committed recognition", () =>
            batch.Targets.All(target => CheckpointReached(history, target.JobId, MaterialRecognitionProgress.Finished)), 60);
        Require(PostCount() == 2 && ReadDocuments(location).All(document => document.Number == "UCH-42"),
            "Recovery did not preserve the first result and continue with the second document.");

        var saved = history.ReadAutomatic(first.DocumentId).Single();
        {
            var pdf = ReadDocuments(location).Single(document => document.Id == first.DocumentId);
            var physical = new FileSystemDocumentFiles().Resolve(location.Folder, pdf.FilePath)!;
            var id = Guid.NewGuid();
            var source = new RecognitionSource(physical, Path.GetFileName(physical), first.Sha256, new FileInfo(physical).Length);
            var result = new RecognitionResult(id, source, RecognizedKind.Passport,
                [new(1, RecognitionProvider.LocalPdfText, [new("Synthetic detailed OCR text")])], saved.Fields, [], [], new());
            history.Save(new(id, physical, new(), RecognitionJobState.Ready, result, Sha256: first.Sha256));
            history.RecordImport(new(first.DocumentId, first.MaterialId, first.Sha256,
                [new(id, source.OriginalName, source.Sha256, 1, 1)], DateTimeOffset.UtcNow));
            OpenAiMenu(process, main, "MenuSettingsAiAdvanced");
            var settingsWin = Window(process, "Настройки");
            Value(settingsWin, "SettingsSearchBox", "хранение очистка");
            Invoke(settingsWin, "SettingsAiClearDetailedDataButton");
            var prompt = Window(process, "Очистка данных AI", native: true);
            Affirm(prompt);
            Until("full OCR text removed with structured evidence intact", () =>
                history.ReadJob(id).Result is { DetailsRemoved: true } compact && compact.Fields.Any(field => field.Value == "UCH-42"));
            Require(File.Exists(physical) && Hash(physical) == first.Sha256 && PostCount() == 2 &&
                history.ReadAutomatic(first.DocumentId).Single().Id == saved.Id,
                "Cleanup changed originals or lost a reusable result.");
            CloseDialog(settingsWin);
        }

        OpenMaterial(main);
        Invoke(main, "MaterialAttachmentResumeButton");
        Until("completed results reused after cleanup", () => Text(main).Contains("Возобновление завершено."));
        Require(PostCount() == 2, "Cleanup caused a new charge.");
        Close(process, main);
    }

    private static bool CheckpointReached(JsonRecognitionStore history, Guid jobId, MaterialRecognitionProgress expected)
    {
        try { return history.ReadCheckpoint(jobId).Progress == expected; }
        catch (IOException error) when (error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
        {
            // The application atomically replaces this checkpoint while the separate acceptance process polls it.
            return false;
        }
    }

    private ObjectLocation SeedCloudMaterial()
    {
        var location = Seed("F3 synthetic material");
        using var session = Read(_workspace, location);
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        _ = data.AddObjectMaterialsFromText("F3 sample material").Single();
        session.Save(NoLibraryChanges, new([], [], session.Catalog));
        return location;
    }

    private CloudProfile SeedCloudProfile(bool activate = false)
    {
        var store = FixtureProfiles;
        var profile = new CloudProfile(Guid.NewGuid(), "Synthetic OpenRouter", CloudProviderKind.OpenRouter,
            CloudEndpoints.OpenRouter, "fixture/model", MaxPages: 4);
        if (activate)
        {
            _ = store.Activate(profile, "fixture-f3-sandbox-key");
        }
        else
        {
            store.Save(new CloudSettings(true, profile.Id, Profiles: [profile]),
                new Dictionary<Guid, string?> { [profile.Id] = "fixture-f3-sandbox-key" });
        }
        return profile;
    }

    private void MakeLegacyStrictPolicy(CloudProfile profile)
    {
        string path = Path.Combine(root, "offline-ai", "profiles.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var settings = node["Settings"]!.AsObject();
        settings["UseOwnApi"] = true;
        settings["Primary"] = profile.Id.ToString();
        node["PolicyVersion"] = 0;
        node.Remove("AccessMode");
        node.Remove("ActiveProfileId");
        node.Remove("AllowedPurposes");
        node.Remove("MigrationConfirmationRequired");
        node.Remove("MigrationNotice");
        node.Remove("StoredUnavailableReason");
        node["AutomaticProfile"] = profile.Id.ToString();
        node["AutomaticTerms"] = "foundation-f3-profile-text-and-images-v1";
        node["Mode"] = (int)CloudProcessingMode.Strict;
        node["CaptureNextResponse"] = false;
        node["PolicyRevision"] = Guid.NewGuid().ToString();
        File.WriteAllText(path, node.ToJsonString());
    }

    private (Process, AutomationElement) StartCloudFixture(FileSystemObjectWorkspace? workspace = null)
    {
        var process = driver.LaunchFixture("--workspace", (workspace ?? _workspace).Root);
        var main = Window(process, "DocSet");
        Find(main, "CreateWorkingObject");
        return (process, main);
    }

    private sealed record StoredMaterialDocument(Guid Id, string Number, string? FilePath, string? FileHash,
        Guid MaterialId, string MaterialName);

    private static StoredMaterialDocument[] ReadDocuments(ObjectLocation location)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = FileSystemObjectWorkspace.DatabasePath(location), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT d.id, d.number, d.file_path, d.file_hash, d.object_material_id, COALESCE(m.display_name, '')
            FROM material_document d
            LEFT JOIN object_material m ON m.id = d.object_material_id
            WHERE d.object_material_id IS NOT NULL
            ORDER BY d.id
            """;
        using var reader = query.ExecuteReader();
        var documents = new List<StoredMaterialDocument>();
        while (reader.Read())
            documents.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Guid.Parse(reader.GetString(4)), reader.GetString(5)));
        return documents.ToArray();
    }

    private string CloudPdf(int index, bool secondPage = false)
    {
        string path = Path.Combine(_workspace.Root, $"cloud-{index}.pdf");
        using var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = pdf.AddPage(595, 842);
        string[] lines = ["Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", $"Fixture {index}"];
        for (int line = 0; line < lines.Length; line++)
            page.AddText(lines[line], 22, new(45, 770 - 50 * line), font);
        if (secondPage)
        {
            var annex = pdf.AddPage(595, 842);
            for (int line = 0; line < lines.Length; line++)
                annex.AddText(lines[line], 22, new(45, 770 - 50 * line), font);
            annex.AddText("Second sheet", 22, new(45, 520), font);
        }
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private static void OpenMaterial(AutomationElement main)
    {
        Invoke(main, "Materials");
        if (Locate(main, "Документы материала", byName: true, pattern: TogglePattern.Pattern) is { } documentsToggle)
        {
            var toggle = (TogglePattern)documentsToggle.GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState == ToggleState.On)
            {
                toggle.Toggle();
                Until("material registry visible", () => toggle.Current.ToggleState == ToggleState.Off);
            }
        }
        var cell = Wait("synthetic material row", () => main.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "F3 sample material")).Cast<AutomationElement>()
            .FirstOrDefault(candidate => !candidate.Current.IsOffscreen));
        cell.SetFocus();
        var row = TreeWalker.ControlViewWalker.GetParent(cell);
        while (row is not null && !row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
            row = TreeWalker.ControlViewWalker.GetParent(row);
        if (row is not null) Select(row);
    }

    private static void OpenAiMenu(Process process, AutomationElement main, string automationId)
    {
        var appMenu = Find(main, "AppMenuButton", enabled: true, pattern: InvokePattern.Pattern);
        Focus(main, appMenu);
        Invoke(appMenu);
        foreach (var id in new[] { "MenuCategorySettings", "MenuSettingsAi" })
        {
            var item = InProcessById(process, id, ControlType.MenuItem);
            ((ExpandCollapsePattern)item.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        }
        Invoke(InProcessById(process, automationId, ControlType.MenuItem));
    }

    private static AutomationElement OpenPolicySettings(Process process, AutomationElement main)
    {
        OpenAiMenu(process, main, "MenuSettingsAutoRecognition");
        var settings = Window(process, "Настройки");
        Value(settings, "SettingsSearchBox", "режим доступа профиль");
        return settings;
    }

    private static string SelectedNames(AutomationElement combo)
    {
        try
        {
            if (combo.TryGetCurrentPattern(SelectionPattern.Pattern, out object? pattern))
                return string.Join(",", ((SelectionPattern)pattern).Current.GetSelection().Select(item => item.Current.Name));
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { }
        return "";
    }

    private static void ChooseSettingValue(AutomationElement combo, string label)
    {
        var pattern = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        pattern.Expand();
        var item = Wait($"combo option {label}", () =>
        {
            if (Locate(combo, label, byName: true, pattern: SelectionItemPattern.Pattern) is { } exact)
                return exact;
            var element = combo.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .FirstOrDefault(candidate =>
                    candidate.Current.Name.Contains(label, StringComparison.OrdinalIgnoreCase));
            while (element is not null && !element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
                element = TreeWalker.ControlViewWalker.GetParent(element);
            return element;
        });
        Select(item);
    }

    private static void SetCloudPolicy(Process process, AutomationElement main, AiAccessMode mode, string? profileName = null)
    {
        var settings = OpenPolicySettings(process, main);
        var modeCombo = Find(settings, "SettingsAiModeCombo", enabled: true, pattern: ExpandCollapsePattern.Pattern);
        string modeLabel = mode == AiAccessMode.UseApi ? "Использовать API" : "Только локально";
        if (!SelectedNames(modeCombo).Contains(modeLabel, StringComparison.Ordinal))
            ChooseSettingValue(modeCombo, modeLabel);
        if (mode == AiAccessMode.UseApi)
        {
            var profileCombo = Find(settings, "SettingsAiAutoProfileCombo", enabled: true, pattern: ExpandCollapsePattern.Pattern);
            if (!string.IsNullOrWhiteSpace(profileName) &&
                !SelectedNames(profileCombo).Contains(profileName, StringComparison.Ordinal))
                ChooseSettingValue(profileCombo, profileName);
            Invoke(settings, "SettingsAiSavePolicyButton");
            Until("cloud policy status updated",
                () => Text(settings).Contains("Профиль активирован для всех функций ИИ.", StringComparison.Ordinal), 30);
        }
        else
        {
            Invoke(settings, "SettingsAiSavePolicyButton");
            Until("local policy status updated",
                () => Text(settings).Contains("Режим «Только локально» сохранён. Старые разрешения отозваны.", StringComparison.Ordinal), 30);
        }
        CloseDialog(settings);
    }

    private static void Affirm(AutomationElement dialog)
    {
        var yes = Wait("Yes (IDYES)", () => dialog.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "6")));
        Invoke(yes);
    }

    private void AttachFromDialog(Process process, AutomationElement main, string buttonAutomationId,
        IReadOnlyList<string> paths, Action? afterPicker = null)
    {
        string? marker = CreatePickerMarker(paths);
        try
        {
            Invoke(main, buttonAutomationId);
            PickFiles(process, "Прикрепить документы материала", paths, marker);
            afterPicker?.Invoke();
        }
        finally
        {
            if (marker is not null)
            {
                try { File.Delete(marker); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string? CreatePickerMarker(IReadOnlyList<string> paths)
    {
        if (paths.Count <= 1 ||
            string.Join(" ", paths.Select(path => "\"" + path + "\"")).Length <= 240)
            return null;
        string? directory = Path.GetDirectoryName(Path.GetFullPath(paths[0]));
        if (string.IsNullOrEmpty(directory) ||
            !paths.All(path => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase)))
            return null;
        string marker = Path.Combine(directory, $"docset-picker-{Guid.NewGuid():N}{Path.GetExtension(paths[0])}");
        File.Copy(paths[0], marker);
        return marker;
    }

    private static void PickFiles(Process process, string pickerTitle, IReadOnlyList<string> paths, string? marker = null)
    {
        var picker = Window(process, pickerTitle, native: true);
        AutomationElement FindField() => Wait("attachment filename field", () => picker.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)).Cast<AutomationElement>()
            .FirstOrDefault(element => element.Current.AutomationId == "1148" || element.Current.Name.Contains("Имя файла")));
        string names = paths.Count == 1 ? paths[0] : string.Join(" ", paths.Select(path => "\"" + path + "\""));
        int handle = picker.Current.NativeWindowHandle;
        if (paths.Count > 1 && names.Length > 240)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(paths[0]));
            if (!string.IsNullOrEmpty(directory) &&
                paths.All(path => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase)))
            {
                string firstName = Path.GetFileName(paths[0]);
                string firstStem = Path.GetFileNameWithoutExtension(firstName);
                string? markerName = marker is null ? null : Path.GetFileName(marker);
                string? markerStem = marker is null ? null : Path.GetFileNameWithoutExtension(marker);
                bool InDirectory() =>
                    (Locate(picker, firstName, byName: true, pattern: SelectionItemPattern.Pattern) is not null ||
                     Locate(picker, firstStem, byName: true, pattern: SelectionItemPattern.Pattern) is not null) &&
                    (markerName is null ||
                     Locate(picker, markerName, byName: true, pattern: SelectionItemPattern.Pattern) is not null ||
                     Locate(picker, markerStem!, byName: true, pattern: SelectionItemPattern.Pattern) is not null);
                if (!InDirectory())
                {
                    SubmitFileDialogValue(picker, FindField(), directory);
                    Until("attachment picker navigated to folder", InDirectory);
                }
                names = string.Join(" ", paths.Select(path => "\"" + Path.GetFileName(path) + "\""));
            }
        }
        SubmitFileDialogValue(picker, FindField(), names);
        Until("attachment picker closed", () => !WindowVisible(handle));
    }

    private static void RequireNoNativeDialogs(Process process, string context)
    {
        var dialog = DesktopDriver.Windows(process).FirstOrDefault(window => window.Current.ClassName == "#32770");
        Require(dialog is null, $"Unexpected native confirmation dialog during {context}: {dialog?.Current.Name ?? "unknown"}.");
    }
}
