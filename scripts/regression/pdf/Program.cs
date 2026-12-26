using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Pdf;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Workspace;

if (args.Length is < 1 or > 2)
    throw new ArgumentException("Укажите временную папку контрольного прогона и, при необходимости, путь к шаблонам");
string root = Path.GetFullPath(args[0]);
string templates = args.Length == 2 ? Path.GetFullPath(args[1]) : GoldenCaseFiles.Locate().TemplatesDirectory;
var engine = LocalPdfBatchEngine.FromEnvironment();
Console.WriteLine(engine.CheckAvailability(default));
var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "workspace"));
var location = ObjectSetup.Create(workspace, "Тестовый корпус", "г. Тестовый, ул. Проектная, д. 1", templates);
using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());
var first = new Act
{
    ObjectId = session.Catalog.Site.Id, NumberBase = 14, WorkName = "Монтаж испытательного трубопровода на контрольном участке корпуса",
    StartDate = new(2026, 5, 3), EndDate = new(2026, 5, 8), ActDate = new(2026, 5, 10), Copies = "3",
};
var second = first.Duplicate();
second.NumberBase = 27;
second.WorkName = "Контроль креплений и испытание трубопровода на герметичность";
var design = new DesignDocument { ObjectId = first.ObjectId, Code = "ТЕСТ-РД-01", Section = "План испытательного участка", Sheets = "4–8" };
session.Catalog.AddDesignDocument(design);
first.AddDesign(design.Id);
var reference = session.Files.Import(Path.Combine(root, "input", "attachment.pdf"), location.Folder);
design.FilePath = reference.RelativePath;
design.FileHash = reference.Hash;

for (int i = 1; i <= 45; i++)
{
    string? name = i switch { 1 => "attachment.pdf", 2 => "portrait.png", 3 => "landscape.jpg", _ => null };
    var stored = name is null ? null : session.Files.Import(Path.Combine(root, "input", name), location.Folder);
    var document = new SupportingDocument
    {
        ObjectId = first.ObjectId, Number = i.ToString(), Title = "Контроль качества соединений испытательного трубопровода и участка монтажа",
        TypeText = i == 3 ? "Протокол испытаний" : "Исполнительная схема", SheetCount = i == 1 ? 2 : 1,
        Kind = i == 3 ? SupportingDocumentKind.TestReport : SupportingDocumentKind.ExecutiveScheme,
        Date = first.ActDate, FilePath = stored?.RelativePath, FileHash = stored?.Hash,
    };
    session.Catalog.AddSupportingDocument(document);
    first.SupportingDocumentIds.Add(document.Id);
}
session.Save(LibraryChanges.Upsert(LibrarySnapshot.Empty), new([first, second], [], session.Catalog));
var batch = new BatchGenerationService(session.Generation, session.Files, location, engine);
var options = new BatchOutputOptions(Pdf: true, CombinedPdf: true) { PdfSections = [KitSection.Protocols, KitSection.Schemes] };
var timer = System.Diagnostics.Stopwatch.StartNew();
var result = batch.Generate(session.Generation.PlanBatch([second.Id, first.Id]), options, Path.Combine(root, "output"), BatchReleaseMode.DraftsAllowed);
Console.WriteLine($"Пакет: {timer.Elapsed.TotalSeconds:F1} с, {result.Status}, {result.CombinedPdf?.Pages} стр.");
if (result.CombinedPdf is null || result.Acts.Any(a => a.Pdf is null))
    throw new InvalidOperationException(string.Join(Environment.NewLine, result.Acts.SelectMany(a => a.Issues)
        .Where(i => i.Level == BatchIssueLevel.Error).Select(i => i.Message)));
string controls = Directory.CreateDirectory(Path.Combine(root, "controls")).FullName;
foreach (var act in result.Acts)
{
    string actFolder = Path.Combine(result.Folder!, act.Folder!);
    var kit = JsonSerializer.Deserialize<KitManifest>(File.ReadAllText(Path.Combine(actFolder, AosrGenerationService.ManifestName)))!;
    foreach (var file in kit.Outputs.Where(f => f.Kind is ActTypes.Aosr or GeneratedArtifact.KindSupportingRegistry))
    {
        string output = Path.Combine(controls, act.Folder![..3] + (file.Kind == ActTypes.Aosr ? "-act" : "-registry") + ".pdf");
        engine.ConvertOffice(Path.Combine(actFolder, file.Name), output, default);
    }
}
