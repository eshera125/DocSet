using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;

// Воспроизводит наблюдения текущего checkout, а не проверяет готовность целевой архитектуры.
// Не принимает пути пользователя. Исходники, БД и файлы создаются только в новой папке TEMP.
// Код возврата 0 означает завершение диагностики; значения P01–P12 требуют чтения по плану тестов.
string root = Path.Combine(Path.GetTempPath(), "DocSet-file-audit-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var files = new FileSystemDocumentFiles();
string Source(string directory, string name, string content)
{
    string folder = Path.Combine(root, directory);
    Directory.CreateDirectory(folder);
    string path = Path.Combine(folder, name);
    File.WriteAllText(path, content);
    return path;
}
void Report(string key, object value) => Console.WriteLine(key + "=" + value);

string store = Path.Combine(root, "store");
string first = Source("input", "certificate.pdf", "same bytes");
var a = files.Import(first, store);
var b = files.Import(Source("input", "passport.pdf", "same bytes"), store);
Report("P01_SameHash", a.Hash == b.Hash);
Report("P01_DifferentPaths", a.RelativePath != b.RelativePath);
Report("P01_PhysicalCopies", Directory.GetFiles(store, "*", SearchOption.AllDirectories).Length);
Report("P02_TraversalEscapes", files.Resolve(store, "../outside.pdf") == Path.Combine(root, "outside.pdf"));
Report("P02_AbsoluteAccepted", files.Resolve(store, first) == first);
var inStore = files.Import(Source("store/inbox", "editable.pdf", "v1"), store);
Report("P03_InStoreBypassesManagedLayout", inStore.RelativePath == Path.Combine("inbox", "editable.pdf"));

var site = new ObjectSite { Name = "Synthetic audit" };
var card = new Material { Name = "Synthetic card" };
var shared = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Passport", FilePath = a.RelativePath, FileHash = a.Hash };
card.Documents.Add(shared);
var catalog = new ObjectCatalog(site, [], [], [], [card], [], [], [], []);
var acts = new List<Act>();
var data = new ObjectData(catalog, () => acts, files, Path.Combine(root, "object"), store);
Directory.CreateDirectory(data.ObjectFolder!);
var om = data.AddToObject(card);
var om2 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = site.Id, DisplayName = "Second" }).Item;
var doc = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Certificate" };
om.Documents.Add(doc);
data.SelectObjectMaterial(om);
Report("P04_HistoryBeforeAttach", data.ObjectDocuments.History.CanUndo);
data.AttachFile(doc, first);
data.DetachFile(doc);
Report("P04_HistoryAfterAttachDetach", data.ObjectDocuments.History.CanUndo);
data.AttachFile(doc, first);
string storedPath = data.FullPath(doc)!;
data.ObjectDocuments.DeleteRows([data.ObjectDocuments.RowOf(doc)!]);
Report("P05_UndoBeforeSelection", data.ObjectDocuments.History.CanUndo);
data.SelectObjectMaterial(om2);
data.SelectObjectMaterial(om);
Report("P05_UndoAfterSelection", data.ObjectDocuments.History.CanUndo);
Report("P05_BytesStillExist", File.Exists(storedPath));

var act = new Act { ObjectId = site.Id, NumberBase = 1, WorkName = "Synthetic work" };
act.AddMaterial(om.Id, [shared.Id]);
acts.Add(act);
using (var repo = new SqliteObjectRepository(Path.Combine(data.ObjectFolder!, "object.docset")))
{
    repo.ReplaceObject(catalog, acts);
    data.AcceptChanges();
    data.ObjectMaterials.DeleteRows([data.ObjectMaterials.RowOf(om)!]);
    data.PrepareSave();
    repo.SaveChanges(new ObjectChanges(acts, [], catalog));
    data.AcceptChanges();
    Report("P06_UndoAfterSave", data.ObjectMaterials.Undo());
    Report("P06_RowRestored", catalog.ObjectMaterial(om.Id) is not null);
    Report("P06_ActLinksRestored", act.Materials.Count);

    var scheme = data.Schemes.Editor.AddRow();
    scheme.Document.LegacyId = 1;
    data.AttachFile(scheme.Document, Source("scheme", "drawing.pdf", "scheme"));
    act.SupportingDocumentIds.Add(scheme.DocumentId);
    repo.SaveChanges(new ObjectChanges(acts, [], catalog));
    data.AcceptChanges();
    data.Schemes.Editor.DeleteRows([scheme]);
    repo.SaveChanges(new ObjectChanges(acts, [], catalog));
    data.AcceptChanges();
    Report("P07_SchemeUndoAfterSave", data.Schemes.Editor.Undo());
    Report("P07_SchemeRowRestored", catalog.SupportingDocument(scheme.DocumentId) is not null);
    Report("P07_SchemeActLinksRestored", act.SupportingDocumentIds.Count);

    var protocol = new SupportingDocument { ObjectId = site.Id, Kind = SupportingDocumentKind.TestReport, LegacyId = 1 };
    catalog.AddSupportingDocument(protocol);
    data.AttachFile(protocol, Source("protocol", "drawing.pdf", "protocol"));
    act.SupportingDocumentIds.AddRange([scheme.DocumentId, protocol.Id]);
    var generation = new AosrGenerationService(repo, new Renderer(), new ObjectLocation("Synthetic", data.ObjectFolder!), files: files, libraryFolder: store);
    var attachments = generation.Attachments(act, catalog);
    Report("P08_AttachmentCount", attachments.Count);
    Report("P08_UniqueTargetNames", attachments.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
}

File.WriteAllText(files.Resolve(store, a.RelativePath)!, "external modification");
Report("P09_FileStateAfterExternalChange", data.FileState(shared));
Report("P09_HashStillMatches", files.Hash(data.FullPath(shared)!) == shared.FileHash);

// Copy only a synthetic project into a different workspace, as a user would in Explorer.
var workspace = new FileSystemObjectWorkspace(Path.Combine(root, "workspace-a"));
var location = workspace.CreateObjectFolder("Portable");
using (var library = workspace.OpenLibrary())
{
    var imported = files.Import(first, library.Folder);
    card.Documents[0].FilePath = imported.RelativePath;
    card.Documents[0].FileHash = imported.Hash;
    library.Save(LibraryChanges.Upsert(new LibrarySnapshot([card], [], [], [])));
    var portableCatalog = new ObjectCatalog(new ObjectSite { Name = "Portable" }, [], [], [], [card], [], [], [], []);
    var portableData = new ObjectData(portableCatalog, () => [], files, location.Folder, library.Folder);
    portableData.AddToObject(card);
    using var repo = workspace.Open(location);
    repo.ReplaceObject(portableCatalog, []);
}
var destination = new FileSystemObjectWorkspace(Path.Combine(root, "workspace-b"));
var copy = destination.CreateObjectFolder("PortableCopy");
File.Copy(Path.Combine(location.Folder, "object.docset"), Path.Combine(copy.Folder, "object.docset"));
using (var session = ObjectSession.Open(destination, copy, new Renderer()))
{
    var loaded = new ObjectData(session.Catalog, () => [], files, copy.Folder, session.Library.Folder);
    var loadedDoc = session.Catalog.DocumentsOf(session.Catalog.ObjectMaterials.Single()).Single();
    Report("P10_MetadataRestoredToLibrary", session.RestoredToLibrary);
    Report("P10_SharedBytesAvailableAfterCopy", File.Exists(loaded.FullPath(loadedDoc)));
}
var rd = data.Design.Add(new DesignDocument { ObjectId = site.Id, Section = "Synthetic RD" }).Item;
data.Design.History.Clear();
var next = data.NewDesignRevision(rd, "Rev2");
Report("P11_NewRevisionUndo", data.Design.Undo());
Report("P11_NewRevisionStillPresent", catalog.DesignDocument(next.Id) is not null);
Report("P11_OldRevisionStillSuperseded", rd.SupersededById == next.Id);

var existing = new Material { Name = "Existing target card" };
var local = new ObjectMaterial { ObjectId = site.Id, DisplayName = "Local material" };
local.Documents.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Certificate" });
var pubCatalog = new ObjectCatalog(site, [], [], [], [existing], [local], [], [], []);
var pubData = new ObjectData(pubCatalog, () => [], files, Path.Combine(root, "publication"), store);
pubData.PublishObjectMaterial(local, existing, [local.Documents.Single().Id]);
Report("P12_PublishBound", local.MaterialId == existing.Id);
Report("P12_PublishObjectUndoAvailable", pubData.ObjectMaterials.History.CanUndo);
Report("P12_PublishLibraryUndoAvailable", pubData.LibraryMaterials.History.CanUndo);
Report("SyntheticRoot", root);

sealed class Renderer : IAosrDocumentRenderer
{
    public TemplateCheck ValidateTemplate(string path) => throw new NotSupportedException();
    public string ComputeInputHash(Act act, ObjectCatalog catalog, string templateVersion) => throw new NotSupportedException();
    public AosrRenderResult Render(Act act, ObjectCatalog catalog, string templatePath, string outputPath, DateTimeOffset generatedAt) => throw new NotSupportedException();
}
