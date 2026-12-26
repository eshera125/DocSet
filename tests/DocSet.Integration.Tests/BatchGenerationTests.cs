using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Domain.Library;

namespace DocSet.Integration.Tests;

public sealed class BatchGenerationTests
{
    [Fact]
    public void PublishesTwoActsWithTheSameNumberAndDistinctAttachmentsWithoutOverwriting()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var first = test.NewAct(session, 6);
        var second = test.NewAct(session, 6);
        session.Catalog.Site.Settings = session.Catalog.Site.Settings with { RegistryThreshold = 1 };
        foreach (var bytes in new[] { "байты первой схемы", "байты второй схемы" })
        {
            var stored = test.Import(session, "Схема.txt", bytes);
            var document = new SupportingDocument
            {
                ObjectId = first.ObjectId, Title = "Одинаковое название", Number = "1",
                FilePath = stored.RelativePath, FileHash = stored.Hash,
            };
            session.Catalog.AddSupportingDocument(document);
            second.SupportingDocumentIds.Add(document.Id);
        }
        // Имитация ранее существовавших в базе черновиков с одинаковым номером: пакет в режиме DraftsAllowed не затирает папки.
        session.Repository.SaveChanges(new([first, second], [], session.Catalog));
        var service = new BatchGenerationService(session.Generation, session.Files, test.Location);

        var release = service.Generate(session.Generation.PlanBatch([second.Id, first.Id]), new(), test.Output, BatchReleaseMode.DraftsAllowed);
        Assert.Equal(BatchStatus.WithDrafts, release.Status);
        Assert.Equal(new[] { second.Id, first.Id }, release.Acts.Select(a => a.ActId));
        Assert.StartsWith("001", release.Acts[0].Folder);
        Assert.StartsWith("002", release.Acts[1].Folder);
        var manifest = ReadKit(release, release.Acts[0]);
        Assert.Equal(release.GenerationId, manifest.BatchGenerationId);
        Assert.Equal(release.Acts[0].InputVersionId, manifest.InputVersionId);
        Assert.Single(manifest.Files, f => f.EndsWith(".xlsx"));
        Assert.Single(manifest.Files, f => f.EndsWith(".docx"));
        Assert.Equal(2, manifest.Attachments.Count);
        Assert.Equal(2, manifest.Attachments.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(2, manifest.Attachments.Select(a => a.Hash).Distinct().Count());
        Assert.All(manifest.Outputs, output =>
            Assert.Equal(output.Hash, session.Files.Hash(Path.Combine(release.Folder!, release.Acts[0].Folder!, output.Name))));
        var manifestPath = Path.Combine(release.Folder!, BatchGenerationService.ResultManifest);
        string previous = session.Files.Hash(manifestPath);

        var repeat = service.Generate(session.Generation.PlanBatch([second.Id, first.Id]), new(Docx: true, Xlsx: false, CopyAttachments: false), test.Output, BatchReleaseMode.DraftsAllowed);
        Assert.NotEqual(release.GenerationId, repeat.GenerationId);
        Assert.NotEqual(release.Folder, repeat.Folder);
        Assert.Equal(release.Acts[0].InputVersionId, repeat.Acts[0].InputVersionId);
        Assert.Equal(previous, session.Files.Hash(manifestPath));
        Assert.EndsWith(".docx", Assert.Single(ReadKit(repeat, repeat.Acts[0]).Files));
    }

    [Fact]
    public void RejectsWholeBatchBeforeWritingAndCanResumeWithANewReleaseAfterCancellation()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var first = test.NewAct(session, 1);
        var second = test.NewAct(session, 2);
        // Имитация ранее существовавших в базе черновиков с одинаковым номером: пакет в режиме DraftsAllowed не затирает папки.
        session.Repository.SaveChanges(new([first, second], [], session.Catalog));
        var service = new BatchGenerationService(session.Generation, session.Files, test.Location);
        var plan = session.Generation.PlanBatch([first.Id, second.Id]);

        Assert.Equal(BatchStatus.Rejected, service.Generate(plan, new(), test.Output, BatchReleaseMode.RequireAllReady).Status);
        Assert.False(Directory.Exists(test.Output));
        using var abort = new CancellationTokenSource();
        var cancelled = service.Generate(plan, new(), test.Output, BatchReleaseMode.DraftsAllowed,
            new InlineProgress(progress => { if (progress.Completed == 1) abort.Cancel(); }), abort.Token);
        Assert.Equal(BatchStatus.Cancelled, cancelled.Status);
        Assert.Equal(BatchActStatus.Draft, cancelled.Acts[0].Status);
        Assert.Equal(BatchActStatus.Cancelled, cancelled.Acts[1].Status);
        string previousAct = Path.Combine(cancelled.Folder!, cancelled.Acts[0].Folder!, AosrGenerationService.ManifestName);
        string hash = session.Files.Hash(previousAct);

        var retry = service.Generate(session.Generation.PlanBatch([first.Id, second.Id]), new(), test.Output, BatchReleaseMode.DraftsAllowed);
        Assert.Equal(BatchStatus.WithDrafts, retry.Status);
        Assert.NotEqual(cancelled.GenerationId, retry.GenerationId);
        Assert.Equal(hash, session.Files.Hash(previousAct));
        Assert.Empty(Directory.GetDirectories(retry.Folder!, ".incomplete-*"));
    }

    internal static KitManifest ReadKit(BatchResult release, BatchActResult act) => JsonSerializer.Deserialize<KitManifest>(
        File.ReadAllText(Path.Combine(release.Folder!, act.Folder!, AosrGenerationService.ManifestName)))!;

    private sealed class InlineProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }
}
