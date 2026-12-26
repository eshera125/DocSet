using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class BatchHistoryTests
{
    [Fact]
    public void ReopensInterruptedReleaseAndRetainsCompletedActWhenPublishingAgain()
    {
        using var test = new BatchTestObject();
        Guid[] ids;
        using (var session = test.Open())
        {
            var first = test.NewAct(session, 11);
            var second = test.NewAct(session, 12);
            ids = [first.Id, second.Id];
            session.Save(BatchTestObject.NoLibraryChanges, new([first, second], [], session.Catalog));
            var batch = new BatchGenerationService(session.Generation, session.Files, test.Location);
            Assert.Throws<SimulatedInterruption>(() => batch.Generate(session.Generation.PlanBatch(ids), new(), test.Output,
                BatchReleaseMode.DraftsAllowed, new InterruptAfterFirstAct()));
        }

        using var reopened = test.Open();
        var service = new BatchGenerationService(reopened.Generation, reopened.Files, test.Location);
        var interrupted = Assert.Single(service.History());
        Assert.Equal(BatchStatus.Interrupted, interrupted.Status);
        Assert.Equal(BatchActStatus.Draft, interrupted.Acts[0].Status);
        Assert.Equal("history.interrupted", Assert.Single(interrupted.Acts[1].Issues).Code);
        Assert.False(File.Exists(Path.Combine(interrupted.Folder!, BatchGenerationService.ResultManifest)));
        Assert.Equal("history.verified", Assert.Single(service.Verify(interrupted.GenerationId)).Code);
        var prior = BatchGenerationTests.ReadKit(interrupted, interrupted.Acts[0]);
        Assert.All(prior.InputHashes, item => Assert.Equal(64, item.Sha256?.Length));

        var retry = service.Generate(reopened.Generation.PlanBatch(ids), new(), test.Output, BatchReleaseMode.DraftsAllowed);
        Assert.Equal(BatchStatus.WithDrafts, retry.Status);
        Assert.Equal(prior.InputVersionId, retry.Acts[0].InputVersionId);
        Assert.Equal(2, service.History().Count);
        Assert.Equal("history.verified", Assert.Single(service.Verify(interrupted.GenerationId)).Code);
        Assert.Equal("history.verified", Assert.Single(service.Verify(retry.GenerationId)).Code);

        string alteredFile = Path.Combine(retry.Folder!, retry.Acts[0].Folder!, BatchGenerationTests.ReadKit(retry, retry.Acts[0]).Outputs[0].Name);
        File.AppendAllText(alteredFile, "контроль повреждения");
        Assert.Contains(service.Verify(retry.GenerationId), i => i.Code == "history.hash" && i.Message.Contains(Path.GetFileName(alteredFile)));
        Assert.Equal("history.verified", Assert.Single(service.Verify(interrupted.GenerationId)).Code);
    }

    [Fact]
    public void ReadyOnlyPublishesReadyActAndSkipsActWithMissingAttachment()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var ready = test.NewAct(session, 11);
        var org = new Organization { Name = "Проверочная организация", IsObjectOnly = true };
        var person = new Person { FullName = "Испытатель Т. Т.", IsObjectOnly = true };
        var assignment = new PersonAssignment { ObjectId = ready.ObjectId, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер" };
        session.Catalog.AddOrganization(org);
        session.Catalog.AddPerson(person);
        session.Catalog.AddAssignment(assignment);
        session.Catalog.Site.CustomerId = session.Catalog.Site.GeneralContractorId = org.Id;
        foreach (var role in new[] { SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor })
            ready.Signatories.Add(role, assignment.Id);
        var design = new DesignDocument { ObjectId = ready.ObjectId, Code = "ТЕСТ-РД" };
        session.Catalog.AddDesignDocument(design);
        ready.AddDesign(design.Id);
        var notReady = ready.Duplicate();
        notReady.NumberBase = 12;
        var schemes = new SchemeLibrary(session.Catalog, () => [ready, notReady]);
        var other = schemes.AddDocument(SupportingDocumentKind.Other).Document;
        other.Title = "Лист согласования";
        notReady.SupportingDocumentIds.Add(other.Id);
        Assert.Contains(other.Title, Assert.Single(AosrProjection.Build(notReady, session.Catalog).Attachments));
        Assert.Empty(AosrRegistries.SupportingRows(notReady, session.Catalog));
        session.Save(BatchTestObject.NoLibraryChanges, new([ready, notReady], [], session.Catalog));

        var service = new BatchGenerationService(session.Generation, session.Files, test.Location);
        var plan = session.Generation.PlanBatch([notReady.Id, ready.Id]);
        Assert.Equal(KitSection.Other, Assert.Single(plan.Acts[0].Preflight!.Attachments).Section);
        Assert.True(plan.Acts[1].IsReady, string.Join(Environment.NewLine, plan.Acts[1].Issues.Select(i => i.Message)));
        var result = service.Generate(plan, new(), test.Output);
        Assert.Equal(BatchStatus.Partial, result.Status);
        Assert.Equal(new[] { BatchActStatus.Skipped, BatchActStatus.Published }, result.Acts.Select(a => a.Status));
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(notReady.Id));
        Assert.Equal("history.verified", Assert.Single(service.Verify(result.GenerationId)).Code);
    }

    [Fact]
    public void ReleasesPinnedSharedFilesAfterMovingObjectWithoutLibrary()
    {
        using var test = new BatchTestObject();
        Guid actId;
        Guid inputId;
        string expectedHash;
        using (var session = test.Open())
        {
            var data = new ObjectData(session.Catalog, () => [], session.Files, test.Location.Folder, session.Library.Folder);
            var card = data.CreateCard("Испытательный материал");
            data.SelectCard(card);
            var document = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт", Number = "П-1" }).Item;
            string source = Path.Combine(test.Root, "Паспорт.txt");
            File.WriteAllText(source, "локальная копия общей версии");
            data.AttachFile(document, source);
            expectedHash = session.Files.Hash(source);
            var material = data.AddToObject(card);
            var act = test.NewAct(session, 21);
            act.AddMaterial(material.Id, [document.Id]);
            session.Save(data.CollectLibraryChanges(), new([act], [], session.Catalog));
            actId = act.Id;
            inputId = session.Generation.UpdateActVersions(actId);
        }
        var movedWorkspace = new FileSystemObjectWorkspace(Path.Combine(test.Root, "offline"));
        var moved = movedWorkspace.CreateObjectFolder("Перенесённый объект");
        foreach (var file in Directory.EnumerateFiles(test.Location.Folder, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(moved.Folder, Path.GetRelativePath(test.Location.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Directory.Move(test.Workspace.Root, Path.Combine(test.Root, "unavailable"));
        using var offline = ObjectSession.Open(movedWorkspace, moved, new AosrDocumentRenderer(), new RegistryRenderer());
        Assert.Empty(offline.Library.Load().Materials);
        var reproduced = offline.Generation.ReproduceHistoricalRevision(actId, inputId);
        Assert.Equal(inputId, reproduced.InputVersionId);
        var reproducedAttachment = Assert.Single(reproduced.Files, f => f.Kind == "Приложение");
        Assert.Equal(expectedHash, offline.Files.Hash(reproducedAttachment.FullPath));
        var service = new BatchGenerationService(offline.Generation, offline.Files, moved);
        var plan = offline.Generation.PlanBatch([actId]);
        Assert.Equal(inputId, Assert.Single(plan.Acts).LatestHistoricalInputId);
        var result = service.Generate(plan, new(), test.Output, BatchReleaseMode.DraftsAllowed);
        var item = Assert.Single(result.Acts);
        var kit = BatchGenerationTests.ReadKit(result, item);
        var attachment = Assert.Single(kit.Attachments);
        Assert.Equal(expectedHash, offline.Files.Hash(Path.Combine(result.Folder!, item.Folder!, attachment.Name)));
        Assert.Equal("history.verified", Assert.Single(service.Verify(result.GenerationId)).Code);
    }

    private sealed class SimulatedInterruption : Exception;

    private sealed class InterruptAfterFirstAct : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value)
        {
            if (value.Completed == 1) throw new SimulatedInterruption();
        }
    }
}
