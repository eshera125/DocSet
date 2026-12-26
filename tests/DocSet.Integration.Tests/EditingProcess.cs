using System.Text;
using DocSet.Application.Commands;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Workspace;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

internal static class EditingProcess
{
    // The same build runs under VSTest and as a second process using the production opening path.
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--crash-recognition-save", var root, var folderPath, var crashPoint])
            return RecognitionSaveCrashTests.RunWorker(root, folderPath, crashPoint);
        if (args is ["--hold-recognition-snapshots", var snapshotQueue])
        {
            using var gate = RecognitionStorageLock.Acquire(Path.Combine(snapshotQueue, "job-snapshots.lock"));
            Console.WriteLine("HELD");
            Console.ReadLine();
            return 0;
        }
        if (args is ["--hold-recognition-job", var queue, var job])
        {
            var store = new JsonRecognitionStore(queue);
            var id = Guid.Parse(job);
            using var lease = store.TryOwnJob(id);
            if (lease is null) { Console.WriteLine("BUSY"); return 0; }
            store.Save(store.ReadJob(id) with { State = RecognitionJobState.Running });
            Console.WriteLine("RUNNING");
            Console.ReadLine();
            return 0;
        }

        if (args is ["--hold-confirmed-cloud-response", var budgetPath, var cloudProfileId])
        {
            var profile = new CloudProfile(Guid.Parse(cloudProfileId), "Fixture", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "fixture/model");
            using var transport = FoundationFTests.CreateCountingTransport(budgetPath, new CloudBudgetLedger(budgetPath));
            new OpenRouterVisionProvider(transport).ExtractAsync(profile, FoundationFTests.CrashFixtureRequest(), default)
                .GetAwaiter().GetResult();
            Console.WriteLine("RESPONSE");
            Console.ReadLine();
            return 0;
        }

        if (args is ["--hold-cloud-reserve", var userStore, var profileId, var phase])
        {
            var profile = new CloudProfile(Guid.Parse(profileId), "Fixture", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "fixture/model");
            var ledger = new CloudBudgetLedger(userStore);
            try
            {
                using var reservation = ledger.Reserve(profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048));
                if (phase == "send") reservation.MarkSending();
                Console.WriteLine("HELD");
                Console.ReadLine();
                return 0;
            }
            catch (CloudRequestException error) { Console.WriteLine(error.Failure); return 0; }
        }
        if (args is ["--editing-process", var workspace, var folder])
        {
            try
            {
                using var session = ObjectSession.Open(new FileSystemObjectWorkspace(workspace),
                    new ObjectLocation("Process test", folder), new AosrDocumentRenderer());
                Console.WriteLine("OPEN");
                Console.ReadLine();
                return 0;
            }
            catch (Exception error)
            {
                Console.WriteLine("FAILED " + error.Message);
                return 1;
            }
        }

        if (args is ["--compete-save-number", var wsRoot, var objFolder, var numberText])
        {
            try
            {
                int number = int.Parse(numberText, System.Globalization.CultureInfo.InvariantCulture);
                var ws = new FileSystemObjectWorkspace(wsRoot);
                var loc = ws.TryLocate(objFolder) ?? new ObjectLocation(Path.GetFileName(objFolder), objFolder);
                using var session = ObjectSession.Open(ws, loc, new AosrDocumentRenderer(), new RegistryRenderer());
                var act = SeedReadyActInProcess(session, number);
                Console.WriteLine("READY");
                Console.ReadLine();
                var result = session.Commands.SaveWorkingSet(
                    LibraryChanges.Upsert(LibrarySnapshot.Empty),
                    session.Catalog,
                    [act],
                    [act],
                    []);
                Console.WriteLine($"RESULT:{result.Status}:{result.Errors.FirstOrDefault()?.Code ?? "none"}");
                return result.IsSuccess ? 0 : 10;
            }
            catch (Exception error)
            {
                Console.WriteLine("FAILED " + error.Message);
                return 1;
            }
        }

        if (args is ["--compete-release-act", var relWsRoot, var relObjFolder, var actIdText])
        {
            try
            {
                Guid actId = Guid.Parse(actIdText);
                var ws = new FileSystemObjectWorkspace(relWsRoot);
                var loc = ws.TryLocate(relObjFolder) ?? new ObjectLocation(Path.GetFileName(relObjFolder), relObjFolder);
                using var session = ObjectSession.Open(ws, loc, new AosrDocumentRenderer(), new RegistryRenderer());
                Console.WriteLine("READY");
                Console.ReadLine();
                var result = session.Commands.ReleaseFinal(actId);
                Console.WriteLine($"RESULT:{result.Status}:{result.Errors.FirstOrDefault()?.Code ?? "none"}");
                return result.IsSuccess ? 0 : 10;
            }
            catch (Exception error)
            {
                Console.WriteLine("FAILED " + error.Message);
                return 1;
            }
        }

        return 2;
    }

    private static Act SeedReadyActInProcess(ObjectSession session, int number)
    {
        var site = session.Catalog.Site;
        var org = new Organization { Name = "ООО «Процесс»", Requisites = "ИНН 7700000099", IsObjectOnly = true };
        session.Catalog.AddOrganization(org);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var person = new Person { FullName = "Процессов П. П.", IsObjectOnly = true };
        session.Catalog.AddPerson(person);
        var assignment = new PersonAssignment
        {
            PersonId = person.Id,
            OrganizationId = org.Id,
            ObjectId = site.Id,
            Position = "Инженер",
            AuthorityDocument = "Приказ № 1",
            ValidFrom = new DateOnly(2026, 1, 1),
            ValidTo = new DateOnly(2026, 12, 31),
        };
        session.Catalog.AddAssignment(assignment);
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-ПР", Section = "КЖ" };
        session.Catalog.AddDesignDocument(design);
        var act = new Act
        {
            ObjectId = site.Id,
            NumberBase = number,
            WorkName = "Межпроцессная проверка",
            StartDate = new DateOnly(2026, 10, 1),
            EndDate = new DateOnly(2026, 10, 2),
            ActDate = new DateOnly(2026, 10, 3),
            Copies = "3",
        };
        act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id, true, true);
        return act;
    }
}
