using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class BatchPlanTests
{
    [Fact]
    public void PreviewPreservesSelectionOrderAndReportsMissingDocumentsAndActs()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var first = test.NewAct(session, 1);
        var second = test.NewAct(session, 1);
        var absent = Guid.NewGuid();
        var missing = new SupportingDocument { ObjectId = first.ObjectId, Title = "Схема без файла", Number = "1" };
        session.Catalog.AddSupportingDocument(missing);
        second.SupportingDocumentIds.Add(missing.Id);
        // Имитация ранее сохранённых черновиков с совпадающим номером для проверки предпросмотра плана.
        session.Repository.SaveChanges(new([first, second], [], session.Catalog));

        var plan = session.Generation.PlanBatch([second.Id, absent, first.Id, second.Id]);
        Assert.Equal(new[] { second.Id, absent, first.Id }, plan.Acts.Select(a => a.ActId));
        Assert.Equal(plan.Acts[0].Number, plan.Acts[2].Number);
        Assert.Contains(plan.Acts[0].Issues, i => i.Code == "attachment.unavailable" && i.DocumentId == missing.Id);
        Assert.Contains(plan.Acts[0].Issues, i => i.Code == "registry.plan");
        Assert.Null(plan.Acts[0].InputVersionId);
        Assert.False(plan.Acts[0].CanRelease(BatchReleaseMode.ReadyOnly));
        Assert.True(plan.Acts[0].CanRelease(BatchReleaseMode.DraftsAllowed));
        Assert.False(plan.Acts[1].CanDraft);
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(second.Id));
    }

    [Fact]
    public void PreviewUsesPinnedVersionAndReportsDamagedBytesWithoutTakingReplacement()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var act = test.NewAct(session, 2);
        var old = test.Import(session, "Протокол.txt", "первоначальные байты");
        var protocol = new SupportingDocument
        {
            ObjectId = act.ObjectId, Kind = SupportingDocumentKind.TestReport, Title = "Протокол",
            FilePath = old.RelativePath, FileHash = old.Hash,
        };
        session.Catalog.AddSupportingDocument(protocol);
        act.SupportingDocumentIds.Add(protocol.Id);
        session.Save(BatchTestObject.NoLibraryChanges, new([act], [], session.Catalog));
        var input = session.Generation.UpdateActVersions(act.Id);

        var replacement = test.Import(session, "Протокол.txt", "другая редакция");
        protocol.FilePath = replacement.RelativePath;
        protocol.FileHash = replacement.Hash;
        session.Save(BatchTestObject.NoLibraryChanges, new([], [], session.Catalog));

        // Foundation D (D.8): явная проверка исторической закреплённой редакции не подменяется рабочим каталогом и видит повреждение байтов.
        var historicalCheck = session.Generation.CheckHistoricalRevision(act.Id, input);
        var attachment = Assert.Single(historicalCheck.Attachments);
        Assert.NotNull(attachment.VersionId);
        Assert.Equal(old.Hash, attachment.Hash);

        File.WriteAllText(attachment.SourcePath, "повреждённые байты");
        var checkedAgain = session.Generation.CheckHistoricalRevision(act.Id, input);
        Assert.Contains(checkedAgain.Issues, i => i.Code == "attachment.unavailable" && i.Message.Contains("SHA-256"));
        Assert.False(Assert.Single(checkedAgain.Attachments).Exists);
    }
}

internal sealed class BatchTestObject : IDisposable
{
    public static LibraryChanges NoLibraryChanges { get; } = new([], [], [], [], [], [], []);
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "docset-batch-" + Guid.NewGuid().ToString("N"));
    public FileSystemObjectWorkspace Workspace { get; }
    public ObjectLocation Location { get; }
    public string Output => Path.Combine(Root, "Результаты");

    public BatchTestObject()
    {
        Workspace = new(Path.Combine(Root, "workspace"));
        Location = ObjectSetup.Create(Workspace, "Синтетический объект", "", GoldenCaseFiles.Locate().TemplatesDirectory);
    }

    public ObjectSession Open() => ObjectSession.Open(Workspace, Location, new AosrDocumentRenderer(), new RegistryRenderer());

    public Act NewAct(ObjectSession session, int number) => new()
    {
        ObjectId = session.Catalog.Site.Id, NumberBase = number, WorkName = "Проверочная работа",
        StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2),
    };

    public StoredFile Import(ObjectSession session, string name, string content)
    {
        string path = Path.Combine(Root, name);
        File.WriteAllText(path, content);
        return session.Files.Import(path, Location.Folder);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Root, recursive: true);
    }
}
