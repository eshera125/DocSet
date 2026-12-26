using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DocSet.Application.Acts;
using DocSet.Application.Generation;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

if (args.Length != 3 || !int.TryParse(args[0], out int count) || count is not (100 or 1000 or 10000))
    throw new ArgumentException("Expected 100, 1000 or 10000, a new output directory, and the bundled Templates directory.");
string root = Path.GetFullPath(args[1]);
if (Directory.Exists(root) || File.Exists(root))
    throw new IOException("Choose a new output directory.");
string templates = Path.GetFullPath(args[2]);
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
Directory.CreateDirectory(root);
var measurements = new List<Measurement>();
var resources = new List<ResourceSample>();
var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "workspace"));
var location = ObjectSetup.Create(workspace, "Синтетический корпус", "Испытательный участок", templates);
var renderer = new AosrDocumentRenderer();
var registry = new RegistryRenderer();
var empty = LibraryChanges.Upsert(LibrarySnapshot.Empty);
var date = new DateOnly(2026, 5, 15);
int materialCount = count / 10;
int versionedDocuments = Math.Min(materialCount, 20);
int processId = Environment.ProcessId;

try
{
    using (var session = Open(workspace, location))
    {
        var catalog = session.Catalog;
        var acts = new Act[count];
        var data = new ObjectData(catalog, () => acts.OfType<Act>(), session.Files, location.Folder, session.Library.Folder);
        for (int i = 0; i < materialCount; i++)
        {
            var card = data.CreateCard($"Труба стальная {i + 1:D4}", "Синтетический завод", "Контрольная партия");
            var material = data.AddToObject(card);
            data.SelectObjectMaterial(material);
            var document = data.ObjectDocuments.Add(new MaterialDocument
            {
                Scope = MaterialDocumentScope.Object, Number = $"К-26-{i + 1:D4}", DateText = "15.05.2026",
                Kind = "Паспорт качества", SheetCount = 1,
            }).Item;
            if (i < versionedDocuments)
            {
                string path = Path.Combine(root, "quality-certificate.txt");
                for (int version = 1; version <= 2; version++)
                {
                    File.WriteAllText(path, $"Синтетический паспорт {i + 1}, редакция {version}");
                    data.AttachFile(document, path);
                }
            }
            for (int row = i * 10; row < (i + 1) * 10; row++)
            {
                var act = new Act
                {
                    ObjectId = catalog.Site.Id, NumberBase = row + 1, SortOrder = row,
                    WorkName = row % 2 == 0 ? "Монтаж трубопровода" : "Монтаж опор трубопровода",
                    Level1 = $"Секция {row % 4 + 1}", Quantity = 10 + row % 8, Unit = "м",
                    StartDate = date.AddDays(-2), EndDate = date.AddDays(-1), ActDate = date,
                };
                act.AddMaterial(material.Id, [document.Id]);
                acts[row] = act;
            }
        }
        Measure("initial-save", () => Require(session.Commands.SaveWorkingSet(data.CollectLibraryChanges(), catalog,
            acts, acts, [], materialVersions: data.ObjectMaterialVersionEdits).IsSuccess, "Initial save was rejected."));
    }

    using (var session = MeasureResult("object-open", () => Open(workspace, location)))
    {
        var acts = session.InitialActs;
        Require(acts.Count == count, "Unexpected number of acts after reopening.");
        var data = MeasureResult("load-material-tables", () => new ObjectData(session.Catalog, () => acts,
            session.Files, location.Folder, session.Library.Folder, history: session.EditingHistory));
        Require(data.Catalog.ObjectMaterials.Count == materialCount && data.Catalog.Materials.Count == materialCount,
            "The reopened catalog has lost material links.");
        var grid = new GridEditor<ActRow>(ActColumns.Set, () => new ActRow(new Act { ObjectId = session.Catalog.Site.Id }));
        Measure("load-act-grid-model", () => grid.Load(acts.Select(act => new ActRow(act)).ToArray()));
        Measure("search-materials", () => Require(data.SearchObject("Труба").Count == materialCount, "Unexpected search result."));
        Measure("filter-sort-act-model", () => Require(acts.Where(act => act.Level1 == "Секция 1")
            .OrderByDescending(act => act.NumberBase).ToArray().Length == count / 4, "Unexpected filter result."));
        Measure("select-material-documents", () =>
        {
            foreach (var material in data.Catalog.ObjectMaterials.Take(30)) data.SelectObjectMaterial(material);
        });
        var rows = grid.Rows.ToArray();
        int edits = Math.Min(count, 1000);
        var pasteText = string.Join('\n', Enumerable.Repeat("Контрольная правка", edits));
        Measure("bulk-edit", () => Require(grid.Paste(pasteText, rows, [ColumnKeys.Note], [new GridCell(0, 0)]).CellsChanged == edits,
            "Bulk edit did not change every expected row."));
        Measure("undo", () => Require(grid.Undo() && acts[0].Note == "", "Undo did not restore the value."));
        Measure("redo", () => Require(grid.Redo() && acts[edits - 1].Note == "Контрольная правка", "Redo did not restore the edit."));
        Measure("bulk-insert-materials", () => Require(data.AddObjectMaterialsFromText(
            string.Join('\n', Enumerable.Range(1, edits).Select(i => $"Контрольный материал {i}"))).Count == edits,
            "Bulk insert did not create all expected rows."));
        Measure("undo-bulk-insert", () => Require(session.EditingHistory.Undo() && data.ObjectMaterials.Rows.Count == materialCount,
            "Bulk insert undo did not restore the count."));
        var changed = acts.Take(edits).ToArray();
        var draft = MeasureResult("autosave-persist", () => session.WriteDraft(new DraftContent(CatalogState.From(session.Catalog),
            acts.ToArray(), empty, [], null, [])));
        Require(draft is not null && session.ReadDrafts().Count == 1, "The draft receipt could not be read.");
        Measure("working-save", () => Require(session.Commands.SaveWorkingSet(empty, session.Catalog, acts, changed, [], draft: draft)
            .IsSuccess, "Working save was rejected."));
        session.AcceptDraftSave(draft);
        Measure("generate-single-draft", () => Require(session.Commands.GenerateDraft(acts[0].Id).IsSuccess, "Draft generation failed."));
        var batch = new BatchGenerationService(session.Generation, session.Files, session.Location);
        Measure("generate-batch-drafts-10", () =>
        {
            var result = batch.Generate(session.Generation.PlanBatch(acts.Take(10).Select(a => a.Id)),
                new(), Path.Combine(root, "batch"), BatchReleaseMode.DraftsAllowed);
            Require(result.Acts.Count == 10 && result.Acts.All(act => act.Folder is not null), "Batch generation failed.");
        });
        Sample("open");
    }

    var backup = new WorkspaceBackup("foundation-g-performance");
    string archive = Path.Combine(root, "backup");
    string restoredRoot = Path.Combine(root, "restored");
    var manifest = MeasureResult("backup-create", () => backup.Create(workspace.Root, archive));
    var restored = MeasureResult("backup-restore", () => backup.Restore(archive, restoredRoot));
    Require(restored.Id == manifest.Id && restored.Complete, "Backup receipt mismatch.");
    var restoredWorkspace = new FileSystemObjectWorkspace(restoredRoot);
    using (var session = Open(restoredWorkspace, restoredWorkspace.ListObjects().Single()))
    {
        Require(session.InitialActs.Count == count && session.Catalog.ObjectMaterials.Count == materialCount &&
            session.InitialActs[0].Note == "Контрольная правка", "Restored data differs.");
        var inventory = ((IVersionedDocumentFiles)session.Files).Inventory(session.Location.Folder);
        Require(inventory.Versions.Count >= 2 * versionedDocuments, "The restored workspace lost file versions.");
    }

    for (int cycle = 1; cycle <= 10; cycle++)
    {
        Measure("open-close", () => { using var session = Open(workspace, location); });
        Sample($"closed-{cycle}");
    }

    string ledgerRoot = Directory.CreateDirectory(Path.Combine(root, "ledger")).FullName;
    var ledger = new CloudBudgetLedger(ledgerRoot);
    var month = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
    var profile = Guid.Parse("5a9c7c34-6dc0-4b24-93c0-382ebddbbfad");
    var charges = Enumerable.Range(0, count).Select(i => new CloudCharge(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        profile, "synthetic-model", "USD", month.AddMinutes(i), .1m, CloudChargeState.Confirmed,
        .05m, 1000, 40, Provider: CloudProviderKind.OpenRouter)).ToArray();
    File.WriteAllText(Path.Combine(ledgerRoot, "budget.json"),
        JsonSerializer.Serialize(new { Version = 2, ledger.Read().Settings, Charges = charges }));
    for (int i = 0; i < 5; i++)
    {
        var history = MeasureResult("financial-history-read", () => ledger.Read());
        Measure("financial-history-summary", () => Require(
            CloudBudgetLedger.Summarize(history.Charges, month).Sum(row => row.Requests) == count, "Incomplete financial history."));
    }
}
finally
{
    File.WriteAllText(Path.Combine(root, "measurements.json"), JsonSerializer.Serialize(new
    {
        Count = count, MaterialCount = materialCount, VersionedDocuments = versionedDocuments, ProcessId = processId,
        Runtime = Environment.Version, Os = Environment.OSVersion.VersionString, Environment.ProcessorCount,
        Measurements = measurements, Resources = resources,
    }, new JsonSerializerOptions { WriteIndented = true }));
}

ObjectSession Open(FileSystemObjectWorkspace area, ObjectLocation target) => ObjectSession.Open(area, target, renderer, registry);
void Measure(string name, Action operation) => MeasureResult(name, () => { operation(); return true; });
T MeasureResult<T>(string name, Func<T> operation)
{
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    var timer = Stopwatch.StartNew();
    T result = operation();
    measurements.Add(new(name, timer.Elapsed.TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated));
    return result;
}

void Sample(string stage)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    using var process = Process.GetCurrentProcess();
    resources.Add(new(stage, GC.GetTotalMemory(false), process.WorkingSet64, process.PrivateMemorySize64,
        OperatingSystem.IsWindows() ? process.HandleCount : null));
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

internal sealed record Measurement(string Name, double Milliseconds, long ThreadAllocatedBytes);
internal sealed record ResourceSample(string Stage, long ManagedBytes, long WorkingSet, long PrivateBytes, int? Handles);
