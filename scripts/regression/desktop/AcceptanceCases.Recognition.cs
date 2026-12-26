using System.IO;
using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.Objects;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;
using DocSet.Desktop.Recognition;
using DocSet.Infrastructure.Recognition;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases
{
    public void RecognitionCrashRecovery()
    {
        var location = Seed("Recognition queue");
        string pdf = Pdf("queue-fixture.pdf", "Synthetic recognition document F");
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var job = new RecognitionJob(Guid.NewGuid(), pdf, new(), RecognitionJobState.Running,
            Sha256: Hash(pdf), ContractVersion: 1, CreatedAt: DateTimeOffset.UtcNow, Attempts: 1, ObjectId: location.ObjectId);
        store.Save(job);
        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        var files = Window(process, "Документы объекта");
        Invoke(files, "Распознать документы…", byName: true);
        var queue = Window(process, "Распознать документы");
        Until("orphaned running job detected", () => store.ReadJob(job.Id).State == RecognitionJobState.Interrupted);
        Invoke(queue, "Запустить / повторить", byName: true);
        Until("real synthetic PDF ready for review", () => store.ReadJob(job.Id).State == RecognitionJobState.Ready, 45);
        var completed = store.ReadJob(job.Id);
        Require(completed.Attempts == 2 && completed.Result?.Source.Sha256 == Hash(pdf), "Recovered OCR changed source or repeated unexpectedly.");
        Find(queue, "Запустить / повторить", byName: true, enabled: true, pattern: InvokePattern.Pattern);
        int queueHandle = queue.Current.NativeWindowHandle;
        ((WindowPattern)queue.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Until("recognition dialog closed", () => !WindowVisible(queueHandle));
        int filesHandle = files.Current.NativeWindowHandle;
        ((WindowPattern)files.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Until("files dialog closed", () => !WindowVisible(filesHandle));
        Close(process, main);
    }

    public void RecognitionBackgroundWork()
    {
        var location = Seed("Recognition scan in background");
        string source = ScannedPdf();
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var job = new RecognitionJob(Guid.NewGuid(), source, new(), RecognitionJobState.Pending, Sha256: Hash(source),
            ContractVersion: 1, ObjectId: location.ObjectId);
        store.Save(job);
        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        var files = Window(process, "Документы объекта");
        Invoke(files, "Распознать документы…", byName: true);
        var queue = Window(process, "Распознать документы");
        Until("scan listed", () => Text(queue).Contains("scan.pdf"));
        using (var engine = new Mutex(false, @"Local\DocSet.Tesseract"))
        {
            Require(engine.WaitOne(TimeSpan.FromSeconds(15)), "OCR slot in the isolated guest is already held.");
            try
            {
                Invoke(queue, "Запустить / повторить", byName: true);
                Until("the separate WPF process queued OCR", () => store.ReadJob(job.Id).State == RecognitionJobState.Running);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Find(queue, "Отменить обработку", byName: true, enabled: true, pattern: InvokePattern.Pattern);
                driver.Trace($"UIA Find while OCR waits for a slot: {timer.Elapsed.TotalMilliseconds:F1} ms");
                Require(store.ReadJob(job.Id).Result is null, "Another process exceeded the session OCR slot.");
            }
            finally { engine.ReleaseMutex(); }
        }
        Until("scan is ready", () => store.ReadJob(job.Id).State == RecognitionJobState.Ready, 45);
        Require(store.ReadJob(job.Id).Result?.Pages.Single().Provider == RecognitionProvider.LocalOcr,
            "The PDF did not pass through the real OCR engine.");
        Find(queue, "Запустить / повторить", byName: true, enabled: true, pattern: InvokePattern.Pattern);
        CloseDialog(queue);
        CloseDialog(files);
        Close(process, main);

        string ScannedPdf()
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var canvas = visual.RenderOpen())
            {
                canvas.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, 850, 1200));
                var text = new System.Windows.Media.FormattedText("Synthetic scanned passport",
                    System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Arial"), 38, System.Windows.Media.Brushes.Black, 1);
                canvas.DrawText(text, new System.Windows.Point(50, 90));
            }
            var raster = new System.Windows.Media.Imaging.RenderTargetBitmap(850, 1200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            raster.Render(visual);
            var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 92 };
            jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(raster));
            using var image = new MemoryStream();
            jpeg.Save(image);
            using var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            builder.AddPage(595, 842).AddJpeg(image.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(0, 0, 595, 842));
            string path = Path.Combine(root, "scan.pdf");
            File.WriteAllBytes(path, builder.Build());
            return path;
        }
    }

    public void RecognitionQueueOwnership()
    {
        var location = Seed("Recognition owner");
        string source = Pdf("owned.pdf", "Recognition held by a separate process");
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var job = new RecognitionJob(Guid.NewGuid(), source, new(), RecognitionJobState.Running, Sha256: Hash(source),
            ContractVersion: 1, ObjectId: location.ObjectId, Attempts: 1);
        store.Save(job);
        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        var files = Window(process, "Документы объекта");
        using (store.TryOwnJob(job.Id) ?? throw new InvalidOperationException("Could not hold the fixture lease."))
        {
            Invoke(files, "Распознать документы…", byName: true);
            var heldQueue = Window(process, "Распознать документы");
            Until("live owner shown", () => Text(heldQueue).Contains("Выполняется"));
            Invoke(heldQueue, "Запустить / повторить", byName: true);
            Require(store.ReadJob(job.Id) == job, "A second process modified live work.");
            CloseDialog(heldQueue);
        }
        Invoke(files, "Распознать документы…", byName: true);
        var releasedQueue = Window(process, "Распознать документы");
        Until("released lease detected", () => store.ReadJob(job.Id).State == RecognitionJobState.Interrupted);
        Invoke(releasedQueue, "Запустить / повторить", byName: true);
        Until("a single resumed attempt finished", () => store.ReadJob(job.Id) is { State: RecognitionJobState.Ready, Attempts: 2 }, 45);
        Find(releasedQueue, "Запустить / повторить", byName: true, enabled: true, pattern: InvokePattern.Pattern);
        CloseDialog(releasedQueue);
        CloseDialog(files);
        Close(process, main);
    }

    public void RecognitionStaleResult()
    {
        var location = Seed("Recognition source replaced");
        string source = Pdf("stale.pdf", "Original synthetic revision");
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var job = new RecognitionJob(Guid.NewGuid(), source, new(), RecognitionJobState.Pending, Sha256: Hash(source),
            ContractVersion: 1, ObjectId: location.ObjectId);
        store.Save(job);
        File.Copy(Pdf("new.pdf", "Different synthetic revision"), source, overwrite: true);
        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        var files = Window(process, "Документы объекта");
        Invoke(files, "Распознать документы…", byName: true);
        var queue = Window(process, "Распознать документы");
        Until("fixture source listed", () => Text(queue).Contains("stale.pdf"));
        Invoke(queue, "Запустить / повторить", byName: true);
        Until("changed source blocked", () => store.ReadJob(job.Id) is { State: RecognitionJobState.Stale, Attempts: 0, Result: null });
        Find(queue, "Запустить / повторить", byName: true, enabled: true, pattern: InvokePattern.Pattern);
        CloseDialog(queue);
        CloseDialog(files);
        Close(process, main);
    }

    public void RecognitionManualResultRecovery(bool verifyMultipleAttempts = false)
    {
        var location = Seed("Manual OCR recovery");
        string source = Pdf("manual-fixture.pdf", "Synthetic passport containing original fields");
        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        var files = Window(process, "Документы объекта");
        Invoke(files, "Распознать документы…", byName: true);
        var queue = Window(process, "Распознать документы");
        var manual = OpenManual(process, queue, source);
        Invoke(manual, "CloudRecognitionRunButton");
        AutomationElement review;
        try { review = Window(process, "Проверка распознанного документа"); }
        catch (TimeoutException error)
        {
            var state = Locate(manual, "CloudRecognitionStatusText")?.Current.Name switch
            {
                "Выполняется локальный OCR…" => "running",
                "Результат готов к проверке." => "ready",
                "Оригинал или карточка изменились. Выберите актуальный документ." => "source changed",
                null or "" => "no status",
                _ => "other status"
            };
            throw new TimeoutException($"Manual recognition did not open review ({state}).", error);
        }
        string recognitionDir = Path.Combine(location.Folder, ".docset", "recognition");
        var store = new JsonRecognitionStore(recognitionDir);
        var manualSources = new ManualRecognitionSourceStore(recognitionDir);
        string working = manualSources.PrepareAsync(source, location.ObjectId!.Value, null,
            MaterialPdfPreparerFactory.CreateDefault(), default).GetAwaiter().GetResult().WorkingPdfPath;
        var result = store.ReadManualResultAsync(location.ObjectId.Value, null, working, default).GetAwaiter().GetResult();
        Require(result?.Source.Sha256 == Hash(source), "Result was not durable before review.");
        CloseDialog(review);
        CloseDialog(manual);
        CloseDialog(queue);
        CloseDialog(files);
        Close(process, main);

        if (verifyMultipleAttempts)
        {
            Require(result is not null, "The synthetic local result is missing.");
            var id = Guid.NewGuid();
            var cloud = result! with
            {
                Id = id,
                Options = new(RecognitionMode.CloudOnConfirmation),
                Cloud = new(id, DateTimeOffset.UtcNow, CloudProviderKind.OpenRouter, "fixture/saved",
                    CloudRecognitionMode.DirectVision, "fixture", 1, null, null)
            };
            store.SaveManualResult(location.ObjectId.Value, null, cloud);
            var results = store.ReadManualHistoryAsync(location.ObjectId.Value, null, working, default).GetAwaiter().GetResult();
            Require(results.Count == 2, "Two attempts must survive reopening the same original.");
            result = cloud;
        }

        (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Документы объекта", byName: true);
        files = Window(process, "Документы объекта");
        Invoke(files, "Распознать документы…", byName: true);
        queue = Window(process, "Распознать документы");
        manual = OpenManual(process, queue, source);
        Find(manual, "CloudRecognitionReviewButton", enabled: true, pattern: InvokePattern.Pattern);
        Invoke(manual, "CloudRecognitionReviewButton");
        review = Window(process, "Проверка распознанного документа");
        Require(store.ReadManualResultAsync(location.ObjectId.Value, null, working, default).GetAwaiter().GetResult()?.Id == result?.Id,
            "The manual dialog replaced a saved result during recovery.");
        CloseDialog(review);
        CloseDialog(manual);
        CloseDialog(queue);
        CloseDialog(files);
        Close(process, main);

        static AutomationElement OpenManual(System.Diagnostics.Process process, AutomationElement queue, string path)
        {
            Invoke(queue, "RecognitionCloudSingleButton");
            var picker = Window(process, "Выберите документ материала", native: true);
            var fileName = Wait("file name field", () => picker.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)).Cast<AutomationElement>()
                .FirstOrDefault(element => element.Current.AutomationId == "1148" || element.Current.Name.Contains("Имя файла")));
            int pickerHandle = picker.Current.NativeWindowHandle;
            SubmitFileDialogValue(picker, fileName, path);
            Until("manual source picker closed", () => !WindowVisible(pickerHandle));
            return Wait("single recognition dialog", () => DesktopDriver.Windows(process)
                .FirstOrDefault(candidate => candidate.Current.Name == "Распознать документ"));
        }
    }

    private static void CloseDialog(AutomationElement dialog)
    {
        int handle = dialog.Current.NativeWindowHandle;
        ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
        Until("recognition dialog closed", () => !WindowVisible(handle));
    }

    public void RecognitionBatchResume(bool exerciseEditing = false, bool lateCompletion = false)
    {
        var location = Seed("Recognition batch");
        string pdf = Pdf("batch-fixture.pdf", "Product passport"),
            second = Pdf("batch-finished.pdf", "Declaration of conformity");
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        MaterialRecognitionTarget firstTarget;
        MaterialRecognitionTarget completedTarget;
        string original;
        using (var session = Read(_workspace, location))
        {
            var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
            var material = data.AddObjectMaterialsFromText("Batch test material").Single();
            firstTarget = Attachment(pdf, out original);
            completedTarget = Attachment(second, out _);
            store.SaveBatch(new(Guid.NewGuid(), session.Catalog.Site.Id, session.Library.StoreId, DateTimeOffset.UtcNow,
                [firstTarget, completedTarget]));
            session.Save(NoLibraryChanges, new([], [], session.Catalog));
            store.SaveCheckpoint(new(completedTarget.JobId, MaterialRecognitionProgress.Finished, Attempts: 1));
            if (lateCompletion)
            {
                var responseId = Guid.NewGuid();
                store.RecordAutomatic(new(responseId, firstTarget.DocumentId, firstTarget.MaterialId,
                    firstTarget.VersionId, firstTarget.Sha256, DateTimeOffset.UtcNow, AutomaticRecognitionStatus.Partial,
                    "Synthetic late result", [new(Requisite.PageCount, "1", ValueState.Found, Verification.FormatValid)],
                    [1], JobId: firstTarget.JobId));
                store.SaveCheckpoint(new(firstTarget.JobId, MaterialRecognitionProgress.Cancelled, responseId, 1));
            }
            else store.SaveCheckpoint(new(firstTarget.JobId, MaterialRecognitionProgress.Pending));

            MaterialRecognitionTarget Attachment(string source, out string managedPath)
            {
                var attachment = data.AttachRecognizableDocument(MaterialDocumentScope.Object, material.Id, source,
                    session.Files.Import(source, location.Folder));
                managedPath = attachment.Path;
                return new(Guid.NewGuid(), material.Id, attachment.Document.Id, attachment.Version!.Value,
                    Hash(source), AttachedMaterialDocument.Fingerprint(attachment.Document));
            }
        }

        var (process, main) = Start();
        Open(main, location.Name);
        Invoke(main, "Materials");
        Invoke(main, "MaterialAttachmentResumeButton");
        if (lateCompletion)
        {
            Until("cancelled result shown for manual review", () => Text(main).Contains("Требуют проверки: 1"));
            Require(store.ReadCheckpoint(firstTarget.JobId).Progress == MaterialRecognitionProgress.Cancelled &&
                store.ReadAutomatic(firstTarget.DocumentId).Single().Applied == false,
                "The saved late answer was applied or repeated.");
            Close(process, main);
            using var reopened = Read(_workspace, location);
            Require(reopened.Catalog.ObjectMaterials.Single().Documents
                .Single(doc => doc.Id == firstTarget.DocumentId).SheetCount is null, "A cancelled result reached SQLite.");
            return;
        }
        Until("batch recovered using saved originals", () =>
        {
            try { return store.ReadCheckpoint(firstTarget.JobId).Progress == MaterialRecognitionProgress.Finished; }
            catch (IOException) { return false; }
        }, 45);
        Require(store.ReadCheckpoint(firstTarget.JobId).Attempts == 1 && store.ReadCheckpoint(completedTarget.JobId).Attempts == 1,
            "The pending target was not resumed exactly once or a finished target was repeated.");
        Require(Hash(original) == Hash(pdf), "Recovery modified the saved original.");
        Require(store.ReadAutomatic(firstTarget.DocumentId).Single().Cloud is null, "A restored job tried a cloud request.");
        if (exerciseEditing)
        {
            var anchor = Find(main, "MaterialAttachmentResumeButton", enabled: true);
            var completed = store.ReadCheckpoint(firstTarget.JobId);
            Require(completed.AppliedFingerprint is not null, "A database commit receipt is missing.");
            Keys(main, anchor, Key.LeftCtrl, Key.Z);
            WaitForDraft(location, draft => draft.Content.Catalog.ObjectMaterials.Single().Documents
                .Single(doc => doc.Id == firstTarget.DocumentId).SheetCount is null);
            Keys(main, anchor, Key.LeftCtrl, Key.Y);
            var saveTiming = System.Diagnostics.Stopwatch.StartNew();
            Save(main, location);
            driver.Trace($"Standard save through SQLite revision: {saveTiming.Elapsed.TotalMilliseconds:F1} ms");
            var afterRedo = store.ReadCheckpoint(firstTarget.JobId);
            Require((afterRedo with { ApplicationFields = null }) == (completed with { ApplicationFields = null }) &&
                (afterRedo.ApplicationFields ?? []).SequenceEqual(completed.ApplicationFields ?? []),
                "Undo or Redo changed execution history.");
        }
        Close(process, main);
        if (exerciseEditing)
        {
            using var reopened = Read(_workspace, location);
            Require(reopened.Catalog.ObjectMaterials.Single().Documents.Single(doc => doc.Id == firstTarget.DocumentId).SheetCount == 1,
                "Redo did not restore and persist the recognized value.");
        }
    }
}
