using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Tests;

public sealed class MaterialAttachmentWorkflowTests
{
    private static readonly Guid SessionId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid ObjectId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid LibraryStoreId = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid MaterialId = Guid.Parse("40000000-0000-0000-0000-000000000004");

    private static AiAccessSnapshot ApiSnapshot(Guid? revision = null) =>
        AiAccessSnapshot.ApiEnabled(
            Guid.Parse("50000000-0000-0000-0000-000000000005"),
            "Синтетический API",
            new AiRouteDescriptor(CloudProviderKind.OpenRouter, "https://openrouter.ai/api/v1", "google/gemini-2.5-flash"),
            revision ?? Guid.NewGuid());

    private static AttachmentRequest CreateRequest(
        IReadOnlyList<string> paths,
        AttachmentReplacementTarget? replacement = null,
        int chunkSize = RecognitionLimits.MaxFiles) =>
        new(SessionId, ObjectId, LibraryStoreId, MaterialDocumentScope.Object, MaterialId, paths, replacement, ChunkSize: chunkSize);

    private static string HexSha(string seed)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
        return Convert.ToHexString(hash);
    }

    private static void AssertReportInvariants(MaterialAttachmentBatchReport report, int expectedTotal)
    {
        Assert.Equal(expectedTotal, report.TotalCount);
        Assert.Equal(expectedTotal, report.Rows.Count);
        Assert.Equal(
            expectedTotal,
            report.SavedCount + report.DraftCount + report.DuplicateCount + report.FailedCount + report.CancelledOrNotStartedCount);
        Assert.Equal(
            expectedTotal,
            report.AnalysisFullCount + report.AnalysisPartialCount + report.AnalysisNeedsReviewCount +
            report.AnalysisErrorCount + report.AnalysisCancelledCount + report.AnalysisUnknownCount + report.AnalysisNotRunCount);
        Assert.Equal(Enumerable.Range(1, expectedTotal), report.Rows.Select(r => r.SequenceNumber));
        Assert.Equal(report.Rows.Count(r => r.ApiRequestSent), report.ApiPostCount);
    }

    [Fact]
    public async Task Mixed_batch_accepts_pdf_and_images_separates_hashes_saves_before_first_post_and_keeps_N_rows()
    {
        var timeline = new List<string>();
        string sameJpgPdfSha = HexSha("pdf:converted-jpg-1");

        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "cert.pdf" => FakePreparer.OkPdf(name, HexSha("src:cert.pdf"), pages: 3),
                "Лист.01.JPG" => FakePreparer.OkImage(name, HexSha("src:jpg-1"), sameJpgPdfSha),
                "scan.jpeg" => FakePreparer.OkImage(name, HexSha("src:jpeg-2"), HexSha("pdf:jpeg-2")),
                "photo.PNG" => FakePreparer.OkImage(name, HexSha("src:png-3"), HexSha("pdf:png-3")),
                "copy_of_jpg_renamed.jpg" => FakePreparer.OkImage(name, HexSha("src:jpg-1-renamed"), sameJpgPdfSha),
                "broken.pdf" => MaterialPdfPreparationResult.Failed(name, MaterialPdfPreparationFailureKind.InvalidPdf, "Повреждённый PDF."),
                "broken.png" => MaterialPdfPreparationResult.Failed(name, MaterialPdfPreparationFailureKind.InvalidImage, "Повреждённый PNG."),
                _ => MaterialPdfPreparationResult.Failed(name, MaterialPdfPreparationFailureKind.SourceNotFound, "Файл недоступен.")
            };
        });

        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var access = new MutableAiAccess(ApiSnapshot());

        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, access);
        var request = CreateRequest(
        [
            "/input/cert.pdf",
            "/input/Лист.01.JPG",
            "/input/scan.jpeg",
            "/input/photo.PNG",
            "/input/copy_of_jpg_renamed.jpg",
            "/input/broken.pdf",
            "/input/broken.png",
            "/input/missing.jpg"
        ]);

        var report = await workflow.ExecuteAsync(request);

        AssertReportInvariants(report, expectedTotal: 8);
        Assert.Equal(4, report.SavedCount);
        Assert.Equal(1, report.DuplicateCount);
        Assert.Equal(3, report.FailedCount);
        Assert.Equal(0, report.DraftCount);
        Assert.Equal(0, report.CancelledOrNotStartedCount);
        Assert.Equal(4, report.ApiPostCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.True(report.AlwaysShowReport);

        // Разделены SourceSha256 и PdfSha256 для изображений, совпадают для исходного PDF.
        var pdfRow = report.Rows[0];
        Assert.False(pdfRow.WasConverted);
        Assert.Equal(pdfRow.SourceSha256, pdfRow.PdfSha256);
        Assert.Equal("cert.pdf", pdfRow.PdfVersionName);

        var jpgRow = report.Rows[1];
        Assert.True(jpgRow.WasConverted);
        Assert.NotEqual(jpgRow.SourceSha256, jpgRow.PdfSha256);
        Assert.Equal("Лист.01.pdf", jpgRow.PdfVersionName);
        Assert.Equal("Лист.01.JPG", jpgRow.OriginalName);

        var duplicateRow = report.Rows[4];
        Assert.Equal(MaterialImportOutcome.Duplicate, duplicateRow.ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.NotRun, duplicateRow.AnalysisOutcome);
        Assert.False(duplicateRow.ApiRequestSent);
        Assert.Equal(sameJpgPdfSha, duplicateRow.PdfSha256);

        // Все подготовленные временные PDF освобождены до завершения операции.
        Assert.Equal(5, preparer.CreatedCount);
        Assert.Equal(5, preparer.DisposedCount);

        // Все 4 годных оригинала прикреплены и сохранены ДО первого вызова анализа/POST.
        int saveIndex = timeline.FindIndex(e => e.StartsWith("save:", StringComparison.Ordinal));
        int firstAnalyzeIndex = timeline.FindIndex(e => e.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.True(saveIndex >= 4);
        Assert.True(firstAnalyzeIndex > saveIndex);
    }

    [Fact]
    public async Task Single_file_in_LocalOnly_mode_saves_and_runs_local_analysis_without_aborting_on_missing_api()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(path => FakePreparer.OkImage(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path),
            HexSha("src:single.jpg"),
            HexSha("pdf:single.jpg")));
        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var access = new MutableAiAccess(AiAccessSnapshot.LocalOnly());

        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, access);
        var report = await workflow.ExecuteAsync(CreateRequest(["/input/single.jpg"]));

        AssertReportInvariants(report, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, report.Status);
        Assert.Equal(1, report.SavedCount);
        Assert.Equal(1, report.AnalysisFullCount);
        Assert.Equal(MaterialAnalysisChannel.Local, report.Rows[0].AnalysisChannel);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Empty(report.Issues);
        Assert.True(report.AlwaysShowReport);
    }

    [Fact]
    public async Task Chunking_101_inputs_processes_two_chunks_without_losing_tail_or_numbering()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return FakePreparer.OkPdf(name, HexSha(name));
        });
        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var access = new MutableAiAccess(AiAccessSnapshot.LocalOnly());

        string[] paths = Enumerable.Range(1, 101).Select(i => $"/batch/doc_{i:000}.pdf").ToArray();
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, access);
        var report = await workflow.ExecuteAsync(CreateRequest(paths));

        AssertReportInvariants(report, expectedTotal: 101);
        Assert.Equal(2, report.ChunkCount);
        Assert.Equal(101, report.SavedCount);
        Assert.Equal(101, report.AnalysisFullCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, report.Status);
        Assert.Equal(1, report.Rows[0].ChunkIndex);
        Assert.Equal(1, report.Rows[99].ChunkIndex);
        Assert.Equal(2, report.Rows[100].ChunkIndex);
        Assert.Equal("doc_101.pdf", report.Rows[100].OriginalName);
        Assert.Equal(2, persistence.SaveCalls);
        Assert.Equal(101, preparer.DisposedCount);

        int import101Index = timeline.IndexOf("import:doc_101.pdf");
        int lastSaveIndex = timeline.FindLastIndex(e => e.StartsWith("save:", StringComparison.Ordinal));
        int firstAnalyzeIndex = timeline.FindIndex(e => e.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.True(import101Index >= 100);
        Assert.True(lastSaveIndex > import101Index);
        Assert.True(firstAnalyzeIndex > lastSaveIndex);
    }

    [Fact]
    public async Task Chunking_101_inputs_in_UseApi_imports_and_saves_all_chunks_before_first_analysis_and_post()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return FakePreparer.OkPdf(name, HexSha(name));
        });
        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var access = new MutableAiAccess(ApiSnapshot());

        string[] paths = Enumerable.Range(1, 101).Select(i => $"/batch/doc_{i:000}.pdf").ToArray();
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, access);
        var report = await workflow.ExecuteAsync(CreateRequest(paths));

        AssertReportInvariants(report, expectedTotal: 101);
        Assert.Equal(2, report.ChunkCount);
        Assert.Equal(101, report.SavedCount);
        Assert.Equal(101, report.AnalysisFullCount);
        Assert.Equal(101, report.ApiPostCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, report.Status);
        Assert.Equal(2, persistence.SaveCalls);
        Assert.Equal(101, preparer.DisposedCount);

        // Все 101 оригинал и оба сохранения чанков должны завершиться строго ДО первого анализа и POST.
        int import101Index = timeline.IndexOf("import:doc_101.pdf");
        int lastSaveIndex = timeline.FindLastIndex(e => e.StartsWith("save:", StringComparison.Ordinal));
        int firstAnalyzeIndex = timeline.FindIndex(e => e.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.True(import101Index >= 100);
        Assert.True(lastSaveIndex > import101Index);
        Assert.True(firstAnalyzeIndex > lastSaveIndex);
        Assert.DoesNotContain(timeline.Take(lastSaveIndex + 1), entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialAnalysisChannel.Api, row.AnalysisChannel);
            Assert.True(row.ApiRequestSent);
        });
    }

    [Fact]
    public async Task Unrelated_save_block_uses_verified_draft_and_defers_field_save_while_unconfirmed_sends_zero_posts()
    {
        // Сценарий A: несвязанная ошибка ввода в акте -> проверяемый черновик подтверждает 2 документа.
        var timelineA = new List<string>();
        var preparerA = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var storeA = new FakeAttachmentStore(timelineA);
        var persistenceA = new FakePersistence(
            timelineA,
            MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
            draftVerified: true);
        var analyzerA = new FakeAnalyzer(timelineA);
        var workflowA = new MaterialAttachmentWorkflow(preparerA, storeA, persistenceA, analyzerA, new MutableAiAccess(ApiSnapshot()));

        var draftReport = await workflowA.ExecuteAsync(CreateRequest(["/a/one.pdf", "/a/two.pdf"]));

        AssertReportInvariants(draftReport, expectedTotal: 2);
        Assert.Equal(2, draftReport.DraftCount);
        Assert.Equal(0, draftReport.SavedCount);
        Assert.Equal(2, draftReport.ApiPostCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, draftReport.Status);
        Assert.All(draftReport.Rows, row =>
        {
            Assert.Equal(MaterialPersistenceState.ConfirmedDraft, row.PersistenceState);
            Assert.Equal(MaterialFieldsSaveOutcome.DeferredToDraft, row.FieldsSaveOutcome);
        });

        // Сценарий B: конфликт ревизии или неподтверждённый черновик -> 0 POST и Unconfirmed.
        var timelineB = new List<string>();
        var preparerB = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var storeB = new FakeAttachmentStore(timelineB);
        var persistenceB = new FakePersistence(
            timelineB,
            MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
            draftVerified: false);
        var analyzerB = new FakeAnalyzer(timelineB);
        var workflowB = new MaterialAttachmentWorkflow(preparerB, storeB, persistenceB, analyzerB, new MutableAiAccess(ApiSnapshot()));

        var unconfirmedReport = await workflowB.ExecuteAsync(CreateRequest(["/b/one.pdf", "/b/two.pdf"]));

        AssertReportInvariants(unconfirmedReport, expectedTotal: 2);
        Assert.Equal(2, unconfirmedReport.FailedCount);
        Assert.Equal(2, unconfirmedReport.AnalysisNotRunCount);
        Assert.Equal(0, unconfirmedReport.ApiPostCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, unconfirmedReport.Status);
        Assert.All(unconfirmedReport.Rows, row =>
        {
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
            Assert.False(row.ApiRequestSent);
        });
    }

    [Fact]
    public async Task Folder_projection_warning_does_not_inflate_total_count_and_keeps_confirmed_document_analyzed()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(
            timeline,
            MaterialWorkingSetSaveStatus.Saved,
            folderWarnings: ["Копия в папке материала заблокирована внешним процессом."]);
        var analyzer = new FakeAnalyzer(timeline);
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/a/doc.pdf"]));

        AssertReportInvariants(report, expectedTotal: 1);
        Assert.Equal(1, report.SavedCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.Single(report.FolderProjectionWarnings);
        Assert.True(report.Rows[0].HasFolderProjectionWarning);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
    }

    [Fact]
    public async Task Policy_snapshot_captured_at_start_blocks_enabling_api_mid_local_batch_and_stops_on_revocation()
    {
        // 1. Партия запущена в LocalOnly; включение API во время обработки НЕ отправляет её в сеть.
        var accessLocal = new MutableAiAccess(AiAccessSnapshot.LocalOnly());
        var timeline1 = new List<string>();
        int analyzed1 = 0;
        var analyzer1 = new FakeAnalyzer(timeline1, _ =>
        {
            if (++analyzed1 == 1) accessLocal.Set(ApiSnapshot());
        });
        var workflow1 = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline1),
            new FakePersistence(timeline1, MaterialWorkingSetSaveStatus.Saved),
            analyzer1,
            accessLocal);

        var localReport = await workflow1.ExecuteAsync(CreateRequest(["/l/1.pdf", "/l/2.pdf", "/l/3.pdf"]));
        AssertReportInvariants(localReport, expectedTotal: 3);
        Assert.Equal(0, localReport.ApiPostCount);
        Assert.All(localReport.Rows, row => Assert.Equal(MaterialAnalysisChannel.Local, row.AnalysisChannel));

        // 2. Партия запущена в UseApi; смена PolicyRevision после первого документа переводит остальные на локальный анализ.
        var accessApi = new MutableAiAccess(ApiSnapshot(Guid.NewGuid()));
        var timeline2 = new List<string>();
        int analyzed2 = 0;
        var analyzer2 = new FakeAnalyzer(timeline2, _ =>
        {
            if (++analyzed2 == 1) accessApi.Set(ApiSnapshot(Guid.NewGuid()));
        });
        var workflow2 = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline2),
            new FakePersistence(timeline2, MaterialWorkingSetSaveStatus.Saved),
            analyzer2,
            accessApi);

        var revokedReport = await workflow2.ExecuteAsync(CreateRequest(["/r/1.pdf", "/r/2.pdf", "/r/3.pdf"]));
        AssertReportInvariants(revokedReport, expectedTotal: 3);
        Assert.Equal(3, revokedReport.SavedCount);
        Assert.Equal(1, revokedReport.ApiPostCount);
        Assert.True(revokedReport.ApiStoppedEarly);
        Assert.Equal(CloudFailure.ConsentRevoked, revokedReport.ApiStopReason);
        Assert.Equal(MaterialAnalysisChannel.Api, revokedReport.Rows[0].AnalysisChannel);
        Assert.Equal(MaterialAnalysisChannel.Local, revokedReport.Rows[1].AnalysisChannel);
        Assert.Equal(MaterialAnalysisChannel.Local, revokedReport.Rows[2].AnalysisChannel);
    }

    [Fact]
    public async Task Cancellation_preserves_saved_originals_and_accounts_for_untouched_tail()
    {
        using var cts = new CancellationTokenSource();
        var timeline = new List<string>();
        int preparedCount = 0;
        var preparer = new FakePreparer(path =>
        {
            preparedCount++;
            if (preparedCount == 3) cts.Cancel();
            return FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path), HexSha(path));
        });
        var store = new FakeAttachmentStore(timeline);
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(
            CreateRequest(["/c/1.pdf", "/c/2.pdf", "/c/3.pdf", "/c/4.pdf", "/c/5.pdf"]),
            cancellationToken: cts.Token);

        AssertReportInvariants(report, expectedTotal: 5);
        Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, report.Status);
        // Первые 2 прикреплены и сохранены, но анализ отменён до отправки; 3..5 не начаты / отменены.
        Assert.Equal(2, report.SavedCount);
        Assert.Equal(3, report.CancelledOrNotStartedCount);
        Assert.Equal(2, report.AnalysisCancelledCount);
        Assert.Equal(3, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
    }

    [Theory]
    [InlineData("Лист.01.JPG", "Лист.01.pdf")]
    [InlineData(@"C:\Scans\Паспорт.jpeg", "Паспорт.pdf")]
    [InlineData("/tmp/photo.jpg.pdf", "photo.pdf")]
    [InlineData("CON.png", "_CON.pdf")]
    [InlineData("doc:bad*name?.PNG", "doc_bad_name_.pdf")]
    public void Version_file_name_normalization_enforces_safe_pdf_names(string input, string expected)
    {
        Assert.Equal(expected, MaterialAttachmentSourceExtensions.NormalizePdfVersionName(input));
    }

    [Fact]
    public void PreparedMaterialPdf_enforces_hash_separation_disposal_and_replacement_single_item_rule()
    {
        int disposed = 0;
        string shaA = HexSha("img-bytes");
        string shaB = HexSha("pdf-bytes");

        // Неконвертированный PDF не может иметь расходящиеся SourceSha256 и PdfSha256.
        Assert.Throws<ArgumentException>(() => new PreparedMaterialPdf(
            "/tmp/1.pdf", "doc.pdf", "doc.pdf", shaA, shaB, 1024, 1, wasConverted: false));

        // Имя версии не может сохранять расширение изображения.
        Assert.Throws<ArgumentException>(() => new PreparedMaterialPdf(
            "/tmp/1.pdf", "scan.jpg", "scan.jpg", shaA, shaB, 1024, 1, wasConverted: true));

        var prepared = new PreparedMaterialPdf(
            "/tmp/1.pdf", "scan.pdf", "scan.jpg", shaA, shaB, 2048, 1, wasConverted: true, "py-1", () => disposed++);
        Assert.Equal("/tmp/1.pdf", prepared.PdfPath);
        prepared.Dispose();
        prepared.Dispose();
        Assert.Equal(1, disposed);
        Assert.True(prepared.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => _ = prepared.PdfPath);

        // Замена вложения допускает ровно 1 файл.
        var invalidReplacement = CreateRequest(
            ["/a/1.pdf", "/a/2.pdf"],
            new AttachmentReplacementTarget(Guid.NewGuid(), Guid.NewGuid(), "files/old.pdf", shaA));
        Assert.Throws<ArgumentException>(() => invalidReplacement.Validate());
    }

    [Fact]
    public async Task All_duplicates_batch_still_produces_full_report_with_zero_posts_and_completed_status()
    {
        var timeline = new List<string>();
        string sha1 = HexSha("existing-pdf-1");
        string sha2 = HexSha("existing-pdf-2");

        var store = new FakeAttachmentStore(timeline);
        store.SeedExisting(sha1, "Сертификат №1");
        store.SeedExisting(sha2, "Паспорт №2");

        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name == "dup1.pdf"
                ? FakePreparer.OkPdf(name, sha1)
                : FakePreparer.OkImage(name, HexSha("src-dup2"), sha2);
        });
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/d/dup1.pdf", "/d/dup2.png"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, report.Status);
        Assert.Equal(2, report.DuplicateCount);
        Assert.Equal(2, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(0, persistence.SaveCalls);
        Assert.Empty(report.Issues);
        Assert.True(report.AlwaysShowReport);
        Assert.All(report.Rows, r => Assert.Equal(MaterialRowAction.ViewDuplicate, r.AvailableAction));
    }

    [Fact]
    public async Task Invalid_target_context_or_revision_conflict_fails_safely_with_zero_posts()
    {
        var timeline = new List<string>();
        var store = new FakeAttachmentStore(timeline) { TargetValid = false };
        var preparer = new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.RevisionConflict);
        var analyzer = new FakeAnalyzer(timeline);
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/x/1.pdf", "/x/2.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, report.Status);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(2, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(0, preparer.CreatedCount);
    }

    [Fact]
    public async Task Analyzer_stop_signal_prevents_further_posts_and_keeps_remaining_rows_local()
    {
        var timeline = new List<string>();
        int calls = 0;
        var analyzer = new FakeAnalyzer(timeline, resultFactory: request =>
        {
            calls++;
            return request.AllowApiForThisItem
                ? new MaterialDocumentAnalysisResult(
                    MaterialAnalysisOutcome.Full,
                    MaterialAnalysisChannel.Api,
                    MaterialFieldsSaveOutcome.Saved,
                    ApiRequestSent: true,
                    StopRemainingApiRequests: true,
                    ApiStopReason: CloudFailure.ConsentRevoked)
                : new MaterialDocumentAnalysisResult(
                    MaterialAnalysisOutcome.Full,
                    MaterialAnalysisChannel.Local,
                    MaterialFieldsSaveOutcome.Saved);
        });
        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            analyzer,
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/s/1.pdf", "/s/2.pdf", "/s/3.pdf"]));

        AssertReportInvariants(report, expectedTotal: 3);
        Assert.Equal(3, calls);
        Assert.Equal(3, report.SavedCount);
        Assert.Equal(3, report.AnalysisFullCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.True(report.ApiStoppedEarly);
        Assert.Equal(CloudFailure.ConsentRevoked, report.ApiStopReason);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(MaterialAnalysisChannel.Api, report.Rows[0].AnalysisChannel);
        Assert.Equal(MaterialAnalysisChannel.Local, report.Rows[1].AnalysisChannel);
        Assert.Equal(MaterialAnalysisChannel.Local, report.Rows[2].AnalysisChannel);
    }

    [Fact]
    public async Task Revision_conflict_after_attach_attempts_no_draft_and_sends_zero_posts()
    {
        var timeline = new List<string>();
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.RevisionConflict);
        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/x/1.pdf", "/x/2.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, report.Status);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(1, persistence.SaveCalls);
        Assert.Equal(0, persistence.DraftCalls);
        Assert.DoesNotContain(timeline, entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.False(row.ApiRequestSent);
        });
    }

    [Fact]
    public async Task Empty_selection_produces_zero_row_completed_report_without_work()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var workflow = new MaterialAttachmentWorkflow(
            preparer,
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest([]));

        AssertReportInvariants(report, expectedTotal: 0);
        Assert.Equal(0, report.ChunkCount);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, report.Status);
        Assert.False(report.AlwaysShowReport);
        Assert.Equal(0, preparer.CreatedCount);
        Assert.Equal(0, persistence.SaveCalls);
        Assert.Empty(timeline);
    }

    [Fact]
    public async Task SaveWorkingSet_exception_is_classified_returns_full_N_row_report_and_sends_zero_posts()
    {
        var timeline = new List<string>();
        var persistence = new FakePersistence(
            timeline,
            MaterialWorkingSetSaveStatus.Saved,
            saveHandler: (_, _) => throw new IOException("disk failure at /secret/object.docset"));
        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/s/one.pdf", "/s/two.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, report.Status);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(2, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(1, persistence.SaveCalls);
        Assert.Equal(0, persistence.DraftCalls);
        Assert.DoesNotContain(timeline, entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.SaveException, row.PersistenceFailure);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
            Assert.False(row.ApiRequestSent);
            Assert.False(string.IsNullOrWhiteSpace(row.SafeReason));
            Assert.DoesNotContain("/secret/object.docset", row.SafeReason!, StringComparison.Ordinal);
            Assert.DoesNotContain("disk failure", row.SafeReason!, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task WriteVerifiedDraft_exception_is_classified_preserves_partially_saved_items_and_returns_full_N_row_report()
    {
        var timeline = new List<string>();
        var persistence = new FakePersistence(
            timeline,
            MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
            saveHandler: (_, attached) =>
            {
                // Первая карточка подтверждена как сохранённая (частичное сохранение библиотеки), вторая уходит в черновик.
                var first = attached[0];
                var partialProofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>
                {
                    [first.DocumentId] = new MaterialDocumentPersistenceProof(
                        first.DocumentId,
                        first.VersionId,
                        first.PdfSha256,
                        MaterialPersistenceState.ConfirmedSaved)
                };
                return new MaterialWorkingSetSaveResult(
                    MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
                    partialProofs,
                    SafeReason: "Ошибка ввода в несвязанном акте.");
            },
            draftHandler: (_, _) => throw new InvalidOperationException("raw internal draft failure /private/draft.json"));

        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/d/one.pdf", "/d/two.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(1, report.SavedCount);
        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.AnalysisFullCount);
        Assert.Equal(1, report.AnalysisNotRunCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.Equal(1, persistence.SaveCalls);
        Assert.Equal(1, persistence.DraftCalls);

        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, report.Rows[0].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.None, report.Rows[0].PersistenceFailure);
        Assert.True(report.Rows[0].ApiRequestSent);

        Assert.Equal(MaterialPersistenceState.Unconfirmed, report.Rows[1].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.DraftException, report.Rows[1].PersistenceFailure);
        Assert.Equal(MaterialRowAction.SaveAndApply, report.Rows[1].AvailableAction);
        Assert.False(report.Rows[1].ApiRequestSent);
        Assert.False(string.IsNullOrWhiteSpace(report.Rows[1].SafeReason));
        Assert.DoesNotContain("/private/draft.json", report.Rows[1].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("raw internal", report.Rows[1].SafeReason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Same_batch_duplicate_inherits_unconfirmed_or_draft_state_when_original_save_fails_or_drafts()
    {
        string sharedSha = HexSha("same-batch-shared-pdf");

        // 1. Отказ Save (конфликт ревизии): дубль из этой же партии НЕ получает ConfirmedSaved.
        var timelineFail = new List<string>();
        var workflowFail = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), sharedSha)),
            new FakeAttachmentStore(timelineFail),
            new FakePersistence(timelineFail, MaterialWorkingSetSaveStatus.RevisionConflict),
            new FakeAnalyzer(timelineFail),
            new MutableAiAccess(ApiSnapshot()));

        var failReport = await workflowFail.ExecuteAsync(CreateRequest(["/f/orig.pdf", "/f/copy.pdf"]));

        AssertReportInvariants(failReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, failReport.Status);
        Assert.Equal(1, failReport.FailedCount);
        Assert.Equal(1, failReport.DuplicateCount);
        Assert.Equal(0, failReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, failReport.Rows[0].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.RevisionConflict, failReport.Rows[0].PersistenceFailure);
        Assert.Equal(MaterialImportOutcome.Duplicate, failReport.Rows[1].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, failReport.Rows[1].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted, failReport.Rows[1].PersistenceFailure);
        Assert.Equal(MaterialRowAction.SaveAndApply, failReport.Rows[1].AvailableAction);
        Assert.Equal(2, failReport.Issues.Count);

        // 2. Исключение Save: дубль из этой же партии также остаётся Unconfirmed.
        var timelineEx = new List<string>();
        var workflowEx = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), sharedSha)),
            new FakeAttachmentStore(timelineEx),
            new FakePersistence(timelineEx, MaterialWorkingSetSaveStatus.Saved, saveHandler: (_, _) => throw new IOException("io")),
            new FakeAnalyzer(timelineEx),
            new MutableAiAccess(ApiSnapshot()));

        var exReport = await workflowEx.ExecuteAsync(CreateRequest(["/e/orig.pdf", "/e/copy.pdf"]));

        AssertReportInvariants(exReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, exReport.Status);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, exReport.Rows[0].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.SaveException, exReport.Rows[0].PersistenceFailure);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, exReport.Rows[1].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.DuplicateOriginalNotPersisted, exReport.Rows[1].PersistenceFailure);
        Assert.Equal(0, exReport.ApiPostCount);

        // 3. Подтверждённый черновик: дубль из этой же партии получает ConfirmedDraft, а не ConfirmedSaved.
        var timelineDraft = new List<string>();
        var workflowDraft = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), sharedSha)),
            new FakeAttachmentStore(timelineDraft),
            new FakePersistence(timelineDraft, MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked, draftVerified: true),
            new FakeAnalyzer(timelineDraft),
            new MutableAiAccess(ApiSnapshot()));

        var draftReport = await workflowDraft.ExecuteAsync(CreateRequest(["/d/orig.pdf", "/d/copy.pdf"]));

        AssertReportInvariants(draftReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, draftReport.Status);
        Assert.Equal(1, draftReport.DraftCount);
        Assert.Equal(1, draftReport.DuplicateCount);
        Assert.Equal(1, draftReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.ConfirmedDraft, draftReport.Rows[0].PersistenceState);
        Assert.Equal(MaterialPersistenceState.ConfirmedDraft, draftReport.Rows[1].PersistenceState);
        Assert.Equal(MaterialRowAction.SaveAndApply, draftReport.Rows[1].AvailableAction);

        // 4. Предсуществующий дубль (сохранён до партии) остаётся ConfirmedSaved даже при отказе Save нового файла.
        string existingSha = HexSha("already-saved-before-batch");
        string freshSha = HexSha("fresh-new-file");
        var timelineMixed = new List<string>();
        var storeMixed = new FakeAttachmentStore(timelineMixed);
        storeMixed.SeedExisting(existingSha, "Старый сертификат");
        var workflowMixed = new MaterialAttachmentWorkflow(
            new FakePreparer(p =>
            {
                string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p);
                return FakePreparer.OkPdf(name, name == "old_dup.pdf" ? existingSha : freshSha);
            }),
            storeMixed,
            new FakePersistence(timelineMixed, MaterialWorkingSetSaveStatus.RevisionConflict),
            new FakeAnalyzer(timelineMixed),
            new MutableAiAccess(ApiSnapshot()));

        var mixedReport = await workflowMixed.ExecuteAsync(CreateRequest(["/m/old_dup.pdf", "/m/fresh.pdf"]));

        AssertReportInvariants(mixedReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, mixedReport.Status);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, mixedReport.Rows[0].PersistenceState);
        Assert.Equal(MaterialRowAction.ViewDuplicate, mixedReport.Rows[0].AvailableAction);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, mixedReport.Rows[1].PersistenceState);
        Assert.Equal(0, mixedReport.ApiPostCount);
    }

    [Fact]
    public async Task Non_critical_exceptions_in_prepare_import_and_analysis_are_isolated_per_item_dispose_pdf_and_keep_N_rows()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "prep_boom.pdf" => throw new IOException("raw prepare error /secret/prep_boom.pdf"),
                "import_boom.jpg" => FakePreparer.OkImage(name, HexSha("src:import_boom"), HexSha("pdf:import_boom")),
                _ => FakePreparer.OkPdf(name, HexSha(name))
            };
        });

        var store = new FakeAttachmentStore(timeline, bindOverride: prepared =>
            prepared.OriginalName == "import_boom.jpg"
                ? throw new InvalidOperationException("raw import error /secret/store.docset")
                : null);

        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline, asyncHandler: (req, _) =>
        {
            if (string.Equals(req.PdfSha256, HexSha("analyze_boom.pdf"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("raw analyze error /secret/token-123");

            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Full,
                MaterialAnalysisChannel.Api,
                MaterialFieldsSaveOutcome.Saved,
                ApiRequestSent: true));
        });

        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/ex/prep_boom.pdf",
            "/ex/import_boom.jpg",
            "/ex/analyze_boom.pdf",
            "/ex/ok.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 4);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(2, report.SavedCount);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(1, report.AnalysisFullCount);
        Assert.Equal(1, report.AnalysisErrorCount);
        Assert.Equal(2, report.AnalysisNotRunCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.Equal(3, report.Issues.Count);

        // Временный PDF, созданный до исключения в импорте, и остальные подготовленные PDF освобождены.
        Assert.Equal(3, preparer.CreatedCount);
        Assert.Equal(3, preparer.DisposedCount);

        Assert.Equal(MaterialAttachmentStage.Preparing, report.Rows[0].Stage);
        Assert.Equal(MaterialImportOutcome.Failed, report.Rows[0].ImportOutcome);
        Assert.Equal(MaterialRowAction.RetryPreparation, report.Rows[0].AvailableAction);
        Assert.DoesNotContain("/secret/", report.Rows[0].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("raw prepare", report.Rows[0].SafeReason!, StringComparison.Ordinal);

        Assert.Equal(MaterialAttachmentStage.Importing, report.Rows[1].Stage);
        Assert.Equal(MaterialImportOutcome.Failed, report.Rows[1].ImportOutcome);
        Assert.Equal(MaterialRowAction.RetryPreparation, report.Rows[1].AvailableAction);
        Assert.DoesNotContain("/secret/", report.Rows[1].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("raw import", report.Rows[1].SafeReason!, StringComparison.Ordinal);

        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[2].ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.Error, report.Rows[2].AnalysisOutcome);
        Assert.False(report.Rows[2].ApiRequestSent);
        Assert.Equal(MaterialRowAction.RetryAnalysis, report.Rows[2].AvailableAction);
        Assert.DoesNotContain("/secret/", report.Rows[2].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("token-123", report.Rows[2].SafeReason!, StringComparison.Ordinal);

        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[3].ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.Full, report.Rows[3].AnalysisOutcome);
        Assert.True(report.Rows[3].ApiRequestSent);

        // Критическое исключение не перехватывается, но подготовленный PDF всё равно освобождается.
        var criticalPreparer = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var criticalStore = new FakeAttachmentStore([], bindOverride: _ => throw new OutOfMemoryException("synthetic critical"));
        var criticalWorkflow = new MaterialAttachmentWorkflow(
            criticalPreparer,
            criticalStore,
            new FakePersistence([], MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer([]),
            new MutableAiAccess(ApiSnapshot()));

        await Assert.ThrowsAsync<OutOfMemoryException>(() => criticalWorkflow.ExecuteAsync(CreateRequest(["/crit/a.pdf"])));
        Assert.Equal(1, criticalPreparer.CreatedCount);
        Assert.Equal(1, criticalPreparer.DisposedCount);
    }

    [Fact]
    public async Task Prior_batch_duplicate_requires_full_DocumentId_VersionId_Sha_proof_otherwise_unconfirmed()
    {
        var timeline = new List<string>();
        string shaNoDoc = HexSha("dup:no-doc");
        string shaNoVer = HexSha("dup:no-ver");
        string shaNoSha = HexSha("dup:no-sha");
        string shaWrongSha = HexSha("dup:wrong-sha");
        string shaValid = HexSha("dup:valid");

        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "no_doc.pdf" => FakePreparer.OkPdf(name, shaNoDoc),
                "no_ver.pdf" => FakePreparer.OkPdf(name, shaNoVer),
                "no_sha.pdf" => FakePreparer.OkPdf(name, shaNoSha),
                "wrong_sha.pdf" => FakePreparer.OkPdf(name, shaWrongSha),
                _ => FakePreparer.OkPdf(name, shaValid)
            };
        });

        var store = new FakeAttachmentStore(timeline, bindOverride: prepared => prepared.OriginalName switch
        {
            "no_doc.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: null,
                VersionId: Guid.NewGuid(),
                VerifiedPdfSha256: shaNoDoc),
            "no_ver.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: Guid.NewGuid(),
                VersionId: Guid.Empty,
                VerifiedPdfSha256: shaNoVer),
            "no_sha.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: Guid.NewGuid(),
                VersionId: Guid.NewGuid(),
                VerifiedPdfSha256: null),
            "wrong_sha.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: Guid.NewGuid(),
                VersionId: Guid.NewGuid(),
                VerifiedPdfSha256: HexSha("completely-other-pdf")),
            _ => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: Guid.NewGuid(),
                VersionId: Guid.NewGuid(),
                ExistingDocumentSummary: "Паспорт №77",
                VerifiedPdfSha256: shaValid.ToLowerInvariant())
        });

        var persistence = new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved);
        var analyzer = new FakeAnalyzer(timeline);
        var workflow = new MaterialAttachmentWorkflow(preparer, store, persistence, analyzer, new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/dup/no_doc.pdf",
            "/dup/no_ver.pdf",
            "/dup/no_sha.pdf",
            "/dup/wrong_sha.pdf",
            "/dup/valid.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 5);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(5, report.DuplicateCount);
        Assert.Equal(5, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(4, report.Issues.Count);

        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(MaterialImportOutcome.Duplicate, report.Rows[i].ImportOutcome);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, report.Rows[i].PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, report.Rows[i].PersistenceFailure);
            Assert.Equal(MaterialRowAction.SaveAndApply, report.Rows[i].AvailableAction);
        }

        Assert.Equal(MaterialImportOutcome.Duplicate, report.Rows[4].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, report.Rows[4].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.None, report.Rows[4].PersistenceFailure);
        Assert.Equal(MaterialRowAction.ViewDuplicate, report.Rows[4].AvailableAction);

        // Партия только из неподтверждённого дубля получает статус Failed и 0 POST.
        var singleOnlyUnconfirmed = await workflow.ExecuteAsync(CreateRequest(["/dup/no_sha.pdf"]));
        AssertReportInvariants(singleOnlyUnconfirmed, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, singleOnlyUnconfirmed.Status);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, singleOnlyUnconfirmed.Rows[0].PersistenceState);
        Assert.Equal(0, singleOnlyUnconfirmed.ApiPostCount);
        Assert.Single(singleOnlyUnconfirmed.Issues);
    }

    [Fact]
    public async Task Cancellation_after_api_transport_start_marks_row_unknown_counts_post_and_keeps_tail_zero_posts()
    {
        // 1. Отмена ПОСЛЕ начала POST (исключение OperationCanceledException): строка 1 -> Unknown + ApiRequestSent + OpenHistory, хвост -> 0 POST.
        using var ctsAfter = new CancellationTokenSource();
        var timelineAfter = new List<string>();
        int callsAfter = 0;

        var analyzerAfter = new FakeAnalyzer(timelineAfter, asyncHandler: (req, ct) =>
        {
            callsAfter++;
            Assert.True(req.AllowApiForThisItem);
            Assert.NotNull(req.OnApiTransportStarted);
            req.OnApiTransportStarted!();
            ctsAfter.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Full, MaterialAnalysisChannel.Api, MaterialFieldsSaveOutcome.Saved, ApiRequestSent: true));
        });

        var workflowAfter = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineAfter),
            new FakePersistence(timelineAfter, MaterialWorkingSetSaveStatus.Saved),
            analyzerAfter,
            new MutableAiAccess(ApiSnapshot()));

        var afterReport = await workflowAfter.ExecuteAsync(
            CreateRequest(["/p/1.pdf", "/p/2.pdf", "/p/3.pdf"]),
            cancellationToken: ctsAfter.Token);

        AssertReportInvariants(afterReport, expectedTotal: 3);
        Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, afterReport.Status);
        Assert.Equal(1, callsAfter);
        Assert.Equal(3, afterReport.SavedCount);
        Assert.Equal(1, afterReport.AnalysisUnknownCount);
        Assert.Equal(2, afterReport.AnalysisCancelledCount);
        Assert.Equal(1, afterReport.ApiPostCount);
        Assert.Single(afterReport.Issues);

        Assert.Equal(MaterialAnalysisChannel.Api, afterReport.Rows[0].AnalysisChannel);
        Assert.Equal(MaterialAnalysisOutcome.Unknown, afterReport.Rows[0].AnalysisOutcome);
        Assert.True(afterReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialRowAction.OpenHistory, afterReport.Rows[0].AvailableAction);

        Assert.Equal(MaterialAnalysisOutcome.Cancelled, afterReport.Rows[1].AnalysisOutcome);
        Assert.False(afterReport.Rows[1].ApiRequestSent);
        Assert.Equal(MaterialRowAction.RetryAnalysis, afterReport.Rows[1].AvailableAction);

        Assert.Equal(MaterialAnalysisOutcome.Cancelled, afterReport.Rows[2].AnalysisOutcome);
        Assert.False(afterReport.Rows[2].ApiRequestSent);
        Assert.Equal(MaterialRowAction.RetryAnalysis, afterReport.Rows[2].AvailableAction);

        // 2. Отмена ДО начала POST: строка 1 остаётся Cancelled с ApiRequestSent=false и RetryAnalysis.
        using var ctsBefore = new CancellationTokenSource();
        var timelineBefore = new List<string>();
        var analyzerBefore = new FakeAnalyzer(timelineBefore, asyncHandler: (_, ct) =>
        {
            ctsBefore.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Full, MaterialAnalysisChannel.Api, MaterialFieldsSaveOutcome.Saved, ApiRequestSent: true));
        });

        var workflowBefore = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineBefore),
            new FakePersistence(timelineBefore, MaterialWorkingSetSaveStatus.Saved),
            analyzerBefore,
            new MutableAiAccess(ApiSnapshot()));

        var beforeReport = await workflowBefore.ExecuteAsync(
            CreateRequest(["/b/1.pdf", "/b/2.pdf"]),
            cancellationToken: ctsBefore.Token);

        AssertReportInvariants(beforeReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, beforeReport.Status);
        Assert.Equal(0, beforeReport.ApiPostCount);
        Assert.Equal(2, beforeReport.AnalysisCancelledCount);
        Assert.Equal(0, beforeReport.AnalysisUnknownCount);
        Assert.All(beforeReport.Rows, row =>
        {
            Assert.False(row.ApiRequestSent);
            Assert.Equal(MaterialRowAction.RetryAnalysis, row.AvailableAction);
        });
    }

    [Fact]
    public async Task Transport_started_via_callback_marks_unknown_for_returned_cancelled_and_for_generic_analysis_exception()
    {
        // 1. Анализатор вернул Cancelled (без исключения) после старта транспорта: ApiRequestSent берётся из обратного вызова, а не из результата.
        using var cts = new CancellationTokenSource();
        var timelineReturned = new List<string>();
        int callsReturned = 0;
        var analyzerReturned = new FakeAnalyzer(timelineReturned, asyncHandler: (req, _) =>
        {
            callsReturned++;
            Assert.NotNull(req.OnApiTransportStarted);
            req.OnApiTransportStarted!();
            cts.Cancel();
            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Cancelled,
                MaterialAnalysisChannel.Api,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: false));
        });

        var workflowReturned = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineReturned),
            new FakePersistence(timelineReturned, MaterialWorkingSetSaveStatus.Saved),
            analyzerReturned,
            new MutableAiAccess(ApiSnapshot()));

        var returnedReport = await workflowReturned.ExecuteAsync(
            CreateRequest(["/t/1.pdf", "/t/2.pdf"]),
            cancellationToken: cts.Token);

        AssertReportInvariants(returnedReport, expectedTotal: 2);
        Assert.Equal(1, callsReturned);
        Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, returnedReport.Status);
        Assert.Equal(1, returnedReport.AnalysisUnknownCount);
        Assert.Equal(1, returnedReport.AnalysisCancelledCount);
        Assert.Equal(1, returnedReport.ApiPostCount);
        Assert.Single(returnedReport.Issues);
        Assert.Equal(MaterialAnalysisOutcome.Unknown, returnedReport.Rows[0].AnalysisOutcome);
        Assert.Equal(MaterialAnalysisChannel.Api, returnedReport.Rows[0].AnalysisChannel);
        Assert.True(returnedReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialRowAction.OpenHistory, returnedReport.Rows[0].AvailableAction);
        Assert.Equal(MaterialAnalysisOutcome.Cancelled, returnedReport.Rows[1].AnalysisOutcome);
        Assert.False(returnedReport.Rows[1].ApiRequestSent);
        Assert.Equal(MaterialRowAction.RetryAnalysis, returnedReport.Rows[1].AvailableAction);

        // 2. Некритическое исключение анализа после старта транспорта: Unknown/OpenHistory, исходное сообщение не попадает в отчёт.
        var timelineEx = new List<string>();
        var analyzerEx = new FakeAnalyzer(timelineEx, asyncHandler: (req, _) =>
        {
            Assert.NotNull(req.OnApiTransportStarted);
            req.OnApiTransportStarted!();
            throw new InvalidOperationException("raw failure after POST /secret/token-123");
        });

        var workflowEx = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineEx),
            new FakePersistence(timelineEx, MaterialWorkingSetSaveStatus.Saved),
            analyzerEx,
            new MutableAiAccess(ApiSnapshot()));

        var exReport = await workflowEx.ExecuteAsync(CreateRequest(["/t/only.pdf"]));

        AssertReportInvariants(exReport, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, exReport.Status);
        Assert.Equal(1, exReport.AnalysisUnknownCount);
        Assert.Equal(0, exReport.AnalysisErrorCount);
        Assert.Equal(1, exReport.ApiPostCount);
        Assert.Single(exReport.Issues);
        Assert.Equal(MaterialAnalysisOutcome.Unknown, exReport.Rows[0].AnalysisOutcome);
        Assert.Equal(MaterialAnalysisChannel.Api, exReport.Rows[0].AnalysisChannel);
        Assert.True(exReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialRowAction.OpenHistory, exReport.Rows[0].AvailableAction);
        Assert.DoesNotContain("/secret/", exReport.Rows[0].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("token-123", exReport.Rows[0].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("raw failure", exReport.Rows[0].SafeReason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Partial_analysis_outcome_sets_warning_status_and_reports_issue()
    {
        var timeline = new List<string>();
        var analyzer = new FakeAnalyzer(timeline, resultFactory: req =>
        {
            bool isPartial = string.Equals(req.PdfSha256, HexSha("/w/partial.pdf"), StringComparison.OrdinalIgnoreCase);
            return new MaterialDocumentAnalysisResult(
                isPartial ? MaterialAnalysisOutcome.Partial : MaterialAnalysisOutcome.Full,
                MaterialAnalysisChannel.Api,
                MaterialFieldsSaveOutcome.Saved,
                ApiRequestSent: true);
        });

        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            analyzer,
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(["/w/partial.pdf", "/w/full.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(2, report.SavedCount);
        Assert.Equal(1, report.AnalysisPartialCount);
        Assert.Equal(1, report.AnalysisFullCount);
        Assert.Equal(2, report.ApiPostCount);
        var issue = Assert.Single(report.Issues);
        Assert.Contains("1 · partial.pdf", issue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_result_with_ApiRequestSent_true_without_callback_still_marks_unknown_and_open_history()
    {
        // 1. Анализатор вернул Cancelled + ApiRequestSent=true без вызова OnApiTransportStarted при активной отмене.
        using var cts = new CancellationTokenSource();
        var timelineCancelled = new List<string>();
        int callsCancelled = 0;

        var analyzerCancelled = new FakeAnalyzer(timelineCancelled, asyncHandler: (_, _) =>
        {
            callsCancelled++;
            cts.Cancel();
            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Cancelled,
                MaterialAnalysisChannel.None,
                MaterialFieldsSaveOutcome.NotApplicable,
                ApiRequestSent: true,
                SuggestedAction: MaterialRowAction.RetryAnalysis));
        });

        var workflowCancelled = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineCancelled),
            new FakePersistence(timelineCancelled, MaterialWorkingSetSaveStatus.Saved),
            analyzerCancelled,
            new MutableAiAccess(ApiSnapshot()));

        var cancelledReport = await workflowCancelled.ExecuteAsync(
            CreateRequest(["/r/1.pdf", "/r/2.pdf"]),
            cancellationToken: cts.Token);

        AssertReportInvariants(cancelledReport, expectedTotal: 2);
        Assert.Equal(1, callsCancelled);
        Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, cancelledReport.Status);
        Assert.Equal(1, cancelledReport.AnalysisUnknownCount);
        Assert.Equal(1, cancelledReport.AnalysisCancelledCount);
        Assert.Equal(1, cancelledReport.ApiPostCount);
        Assert.Single(cancelledReport.Issues);

        Assert.Equal(MaterialAnalysisOutcome.Unknown, cancelledReport.Rows[0].AnalysisOutcome);
        Assert.Equal(MaterialAnalysisChannel.Api, cancelledReport.Rows[0].AnalysisChannel);
        Assert.True(cancelledReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialRowAction.OpenHistory, cancelledReport.Rows[0].AvailableAction);

        Assert.Equal(MaterialAnalysisOutcome.Cancelled, cancelledReport.Rows[1].AnalysisOutcome);
        Assert.False(cancelledReport.Rows[1].ApiRequestSent);
        Assert.Equal(MaterialRowAction.RetryAnalysis, cancelledReport.Rows[1].AvailableAction);

        // 2. Анализатор вернул Cancelled + ApiRequestSent=true без отмены токена и без callback -> Unknown + Warning + OpenHistory.
        var timelineSingle = new List<string>();
        var analyzerSingle = new FakeAnalyzer(timelineSingle, resultFactory: _ => new MaterialDocumentAnalysisResult(
            MaterialAnalysisOutcome.Cancelled,
            MaterialAnalysisChannel.None,
            MaterialFieldsSaveOutcome.NotApplicable,
            ApiRequestSent: true,
            SuggestedAction: MaterialRowAction.RetryAnalysis));

        var workflowSingle = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timelineSingle),
            new FakePersistence(timelineSingle, MaterialWorkingSetSaveStatus.Saved),
            analyzerSingle,
            new MutableAiAccess(ApiSnapshot()));

        var singleReport = await workflowSingle.ExecuteAsync(CreateRequest(["/r/single.pdf"]));

        AssertReportInvariants(singleReport, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, singleReport.Status);
        Assert.Equal(1, singleReport.AnalysisUnknownCount);
        Assert.Equal(0, singleReport.AnalysisCancelledCount);
        Assert.Equal(1, singleReport.ApiPostCount);
        Assert.Single(singleReport.Issues);
        Assert.Equal(MaterialAnalysisOutcome.Unknown, singleReport.Rows[0].AnalysisOutcome);
        Assert.Equal(MaterialAnalysisChannel.Api, singleReport.Rows[0].AnalysisChannel);
        Assert.True(singleReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialRowAction.OpenHistory, singleReport.Rows[0].AvailableAction);
    }

    [Fact]
    public async Task Same_batch_duplicate_requires_full_DocumentId_VersionId_Sha_triple_and_never_inherits_on_mismatch()
    {
        var timeline = new List<string>();
        string sharedSha = HexSha("same-batch-triple-proof");
        Guid origDocId = Guid.Parse("60000000-0000-0000-0000-000000000001");
        Guid origVerId = Guid.Parse("60000000-0000-0000-0000-000000000002");
        Guid foreignDocId = Guid.Parse("60000000-0000-0000-0000-000000000099");
        Guid wrongVerId = Guid.Parse("60000000-0000-0000-0000-000000000098");

        var preparer = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), sharedSha));

        var store = new FakeAttachmentStore(timeline, bindOverride: prepared => prepared.OriginalName switch
        {
            "orig.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                origDocId,
                origVerId,
                ManagedPdfPath: $"/managed-store/files/{sharedSha[..12]}.pdf"),
            "dup_foreign_doc.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: foreignDocId,
                VersionId: origVerId,
                VerifiedPdfSha256: sharedSha),
            "dup_wrong_ver.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: origDocId,
                VersionId: wrongVerId,
                VerifiedPdfSha256: sharedSha),
            "dup_missing_sha.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: origDocId,
                VersionId: origVerId,
                VerifiedPdfSha256: null),
            _ => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: origDocId,
                VersionId: origVerId,
                ExistingDocumentSummary: "Оригинал текущей партии",
                VerifiedPdfSha256: sharedSha.ToLowerInvariant())
        });

        var workflow = new MaterialAttachmentWorkflow(
            preparer,
            store,
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/sb/orig.pdf",
            "/sb/dup_foreign_doc.pdf",
            "/sb/dup_wrong_ver.pdf",
            "/sb/dup_missing_sha.pdf",
            "/sb/dup_exact_triple.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 5);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(1, report.SavedCount);
        Assert.Equal(4, report.DuplicateCount);
        Assert.Equal(1, report.AnalysisFullCount);
        Assert.Equal(4, report.AnalysisNotRunCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.Equal(3, report.Issues.Count);

        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[0].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, report.Rows[0].PersistenceState);

        for (int i = 1; i <= 3; i++)
        {
            Assert.Equal(MaterialImportOutcome.Duplicate, report.Rows[i].ImportOutcome);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, report.Rows[i].PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, report.Rows[i].PersistenceFailure);
            Assert.Equal(MaterialRowAction.SaveAndApply, report.Rows[i].AvailableAction);
            Assert.False(report.Rows[i].ApiRequestSent);
        }

        Assert.Equal(MaterialImportOutcome.Duplicate, report.Rows[4].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, report.Rows[4].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.None, report.Rows[4].PersistenceFailure);
        Assert.Equal(MaterialRowAction.ViewDuplicate, report.Rows[4].AvailableAction);
        Assert.False(report.Rows[4].ApiRequestSent);
    }

    [Fact]
    public async Task Non_critical_dispose_exception_is_isolated_and_preserves_N_row_batch_report()
    {
        var timeline = new List<string>();
        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "dispose_after_attach.pdf" => FakePreparer.OkPdf(
                    name,
                    HexSha(name),
                    onDispose: () => throw new IOException("temp file locked /secret/temp-1.pdf")),
                "dispose_after_import_fail.pdf" => FakePreparer.OkPdf(
                    name,
                    HexSha(name),
                    onDispose: () => throw new UnauthorizedAccessException("temp delete denied /secret/temp-2.pdf")),
                _ => FakePreparer.OkPdf(name, HexSha(name))
            };
        });

        var store = new FakeAttachmentStore(timeline, bindOverride: prepared =>
            prepared.OriginalName == "dispose_after_import_fail.pdf"
                ? throw new InvalidOperationException("raw import failure /secret/store.docset")
                : null);

        var workflow = new MaterialAttachmentWorkflow(
            preparer,
            store,
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/disp/dispose_after_attach.pdf",
            "/disp/dispose_after_import_fail.pdf",
            "/disp/ok_after.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 3);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(2, report.SavedCount);
        Assert.Equal(1, report.FailedCount);
        Assert.Equal(2, report.AnalysisFullCount);
        Assert.Equal(1, report.AnalysisNotRunCount);
        Assert.Equal(2, report.ApiPostCount);
        Assert.Equal(3, preparer.CreatedCount);
        Assert.Equal(3, preparer.DisposedCount);

        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[0].ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.Full, report.Rows[0].AnalysisOutcome);
        Assert.True(report.Rows[0].ApiRequestSent);

        Assert.Equal(MaterialAttachmentStage.Importing, report.Rows[1].Stage);
        Assert.Equal(MaterialImportOutcome.Failed, report.Rows[1].ImportOutcome);
        Assert.DoesNotContain("/secret/", report.Rows[1].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("temp delete denied", report.Rows[1].SafeReason!, StringComparison.Ordinal);

        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[2].ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.Full, report.Rows[2].AnalysisOutcome);
        Assert.True(report.Rows[2].ApiRequestSent);

        // Критическое исключение из Dispose() не подавляется.
        var criticalPreparer = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p),
            HexSha(p),
            onDispose: () => throw new OutOfMemoryException("synthetic critical dispose")));
        var criticalWorkflow = new MaterialAttachmentWorkflow(
            criticalPreparer,
            new FakeAttachmentStore([]),
            new FakePersistence([], MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer([]),
            new MutableAiAccess(ApiSnapshot()));

        await Assert.ThrowsAsync<OutOfMemoryException>(() => criticalWorkflow.ExecuteAsync(CreateRequest(["/disp/crit.pdf"])));
        Assert.Equal(1, criticalPreparer.CreatedCount);
        Assert.Equal(1, criticalPreparer.DisposedCount);
    }

    [Fact]
    public async Task Same_document_two_attached_versions_with_single_proof_allows_only_confirmed_version_to_post_and_drafts_other()
    {
        Guid sharedDocId = Guid.Parse("70000000-0000-0000-0000-000000000001");
        Guid ver1 = Guid.Parse("70000000-0000-0000-0000-000000000011");
        Guid ver2 = Guid.Parse("70000000-0000-0000-0000-000000000022");
        string sha1 = HexSha("same-doc-v1");
        string sha2 = HexSha("same-doc-v2");

        // 1. SaveWorkingSet подтверждает только ver1 -> ровно 1 POST (только ver1), ver2 остаётся Unconfirmed (0 POST).
        var timelineSave = new List<string>();
        var analyzedVersionsSave = new List<Guid>();
        var storeSave = new FakeAttachmentStore(timelineSave, bindOverride: prepared => prepared.OriginalName switch
        {
            "v1.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                sharedDocId,
                ver1,
                ManagedPdfPath: $"/managed-store/files/{sha1[..12]}.pdf"),
            _ => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                sharedDocId,
                ver2,
                ManagedPdfPath: $"/managed-store/files/{sha2[..12]}.pdf")
        });

        var persistenceSave = new FakePersistence(
            timelineSave,
            MaterialWorkingSetSaveStatus.Saved,
            saveHandler: (_, _) => new MaterialWorkingSetSaveResult(
                MaterialWorkingSetSaveStatus.Saved,
                new Dictionary<Guid, MaterialDocumentPersistenceProof>
                {
                    [sharedDocId] = new MaterialDocumentPersistenceProof(
                        sharedDocId,
                        ver1,
                        sha1,
                        MaterialPersistenceState.ConfirmedSaved)
                }));

        var analyzerSave = new FakeAnalyzer(timelineSave, onAnalyze: req => analyzedVersionsSave.Add(req.VersionId));
        var workflowSave = new MaterialAttachmentWorkflow(
            new FakePreparer(p =>
            {
                string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p);
                return FakePreparer.OkPdf(name, name == "v1.pdf" ? sha1 : sha2);
            }),
            storeSave,
            persistenceSave,
            analyzerSave,
            new MutableAiAccess(ApiSnapshot()));

        var saveReport = await workflowSave.ExecuteAsync(CreateRequest(["/same/v1.pdf", "/same/v2.pdf"]));

        AssertReportInvariants(saveReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, saveReport.Status);
        Assert.Equal(1, saveReport.SavedCount);
        Assert.Equal(1, saveReport.FailedCount);
        Assert.Equal(1, saveReport.AnalysisFullCount);
        Assert.Equal(1, saveReport.AnalysisNotRunCount);
        Assert.Equal(1, saveReport.ApiPostCount);
        Assert.Equal(new[] { ver1 }, analyzedVersionsSave);

        Assert.Equal(MaterialImportOutcome.Saved, saveReport.Rows[0].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, saveReport.Rows[0].PersistenceState);
        Assert.True(saveReport.Rows[0].ApiRequestSent);

        Assert.Equal(MaterialImportOutcome.Failed, saveReport.Rows[1].ImportOutcome);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, saveReport.Rows[1].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, saveReport.Rows[1].PersistenceFailure);
        Assert.Equal(MaterialAnalysisOutcome.NotRun, saveReport.Rows[1].AnalysisOutcome);
        Assert.False(saveReport.Rows[1].ApiRequestSent);
        Assert.Equal(MaterialRowAction.SaveAndApply, saveReport.Rows[1].AvailableAction);

        // 2. При UnrelatedValidationBlocked и частичном доказательстве ver1 в черновик отбирается именно ver2;
        // доказательство черновика от ver1 не подтверждает ver2 (ровно 1 POST).
        var timelineDraft = new List<string>();
        var draftRequestedVersions = new List<Guid>();
        var analyzedVersionsDraft = new List<Guid>();
        var storeDraft = new FakeAttachmentStore(timelineDraft, bindOverride: prepared => prepared.OriginalName switch
        {
            "v1.pdf" => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                sharedDocId,
                ver1,
                ManagedPdfPath: $"/managed-store/files/{sha1[..12]}.pdf"),
            _ => new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                sharedDocId,
                ver2,
                ManagedPdfPath: $"/managed-store/files/{sha2[..12]}.pdf")
        });

        var persistenceDraft = new FakePersistence(
            timelineDraft,
            MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
            saveHandler: (_, _) => new MaterialWorkingSetSaveResult(
                MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
                new Dictionary<Guid, MaterialDocumentPersistenceProof>
                {
                    [sharedDocId] = new MaterialDocumentPersistenceProof(
                        sharedDocId,
                        ver1,
                        sha1,
                        MaterialPersistenceState.ConfirmedSaved)
                },
                SafeReason: "Несвязанная ошибка ввода."),
            draftHandler: (_, remaining) =>
            {
                draftRequestedVersions.AddRange(remaining.Select(r => r.VersionId));
                return new MaterialWorkingSetDraftResult(
                    IsVerified: true,
                    DraftId: Guid.NewGuid(),
                    DraftStamp: "stamp-v1-only",
                    PerDocumentProof: new Dictionary<Guid, MaterialDocumentPersistenceProof>
                    {
                        [sharedDocId] = new MaterialDocumentPersistenceProof(
                            sharedDocId,
                            ver1,
                            sha1,
                            MaterialPersistenceState.ConfirmedDraft)
                    });
            });

        var analyzerDraft = new FakeAnalyzer(timelineDraft, onAnalyze: req => analyzedVersionsDraft.Add(req.VersionId));
        var workflowDraft = new MaterialAttachmentWorkflow(
            new FakePreparer(p =>
            {
                string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p);
                return FakePreparer.OkPdf(name, name == "v1.pdf" ? sha1 : sha2);
            }),
            storeDraft,
            persistenceDraft,
            analyzerDraft,
            new MutableAiAccess(ApiSnapshot()));

        var draftReport = await workflowDraft.ExecuteAsync(CreateRequest(["/same/v1.pdf", "/same/v2.pdf"]));

        AssertReportInvariants(draftReport, expectedTotal: 2);
        Assert.Equal(new[] { ver2 }, draftRequestedVersions);
        Assert.Equal(new[] { ver1 }, analyzedVersionsDraft);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, draftReport.Status);
        Assert.Equal(1, draftReport.SavedCount);
        Assert.Equal(0, draftReport.DraftCount);
        Assert.Equal(1, draftReport.FailedCount);
        Assert.Equal(1, draftReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, draftReport.Rows[0].PersistenceState);
        Assert.True(draftReport.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialPersistenceState.Unconfirmed, draftReport.Rows[1].PersistenceState);
        Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, draftReport.Rows[1].PersistenceFailure);
        Assert.False(draftReport.Rows[1].ApiRequestSent);
    }

    [Fact]
    public async Task GetSnapshot_non_critical_exception_forbids_api_runs_locally_and_returns_N_row_report()
    {
        var timeline = new List<string>();
        var failingAccess = new MutableAiAccess(
            ApiSnapshot(),
            getSnapshotOverride: () => throw new IOException("raw policy read failure /secret/ai-policy.json"));

        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timeline),
            failingAccess);

        var report = await workflow.ExecuteAsync(CreateRequest(["/pol/1.pdf", "/pol/2.pdf"]));

        AssertReportInvariants(report, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(2, report.SavedCount);
        Assert.Equal(2, report.AnalysisFullCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.True(report.ApiStoppedEarly);
        Assert.Equal(CloudFailure.Configuration, report.ApiStopReason);
        Assert.False(report.PolicySnapshot.CanUseApi);
        Assert.Equal(AiAccessUnavailableReason.PolicyCorrupted, report.PolicySnapshot.UnavailableReason);
        Assert.DoesNotContain("/secret/", report.PolicySnapshot.UnavailableDetail ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("raw policy read failure", report.PolicySnapshot.UnavailableDetail ?? string.Empty, StringComparison.Ordinal);
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialAnalysisChannel.Local, row.AnalysisChannel);
            Assert.False(row.ApiRequestSent);
        });

        // Пустая выборка также не прерывается исключением и возвращает Warning с запрещённым API.
        var emptyReport = await workflow.ExecuteAsync(CreateRequest([]));
        AssertReportInvariants(emptyReport, expectedTotal: 0);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, emptyReport.Status);
        Assert.True(emptyReport.ApiStoppedEarly);
        Assert.Equal(CloudFailure.Configuration, emptyReport.ApiStopReason);
        Assert.False(emptyReport.PolicySnapshot.CanUseApi);

        // Критическое исключение не перехватывается.
        var criticalWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore([]),
            new FakePersistence([], MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer([]),
            new MutableAiAccess(ApiSnapshot(), getSnapshotOverride: () => throw new OutOfMemoryException("synthetic critical snapshot")));

        await Assert.ThrowsAsync<OutOfMemoryException>(() => criticalWorkflow.ExecuteAsync(CreateRequest(["/pol/crit.pdf"])));
    }

    [Fact]
    public async Task IsCurrent_non_critical_exception_forbids_further_api_and_keeps_N_row_report()
    {
        var timeline = new List<string>();
        int isCurrentCalls = 0;
        var failingAccess = new MutableAiAccess(
            ApiSnapshot(),
            isCurrentOverride: (_, _) =>
            {
                isCurrentCalls++;
                if (isCurrentCalls == 1)
                    return true;
                throw new InvalidOperationException("raw policy check failure /secret/policy.lock");
            });

        var workflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore(timeline),
            new FakePersistence(timeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timeline),
            failingAccess);

        var report = await workflow.ExecuteAsync(CreateRequest(["/cur/1.pdf", "/cur/2.pdf", "/cur/3.pdf"]));

        AssertReportInvariants(report, expectedTotal: 3);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, report.Status);
        Assert.Equal(3, report.SavedCount);
        Assert.Equal(3, report.AnalysisFullCount);
        Assert.Equal(1, report.ApiPostCount);
        Assert.True(report.ApiStoppedEarly);
        Assert.Equal(CloudFailure.Configuration, report.ApiStopReason);
        Assert.Equal(2, isCurrentCalls);

        Assert.Equal(MaterialAnalysisChannel.Api, report.Rows[0].AnalysisChannel);
        Assert.True(report.Rows[0].ApiRequestSent);
        Assert.Equal(MaterialAnalysisChannel.Local, report.Rows[1].AnalysisChannel);
        Assert.False(report.Rows[1].ApiRequestSent);
        Assert.Equal(MaterialAnalysisChannel.Local, report.Rows[2].AnalysisChannel);
        Assert.False(report.Rows[2].ApiRequestSent);

        // Критическое исключение в IsCurrent не подавляется.
        var criticalWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore([]),
            new FakePersistence([], MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer([]),
            new MutableAiAccess(ApiSnapshot(), isCurrentOverride: (_, _) => throw new OutOfMemoryException("synthetic critical isCurrent")));

        await Assert.ThrowsAsync<OutOfMemoryException>(() => criticalWorkflow.ExecuteAsync(CreateRequest(["/cur/crit.pdf"])));
    }

    [Fact]
    public async Task IsTargetContextValid_non_critical_exceptions_initial_and_per_item_are_isolated_with_N_row_report()
    {
        // 1. Исключение на начальной проверке контекста: N Failed-строк, 0 подготовок, 0 POST, без утечки сырого текста.
        var timelineInitial = new List<string>();
        var preparerInitial = new FakePreparer(p => FakePreparer.OkPdf(
            MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p)));
        var storeInitial = new FakeAttachmentStore(
            timelineInitial,
            targetContextOverride: _ => throw new InvalidOperationException("raw target fail /secret/session.db"));

        var workflowInitial = new MaterialAttachmentWorkflow(
            preparerInitial,
            storeInitial,
            new FakePersistence(timelineInitial, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timelineInitial),
            new MutableAiAccess(ApiSnapshot()));

        var initialReport = await workflowInitial.ExecuteAsync(CreateRequest(["/ctx/1.pdf", "/ctx/2.pdf"]));

        AssertReportInvariants(initialReport, expectedTotal: 2);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, initialReport.Status);
        Assert.Equal(2, initialReport.FailedCount);
        Assert.Equal(2, initialReport.AnalysisNotRunCount);
        Assert.Equal(0, initialReport.ApiPostCount);
        Assert.Equal(0, preparerInitial.CreatedCount);
        Assert.All(initialReport.Rows, row =>
        {
            Assert.Equal(MaterialAttachmentStage.Preparing, row.Stage);
            Assert.Equal(MaterialImportOutcome.Failed, row.ImportOutcome);
            Assert.False(string.IsNullOrWhiteSpace(row.SafeReason));
            Assert.DoesNotContain("/secret/", row.SafeReason!, StringComparison.Ordinal);
            Assert.DoesNotContain("raw target fail", row.SafeReason!, StringComparison.Ordinal);
        });

        // 2. Исключение на проверке контекста конкретного элемента: изолируется построчно, соседние файлы сохраняются и анализируются.
        var timelinePerItem = new List<string>();
        int contextChecks = 0;
        var storePerItem = new FakeAttachmentStore(
            timelinePerItem,
            targetContextOverride: _ =>
            {
                contextChecks++;
                // Вызов 1 — начальная проверка, вызов 2 — элемент 1, вызов 3 — элемент 2 (сбой), вызов 4 — элемент 3.
                if (contextChecks == 3)
                    throw new IOException("raw item target fail /secret/material.docset");
                return true;
            });

        var workflowPerItem = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            storePerItem,
            new FakePersistence(timelinePerItem, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(timelinePerItem),
            new MutableAiAccess(ApiSnapshot()));

        var perItemReport = await workflowPerItem.ExecuteAsync(CreateRequest(["/ctx/a.pdf", "/ctx/b.pdf", "/ctx/c.pdf"]));

        AssertReportInvariants(perItemReport, expectedTotal: 3);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, perItemReport.Status);
        Assert.Equal(2, perItemReport.SavedCount);
        Assert.Equal(1, perItemReport.FailedCount);
        Assert.Equal(2, perItemReport.AnalysisFullCount);
        Assert.Equal(1, perItemReport.AnalysisNotRunCount);
        Assert.Equal(2, perItemReport.ApiPostCount);

        Assert.Equal(MaterialImportOutcome.Saved, perItemReport.Rows[0].ImportOutcome);
        Assert.True(perItemReport.Rows[0].ApiRequestSent);

        Assert.Equal(MaterialAttachmentStage.Preparing, perItemReport.Rows[1].Stage);
        Assert.Equal(MaterialImportOutcome.Failed, perItemReport.Rows[1].ImportOutcome);
        Assert.Equal(MaterialAnalysisOutcome.NotRun, perItemReport.Rows[1].AnalysisOutcome);
        Assert.False(perItemReport.Rows[1].ApiRequestSent);
        Assert.DoesNotContain("/secret/", perItemReport.Rows[1].SafeReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("raw item target fail", perItemReport.Rows[1].SafeReason!, StringComparison.Ordinal);

        Assert.Equal(MaterialImportOutcome.Saved, perItemReport.Rows[2].ImportOutcome);
        Assert.True(perItemReport.Rows[2].ApiRequestSent);

        // 3. Критическое исключение в IsTargetContextValid не перехватывается.
        var criticalWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), HexSha(p))),
            new FakeAttachmentStore([], targetContextOverride: _ => throw new OutOfMemoryException("synthetic critical target")),
            new FakePersistence([], MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer([]),
            new MutableAiAccess(ApiSnapshot()));

        await Assert.ThrowsAsync<OutOfMemoryException>(() => criticalWorkflow.ExecuteAsync(CreateRequest(["/ctx/crit.pdf"])));
    }

    [Fact]
    public async Task Saved_persistence_proof_rejects_short_and_non_hex_sha256_even_when_both_sides_match()
    {
        var timeline = new List<string>();
        string validShortProofSha = HexSha("saved:valid-for-short-proof");
        string validPaddedProofSha = HexSha("saved:valid-for-padded-proof");

        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "short_both.pdf" => FakePreparer.OkPdf(name, "abcd1234"),
                "len63_both.pdf" => FakePreparer.OkPdf(name, new string('a', 63)),
                "len65_both.pdf" => FakePreparer.OkPdf(name, new string('a', 65)),
                "nonhex64_both.pdf" => FakePreparer.OkPdf(name, new string('g', 64)),
                "cyrillic64_both.pdf" => FakePreparer.OkPdf(name, new string('А', 64)),
                "short_proof_only.pdf" => FakePreparer.OkPdf(name, validShortProofSha),
                _ => FakePreparer.OkPdf(name, validPaddedProofSha)
            };
        });

        var persistence = new FakePersistence(
            timeline,
            MaterialWorkingSetSaveStatus.Saved,
            saveHandler: (_, attached) =>
            {
                var proofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>();
                foreach (var item in attached)
                {
                    string verifiedSha = item.OriginalName switch
                    {
                        "short_proof_only.pdf" => "abcd1234",
                        "padded_proof_only.pdf" => $" {validPaddedProofSha} ",
                        _ => item.PdfSha256
                    };
                    proofs[item.DocumentId] = new MaterialDocumentPersistenceProof(
                        item.DocumentId,
                        item.VersionId,
                        verifiedSha,
                        MaterialPersistenceState.ConfirmedSaved);
                }

                return new MaterialWorkingSetSaveResult(MaterialWorkingSetSaveStatus.Saved, proofs);
            });

        var workflow = new MaterialAttachmentWorkflow(
            preparer,
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/sha-saved/short_both.pdf",
            "/sha-saved/len63_both.pdf",
            "/sha-saved/len65_both.pdf",
            "/sha-saved/nonhex64_both.pdf",
            "/sha-saved/cyrillic64_both.pdf",
            "/sha-saved/short_proof_only.pdf",
            "/sha-saved/padded_proof_only.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 7);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, report.Status);
        Assert.Equal(0, report.SavedCount);
        Assert.Equal(7, report.FailedCount);
        Assert.Equal(7, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(7, report.Issues.Count);
        Assert.DoesNotContain(timeline, entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialImportOutcome.Failed, row.ImportOutcome);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, row.PersistenceFailure);
            Assert.Equal(MaterialAnalysisOutcome.NotRun, row.AnalysisOutcome);
            Assert.False(row.ApiRequestSent);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
        });

        // Положительный контроль: 64 ASCII-hex символа в смешанном регистре подтверждают Saved и запускают анализ.
        const string mixedCaseHex = "0123456789abcdefABCDEF0123456789abcdefABCDEF0123456789abcdefABCD";
        var okTimeline = new List<string>();
        var okWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), mixedCaseHex)),
            new FakeAttachmentStore(okTimeline),
            new FakePersistence(
                okTimeline,
                MaterialWorkingSetSaveStatus.Saved,
                saveHandler: (_, attached) => new MaterialWorkingSetSaveResult(
                    MaterialWorkingSetSaveStatus.Saved,
                    new Dictionary<Guid, MaterialDocumentPersistenceProof>
                    {
                        [attached[0].DocumentId] = new MaterialDocumentPersistenceProof(
                            attached[0].DocumentId,
                            attached[0].VersionId,
                            mixedCaseHex,
                            MaterialPersistenceState.ConfirmedSaved)
                    })),
            new FakeAnalyzer(okTimeline),
            new MutableAiAccess(ApiSnapshot()));

        var okReport = await okWorkflow.ExecuteAsync(CreateRequest(["/sha-saved/valid.pdf"]));
        AssertReportInvariants(okReport, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, okReport.Status);
        Assert.Equal(1, okReport.SavedCount);
        Assert.Equal(1, okReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, okReport.Rows[0].PersistenceState);
    }

    [Fact]
    public async Task Draft_persistence_proof_rejects_short_and_non_hex_sha256_even_when_both_sides_match()
    {
        var timeline = new List<string>();
        string validForBadDraftProof = HexSha("draft:valid-for-bad-proof");

        var preparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "short_both.pdf" => FakePreparer.OkPdf(name, "abc123"),
                "len63_both.pdf" => FakePreparer.OkPdf(name, new string('f', 63)),
                "nonhex64_both.pdf" => FakePreparer.OkPdf(name, new string('a', 63) + "z"),
                "space64_both.pdf" => FakePreparer.OkPdf(name, new string('a', 31) + "  " + new string('b', 31)),
                _ => FakePreparer.OkPdf(name, validForBadDraftProof)
            };
        });

        var persistence = new FakePersistence(
            timeline,
            MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
            draftVerified: true,
            draftHandler: (_, attached) =>
            {
                var proofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>();
                foreach (var item in attached)
                {
                    string verifiedSha = item.OriginalName == "nonhex_proof_only.pdf"
                        ? new string('z', 64)
                        : item.PdfSha256;
                    proofs[item.DocumentId] = new MaterialDocumentPersistenceProof(
                        item.DocumentId,
                        item.VersionId,
                        verifiedSha,
                        MaterialPersistenceState.ConfirmedDraft);
                }

                return new MaterialWorkingSetDraftResult(
                    IsVerified: true,
                    DraftId: Guid.NewGuid(),
                    DraftStamp: "draft-stamp-invalid-sha",
                    PerDocumentProof: proofs);
            });

        var workflow = new MaterialAttachmentWorkflow(
            preparer,
            new FakeAttachmentStore(timeline),
            persistence,
            new FakeAnalyzer(timeline),
            new MutableAiAccess(ApiSnapshot()));

        var report = await workflow.ExecuteAsync(CreateRequest(
        [
            "/sha-draft/short_both.pdf",
            "/sha-draft/len63_both.pdf",
            "/sha-draft/nonhex64_both.pdf",
            "/sha-draft/space64_both.pdf",
            "/sha-draft/nonhex_proof_only.pdf"
        ]));

        AssertReportInvariants(report, expectedTotal: 5);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, report.Status);
        Assert.Equal(0, report.SavedCount);
        Assert.Equal(0, report.DraftCount);
        Assert.Equal(5, report.FailedCount);
        Assert.Equal(5, report.AnalysisNotRunCount);
        Assert.Equal(0, report.ApiPostCount);
        Assert.Equal(1, persistence.SaveCalls);
        Assert.Equal(1, persistence.DraftCalls);
        Assert.Equal(5, report.Issues.Count);
        Assert.DoesNotContain(timeline, entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(MaterialImportOutcome.Failed, row.ImportOutcome);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, row.PersistenceFailure);
            Assert.Equal(MaterialAnalysisOutcome.NotRun, row.AnalysisOutcome);
            Assert.False(row.ApiRequestSent);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
        });

        // Положительный контроль: корректный 64-hex в нижнем регистре подтверждает черновик и допускает анализ.
        string validDraftSha = HexSha("draft:valid-64-hex");
        var okTimeline = new List<string>();
        var okWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), validDraftSha)),
            new FakeAttachmentStore(okTimeline),
            new FakePersistence(
                okTimeline,
                MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked,
                draftVerified: true,
                draftHandler: (_, attached) => new MaterialWorkingSetDraftResult(
                    IsVerified: true,
                    DraftId: Guid.NewGuid(),
                    DraftStamp: "draft-stamp-valid",
                    PerDocumentProof: new Dictionary<Guid, MaterialDocumentPersistenceProof>
                    {
                        [attached[0].DocumentId] = new MaterialDocumentPersistenceProof(
                            attached[0].DocumentId,
                            attached[0].VersionId,
                            validDraftSha.ToLowerInvariant(),
                            MaterialPersistenceState.ConfirmedDraft)
                    })),
            new FakeAnalyzer(okTimeline),
            new MutableAiAccess(ApiSnapshot()));

        var okReport = await okWorkflow.ExecuteAsync(CreateRequest(["/sha-draft/valid.pdf"]));
        AssertReportInvariants(okReport, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Warning, okReport.Status);
        Assert.Equal(1, okReport.DraftCount);
        Assert.Equal(1, okReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.ConfirmedDraft, okReport.Rows[0].PersistenceState);
    }

    [Fact]
    public async Task Duplicate_proof_rejects_short_and_non_hex_sha256_even_when_both_sides_match()
    {
        // 1. Предсуществующие дубли с коротким, >64, не-hex (в т.ч. 64 знака, кириллица и пробелы) SHA-256 -> Unconfirmed (ProofMismatch) и 0 POST.
        var priorTimeline = new List<string>();
        string validForPaddedDup = HexSha("dup:valid-for-padded");

        var priorPreparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name switch
            {
                "dup_short_both.pdf" => FakePreparer.OkPdf(name, "deadbeef"),
                "dup_len63_both.pdf" => FakePreparer.OkPdf(name, new string('9', 63)),
                "dup_len65_both.pdf" => FakePreparer.OkPdf(name, new string('9', 65)),
                "dup_nonhex64_both.pdf" => FakePreparer.OkPdf(name, new string('a', 63) + "g"),
                "dup_cyrillic64_both.pdf" => FakePreparer.OkPdf(name, new string('А', 64)),
                _ => FakePreparer.OkPdf(name, validForPaddedDup)
            };
        });

        var priorStore = new FakeAttachmentStore(priorTimeline, bindOverride: prepared =>
            new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Duplicate,
                DocumentId: Guid.NewGuid(),
                VersionId: Guid.NewGuid(),
                ExistingDocumentSummary: "Существующий документ",
                VerifiedPdfSha256: prepared.OriginalName == "dup_padded_proof.pdf"
                    ? $" {validForPaddedDup} "
                    : prepared.PdfSha256));

        var priorWorkflow = new MaterialAttachmentWorkflow(
            priorPreparer,
            priorStore,
            new FakePersistence(priorTimeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(priorTimeline),
            new MutableAiAccess(ApiSnapshot()));

        var priorReport = await priorWorkflow.ExecuteAsync(CreateRequest(
        [
            "/sha-dup/dup_short_both.pdf",
            "/sha-dup/dup_len63_both.pdf",
            "/sha-dup/dup_len65_both.pdf",
            "/sha-dup/dup_nonhex64_both.pdf",
            "/sha-dup/dup_cyrillic64_both.pdf",
            "/sha-dup/dup_padded_proof.pdf"
        ]));

        AssertReportInvariants(priorReport, expectedTotal: 6);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, priorReport.Status);
        Assert.Equal(6, priorReport.DuplicateCount);
        Assert.Equal(6, priorReport.AnalysisNotRunCount);
        Assert.Equal(0, priorReport.ApiPostCount);
        Assert.Equal(6, priorReport.Issues.Count);
        Assert.All(priorReport.Rows, row =>
        {
            Assert.Equal(MaterialImportOutcome.Duplicate, row.ImportOutcome);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, row.PersistenceFailure);
            Assert.Equal(MaterialAnalysisOutcome.NotRun, row.AnalysisOutcome);
            Assert.False(row.ApiRequestSent);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
        });

        // 2. Дубли внутри текущей партии с совпадающим коротким или 64-символьным не-hex SHA -> Unconfirmed (ProofMismatch) и 0 POST.
        var sameBatchTimeline = new List<string>();
        string shortShared = "short-sha";
        string nonHexShared = new string('z', 64);

        var sameBatchPreparer = new FakePreparer(path =>
        {
            string name = MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(path);
            return name.Contains("short", StringComparison.Ordinal)
                ? FakePreparer.OkPdf(name, shortShared)
                : FakePreparer.OkPdf(name, nonHexShared);
        });

        var sameBatchWorkflow = new MaterialAttachmentWorkflow(
            sameBatchPreparer,
            new FakeAttachmentStore(sameBatchTimeline),
            new FakePersistence(sameBatchTimeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(sameBatchTimeline),
            new MutableAiAccess(ApiSnapshot()));

        var sameBatchReport = await sameBatchWorkflow.ExecuteAsync(CreateRequest(
        [
            "/sha-dup/orig_short.pdf",
            "/sha-dup/copy_short.pdf",
            "/sha-dup/orig_nonhex.pdf",
            "/sha-dup/copy_nonhex.pdf"
        ]));

        AssertReportInvariants(sameBatchReport, expectedTotal: 4);
        Assert.Equal(MaterialAttachmentBatchStatus.Failed, sameBatchReport.Status);
        Assert.Equal(2, sameBatchReport.FailedCount);
        Assert.Equal(2, sameBatchReport.DuplicateCount);
        Assert.Equal(4, sameBatchReport.AnalysisNotRunCount);
        Assert.Equal(0, sameBatchReport.ApiPostCount);
        Assert.Equal(4, sameBatchReport.Issues.Count);
        Assert.DoesNotContain(sameBatchTimeline, entry => entry.StartsWith("analyze:", StringComparison.Ordinal));
        Assert.All(sameBatchReport.Rows, row =>
        {
            Assert.Equal(MaterialPersistenceState.Unconfirmed, row.PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.ProofMismatch, row.PersistenceFailure);
            Assert.Equal(MaterialAnalysisOutcome.NotRun, row.AnalysisOutcome);
            Assert.False(row.ApiRequestSent);
            Assert.Equal(MaterialRowAction.SaveAndApply, row.AvailableAction);
        });

        // 3. Положительный контроль: 64 ASCII-hex символа (смешанный регистр) подтверждают дубль без POST.
        const string validDupHex = "abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF0123456789";
        var okTimeline = new List<string>();
        var okStore = new FakeAttachmentStore(okTimeline, bindOverride: _ => new MaterialAttachmentBindResult(
            MaterialAttachmentBindOutcome.Duplicate,
            DocumentId: Guid.NewGuid(),
            VersionId: Guid.NewGuid(),
            ExistingDocumentSummary: "Сертификат №99",
            VerifiedPdfSha256: validDupHex));

        var okWorkflow = new MaterialAttachmentWorkflow(
            new FakePreparer(p => FakePreparer.OkPdf(MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(p), validDupHex)),
            okStore,
            new FakePersistence(okTimeline, MaterialWorkingSetSaveStatus.Saved),
            new FakeAnalyzer(okTimeline),
            new MutableAiAccess(ApiSnapshot()));

        var okReport = await okWorkflow.ExecuteAsync(CreateRequest(["/sha-dup/valid_dup.pdf"]));
        AssertReportInvariants(okReport, expectedTotal: 1);
        Assert.Equal(MaterialAttachmentBatchStatus.Completed, okReport.Status);
        Assert.Equal(1, okReport.DuplicateCount);
        Assert.Equal(0, okReport.ApiPostCount);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, okReport.Rows[0].PersistenceState);
        Assert.Equal(MaterialRowAction.ViewDuplicate, okReport.Rows[0].AvailableAction);
    }

    private sealed class MutableAiAccess(
        AiAccessSnapshot initial,
        Func<AiAccessSnapshot>? getSnapshotOverride = null,
        Func<AiAccessSnapshot, AiPurpose, bool>? isCurrentOverride = null) : IAiAccess
    {
        private AiAccessSnapshot _current = initial;
        public void Set(AiAccessSnapshot next) => Volatile.Write(ref _current, next);
        public AiAccessSnapshot GetSnapshot() =>
            getSnapshotOverride is not null ? getSnapshotOverride() : Volatile.Read(ref _current);
        public bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose)
        {
            if (isCurrentOverride is not null)
                return isCurrentOverride(snapshot, purpose);
            var current = GetSnapshot();
            return current.Allows(purpose) && current.MatchesRevision(snapshot);
        }
    }

    private sealed class FakePreparer(Func<string, MaterialPdfPreparationResult> factory) : IMaterialPdfPreparer
    {
        private int _created;
        private int _disposed;

        public int CreatedCount => Volatile.Read(ref _created);
        public int DisposedCount => Volatile.Read(ref _disposed);

        public Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = factory(sourcePath);
            if (result.IsSuccess && result.Prepared is { } inner)
            {
                Interlocked.Increment(ref _created);
                var tracked = new PreparedMaterialPdf(
                    inner.PdfPath,
                    inner.VersionFileName,
                    inner.OriginalName,
                    inner.SourceSha256,
                    inner.PdfSha256,
                    inner.PdfLength,
                    inner.PageCount,
                    inner.WasConverted,
                    inner.ConverterVersion,
                    () =>
                    {
                        try
                        {
                            inner.Dispose();
                        }
                        finally
                        {
                            Interlocked.Increment(ref _disposed);
                        }
                    });
                return Task.FromResult(MaterialPdfPreparationResult.Succeeded(tracked));
            }

            return Task.FromResult(result);
        }

        public static MaterialPdfPreparationResult OkPdf(string originalName, string sha, int pages = 1, Action? onDispose = null) =>
            MaterialPdfPreparationResult.Succeeded(new PreparedMaterialPdf(
                $"/temp-work/{Guid.NewGuid():N}.pdf",
                MaterialAttachmentSourceExtensions.NormalizePdfVersionName(originalName),
                originalName,
                sha,
                sha,
                pdfLength: 4096,
                pageCount: pages,
                wasConverted: false,
                onDispose: onDispose));

        public static MaterialPdfPreparationResult OkImage(string originalName, string sourceSha, string pdfSha) =>
            MaterialPdfPreparationResult.Succeeded(new PreparedMaterialPdf(
                $"/temp-work/{Guid.NewGuid():N}.pdf",
                MaterialAttachmentSourceExtensions.NormalizePdfVersionName(originalName),
                originalName,
                sourceSha,
                pdfSha,
                pdfLength: 8192,
                pageCount: 1,
                wasConverted: true,
                converterVersion: "pillow-13.0.0/pypdf-6.21.4"));
    }

    private sealed class FakeAttachmentStore(
        List<string> timeline,
        Func<PreparedMaterialPdf, MaterialAttachmentBindResult?>? bindOverride = null,
        Func<AttachmentRequest, bool>? targetContextOverride = null) : IMaterialAttachmentStore
    {
        private readonly Dictionary<string, (Guid DocId, Guid VerId, string Summary, string PdfSha)> _byPdfSha = new(StringComparer.OrdinalIgnoreCase);

        public bool TargetValid { get; set; } = true;

        public void SeedExisting(string pdfSha, string summary) =>
            _byPdfSha[pdfSha] = (Guid.NewGuid(), Guid.NewGuid(), summary, pdfSha);

        public bool IsTargetContextValid(AttachmentRequest request) =>
            targetContextOverride is not null ? targetContextOverride(request) : TargetValid;

        public Task<MaterialAttachmentBindResult> ImportAndAttachAsync(
            AttachmentRequest request,
            Guid batchId,
            Guid jobId,
            PreparedMaterialPdf prepared,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            timeline.Add($"import:{prepared.OriginalName}");

            if (bindOverride is not null && bindOverride(prepared) is { } overridden)
                return Task.FromResult(overridden);

            if (_byPdfSha.TryGetValue(prepared.PdfSha256, out var existing))
            {
                return Task.FromResult(new MaterialAttachmentBindResult(
                    MaterialAttachmentBindOutcome.Duplicate,
                    existing.DocId,
                    existing.VerId,
                    ExistingDocumentSummary: existing.Summary,
                    VerifiedPdfSha256: existing.PdfSha));
            }

            var docId = Guid.NewGuid();
            var verId = Guid.NewGuid();
            string pathPrefix = prepared.PdfSha256.Length >= 12 ? prepared.PdfSha256[..12] : prepared.PdfSha256;
            string managedPath = $"/managed-store/files/{pathPrefix}.pdf";
            _byPdfSha[prepared.PdfSha256] = (docId, verId, prepared.VersionFileName, prepared.PdfSha256);

            return Task.FromResult(new MaterialAttachmentBindResult(
                MaterialAttachmentBindOutcome.Attached,
                docId,
                verId,
                managedPath,
                BaselineFingerprint: "BASE-" + docId.ToString("N")[..8]));
        }
    }

    private sealed class FakePersistence(
        List<string> timeline,
        MaterialWorkingSetSaveStatus saveStatus,
        bool draftVerified = false,
        IReadOnlyList<string>? folderWarnings = null,
        Func<AttachmentRequest, IReadOnlyList<MaterialAttachedItem>, MaterialWorkingSetSaveResult>? saveHandler = null,
        Func<AttachmentRequest, IReadOnlyList<MaterialAttachedItem>, MaterialWorkingSetDraftResult>? draftHandler = null)
        : IMaterialWorkingSetPersistence
    {
        public int SaveCalls { get; private set; }
        public int DraftCalls { get; private set; }

        public Task<MaterialWorkingSetSaveResult> SaveWorkingSetAsync(
            AttachmentRequest request,
            IReadOnlyList<MaterialAttachedItem> attachedItems,
            CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            timeline.Add($"save:{attachedItems.Count}");
            if (saveHandler is not null)
                return Task.FromResult(saveHandler(request, attachedItems));

            var proofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>();
            bool hasFolderWarning = folderWarnings is { Count: > 0 };

            if (saveStatus is MaterialWorkingSetSaveStatus.Saved or MaterialWorkingSetSaveStatus.NoChanges)
            {
                foreach (var item in attachedItems)
                {
                    proofs[item.DocumentId] = new MaterialDocumentPersistenceProof(
                        item.DocumentId,
                        item.VersionId,
                        item.PdfSha256,
                        MaterialPersistenceState.ConfirmedSaved,
                        FolderCopyWarning: hasFolderWarning);
                }
            }

            return Task.FromResult(new MaterialWorkingSetSaveResult(
                saveStatus,
                proofs,
                folderWarnings,
                saveStatus == MaterialWorkingSetSaveStatus.Saved ? null : "Сохранение заблокировано."));
        }

        public Task<MaterialWorkingSetDraftResult> WriteVerifiedDraftAsync(
            AttachmentRequest request,
            IReadOnlyList<MaterialAttachedItem> attachedItems,
            CancellationToken cancellationToken = default)
        {
            DraftCalls++;
            timeline.Add($"draft:{attachedItems.Count}");
            if (draftHandler is not null)
                return Task.FromResult(draftHandler(request, attachedItems));

            var proofs = new Dictionary<Guid, MaterialDocumentPersistenceProof>();

            if (draftVerified)
            {
                foreach (var item in attachedItems)
                {
                    proofs[item.DocumentId] = new MaterialDocumentPersistenceProof(
                        item.DocumentId,
                        item.VersionId,
                        item.PdfSha256,
                        MaterialPersistenceState.ConfirmedDraft);
                }
            }

            return Task.FromResult(new MaterialWorkingSetDraftResult(
                draftVerified,
                draftVerified ? Guid.NewGuid() : null,
                draftVerified ? "stamp-1" : null,
                proofs,
                draftVerified ? null : "Черновик не прошёл проверку зависимостей."));
        }
    }

    private sealed class FakeAnalyzer(
        List<string> timeline,
        Action<MaterialDocumentAnalysisRequest>? onAnalyze = null,
        Func<MaterialDocumentAnalysisRequest, MaterialDocumentAnalysisResult>? resultFactory = null,
        Func<MaterialDocumentAnalysisRequest, CancellationToken, Task<MaterialDocumentAnalysisResult>>? asyncHandler = null)
        : IMaterialDocumentAnalyzer
    {
        public Task<MaterialDocumentAnalysisResult> AnalyzeAsync(
            MaterialDocumentAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.StartsWith("/managed-store/", request.ManagedPdfPath, StringComparison.Ordinal);
            timeline.Add($"analyze:{request.DocumentId}");
            onAnalyze?.Invoke(request);
            if (asyncHandler is not null)
                return asyncHandler(request, cancellationToken);
            if (resultFactory is not null)
                return Task.FromResult(resultFactory(request));

            return Task.FromResult(new MaterialDocumentAnalysisResult(
                MaterialAnalysisOutcome.Full,
                request.AllowApiForThisItem ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.Local,
                request.PersistenceState == MaterialPersistenceState.ConfirmedDraft
                    ? MaterialFieldsSaveOutcome.DeferredToDraft
                    : MaterialFieldsSaveOutcome.Saved,
                ApiRequestSent: request.AllowApiForThisItem));
        }
    }
}
