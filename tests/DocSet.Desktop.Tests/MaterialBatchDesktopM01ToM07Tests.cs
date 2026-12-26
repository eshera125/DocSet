using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using RecognitionTextBlock = DocSet.Application.Recognition.TextBlock;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

/// <summary>
/// Приёмочные Desktop-тесты M01–M07 (TZ_MATERIAL_BATCH_AND_UNIFIED_AI §§3.4–6, 7.2, 8):
/// единый координатор MaterialAttachmentWorkflow, подготовка PDF (IMaterialPdfPreparer),
/// политика IAiAccess, немодальная сводка N строк, устойчивость к ошибкам ввода/сохранения/конфликтам,
/// отмена/перезапуск 24/4/20/23, resume v1/v2 и ручная подготовка внешних изображений.
/// </summary>
public sealed class MaterialBatchDesktopM01ToM07Tests
{
    public enum TargetWorkspaceMode { Object, SharedLibrary, AllObjectDocuments }

    [Theory]
    [InlineData(TargetWorkspaceMode.Object)]
    [InlineData(TargetWorkspaceMode.SharedLibrary)]
    [InlineData(TargetWorkspaceMode.AllObjectDocuments)]
    public void M01_Mixed_inputs_produce_pdfs_8_rows_4_posts_and_repeat_sends_zero_across_modes(TargetWorkspaceMode mode) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, card, otherMaterial, otherCard) = SetupWorkspace(harness, mode);
            var data = harness.Acts.Data!;
            var store = EnableApi(harness.Root);

            string pdfFile = CreatePdf(harness.Root, "doc-1.pdf", "Product passport", "Document number: M01-1", "Date of issue: 05.04.2026");
            string jpgFile = CreateImage(harness.Root, "scan-2.jpg", jpeg: true, "Product passport", "Document number: M01-2", "Date of issue: 05.04.2026");
            string jpegFile = CreateImage(harness.Root, "scan-3.jpeg", jpeg: true, "Product passport", "Document number: M01-3", "Date of issue: 05.04.2026");
            string pngFile = CreateImage(harness.Root, "scan-4.png", jpeg: false, "Product passport", "Document number: M01-4", "Date of issue: 05.04.2026");
            string renamedJpgDup = Path.Combine(harness.Root, "scan-2-renamed.jpg");
            File.Copy(jpgFile, renamedJpgDup);
            string corruptPdf = Path.Combine(harness.Root, "corrupt.pdf");
            File.WriteAllText(corruptPdf, "%PDF-1.7\nbroken");
            string corruptPng = Path.Combine(harness.Root, "corrupt.png");
            File.WriteAllBytes(corruptPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01]);
            string missingPath = Path.Combine(harness.Root, "missing-8.pdf");

            using var handler = new SyntheticPassportHandler(pauseAt: 1);
            using var http = GuardedTransport(store, handler);
            var provider = new OpenRouterVisionProvider(http);

            string[] inputs = [pdfFile, jpgFile, jpegFile, pngFile, renamedJpgDup, corruptPdf, corruptPng, missingPath];
            var work = vm.AttachMaterialBatchAsync(inputs, store, provider);

            // Во время работы меняем выделенную строку — цель партии остаётся неизменной.
            await handler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (mode == TargetWorkspaceMode.SharedLibrary)
                vm.Library!.SelectRow(data.LibraryMaterials.RowOf(otherCard)!);
            else
                vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(otherMaterial)!);
            handler.Release.TrySetResult();

            var report = await work.WaitAsync(TimeSpan.FromSeconds(45));
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 8);
            Assert.Equal(4, report.SavedCount);
            Assert.Equal(1, report.DuplicateCount);
            Assert.Equal(3, report.FailedCount);
            Assert.Equal(4, report.ApiPostCount);
            Assert.Equal(4, handler.Calls);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.Equal(8, vm.LastAttachmentReportRows.Count);
            Assert.All(vm.LastAttachmentReportRows, row =>
            {
                Assert.DoesNotContain(harness.Root, row.FileDisplay, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(harness.Root, row.SafeReason, StringComparison.OrdinalIgnoreCase);
            });

            var targetDocs = mode == TargetWorkspaceMode.SharedLibrary ? card.Documents : material.Documents;
            Assert.Equal(4, targetDocs.Count);
            Assert.Empty(otherMaterial.Documents);
            Assert.Empty(otherCard.Documents);
            Assert.All(targetDocs, doc =>
            {
                Assert.EndsWith(".pdf", data.FileName(doc), StringComparison.OrdinalIgnoreCase);
                Assert.NotNull(doc.FileHash);
                Assert.True(File.Exists(data.FullPath(doc)));
            });

            // Возвращаемся на целевой материал и повторяем 4 годных входа: 4 дубля и 0 новых POST.
            if (mode == TargetWorkspaceMode.SharedLibrary)
                vm.Library!.SelectRow(data.LibraryMaterials.RowOf(card)!);
            else if (mode == TargetWorkspaceMode.AllObjectDocuments)
                vm.SelectDocumentByIdInActiveTable(targetDocs[0].Id);
            else
                vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);

            var repeat = await vm.AttachMaterialBatchAsync([pdfFile, jpgFile, jpegFile, pngFile], store, provider);
            Assert.NotNull(repeat);
            AssertReportInvariants(repeat, expectedTotal: 4);
            Assert.Equal(4, repeat.DuplicateCount);
            Assert.Equal(0, repeat.SavedCount);
            Assert.Equal(0, repeat.ApiPostCount);
            Assert.Equal(4, handler.Calls);
            Assert.Equal(4, targetDocs.Count);
            Assert.True(vm.IsAttachmentReportVisible);
        }));

    [Fact]
    public void M02_Reports_always_shown_for_valid_only_duplicates_only_errors_only_single_and_101_inputs() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var localStore = new CloudProfileStore(Path.Combine(harness.Root, "local-ai"));

            // 1) Одиночный файл: 1 строка в немодальной сводке без раскрытия таблицы по умолчанию.
            string onePdf = CreatePdf(harness.Root, "single.pdf", "Product passport", "Document number: S-1", "Date of issue: 05.04.2026");
            var singleReport = await vm.AttachFilesFromPickerAsync([onePdf], localStore);
            Assert.NotNull(singleReport);
            AssertReportInvariants(singleReport, expectedTotal: 1);
            Assert.Equal(1, singleReport.SavedCount);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.False(vm.IsAttachmentReportExpanded);
            Assert.Single(vm.LastAttachmentReportRows);

            // 2) Только годные без ошибок (Issues пуст, сводка всё равно видна).
            string p2 = CreatePdf(harness.Root, "valid-2.pdf", "Doc 2");
            string p3 = CreatePdf(harness.Root, "valid-3.pdf", "Doc 3");
            var validOnly = await vm.AttachMaterialBatchAsync([p2, p3], localStore);
            Assert.NotNull(validOnly);
            AssertReportInvariants(validOnly, expectedTotal: 2);
            Assert.Equal(2, validOnly.SavedCount);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.True(vm.IsAttachmentReportExpanded);

            // 3) Только дубли (0 ошибок, сводка показана).
            var dupsOnly = await vm.AttachMaterialBatchAsync([onePdf, p2, p3], localStore);
            Assert.NotNull(dupsOnly);
            AssertReportInvariants(dupsOnly, expectedTotal: 3);
            Assert.Equal(3, dupsOnly.DuplicateCount);
            Assert.Empty(dupsOnly.Issues);
            Assert.Equal(MaterialAttachmentBatchStatus.Completed, dupsOnly.Status);
            Assert.True(vm.IsAttachmentReportVisible);

            // 4) Только ошибки.
            string bad1 = Path.Combine(harness.Root, "bad-1.txt");
            File.WriteAllText(bad1, "not a pdf");
            string bad2 = Path.Combine(harness.Root, "bad-2.pdf");
            File.WriteAllText(bad2, "broken");
            var errorsOnly = await vm.AttachMaterialBatchAsync([bad1, bad2], localStore);
            Assert.NotNull(errorsOnly);
            AssertReportInvariants(errorsOnly, expectedTotal: 2);
            Assert.Equal(2, errorsOnly.FailedCount);
            Assert.Equal(MaterialAttachmentBatchStatus.Failed, errorsOnly.Status);
            Assert.True(vm.IsAttachmentReportVisible);

            // Скрытие и повторное открытие отчёта из истории.
            vm.DismissAttachmentReportCommand.Execute(null);
            Assert.False(vm.IsAttachmentReportVisible);
            Assert.True(vm.CanReopenAttachmentReport);
            vm.ReopenLastAttachmentReportCommand.Execute(null);
            Assert.True(vm.IsAttachmentReportVisible);

            // 5) 101 вход: автоматическое разбиение на 2 чанка без потери 101-го элемента.
            string dir101 = Directory.CreateDirectory(Path.Combine(harness.Root, "batch-101")).FullName;
            string[] paths101 = Enumerable.Range(1, 101)
                .Select(i => CreatePdf(dir101, $"item-{i:D3}.pdf", $"Synthetic item {i}"))
                .ToArray();
            var report101 = await vm.AttachMaterialBatchAsync(paths101, localStore);
            Assert.NotNull(report101);
            AssertReportInvariants(report101, expectedTotal: 101);
            Assert.Equal(2, report101.ChunkCount);
            Assert.Equal(101, report101.SavedCount);
            Assert.Equal(Enumerable.Range(1, 101), report101.Rows.Select(r => r.SequenceNumber));
            Assert.Equal("item-101.pdf", report101.Rows[^1].OriginalName);
            Assert.Equal(104, material.Documents.Count);
        }));

    [Fact]
    public void M04_AddDocumentWithFile_prepares_before_mutation_keeps_user_requisites_and_rejects_unsupported() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var localStore = new CloudProfileStore(Path.Combine(harness.Root, "local-ai"));

            // Добавление без файла сохраняется.
            vm.AddDocument(new MaterialDocument { Kind = "Паспорт", Number = "NO-FILE-1" }, null);
            Assert.Single(material.Documents);

            // Синхронный обход подготовки PDF запрещён.
            Assert.Throws<InvalidOperationException>(() =>
                vm.AddDocument(new MaterialDocument { Kind = "Паспорт" }, Path.Combine(harness.Root, "bypass.txt")));
            Assert.Single(material.Documents);

            // Неподдерживаемое расширение отклоняется до любой мутации каталога.
            string txtFile = Path.Combine(harness.Root, "notes.txt");
            File.WriteAllText(txtFile, "not a pdf");
            var rejected = await vm.AddDocumentWithFileAsync(
                new MaterialDocument { Kind = "Сертификат", Number = "TXT-1" }, txtFile, localStore);
            Assert.NotNull(rejected);
            Assert.Equal(MaterialAttachmentBatchStatus.Failed, rejected.Status);
            Assert.Single(material.Documents);

            // Добавление с изображением конвертирует его в PDF и сохраняет приоритет введённых реквизитов.
            string imgFile = CreateImage(harness.Root, "Лист.01.JPG", jpeg: true, "Product passport", "Document number: OCR-999");
            var requisites = new MaterialDocument
            {
                Kind = "Сертификат соответствия",
                Number = "РУЧНОЙ-77",
                Issuer = "Орган сертификации",
                Note = "Введено вручную"
            };
            var addedReport = await vm.AddDocumentWithFileAsync(requisites, imgFile, localStore);
            Assert.NotNull(addedReport);
            Assert.Equal(1, addedReport.SavedCount);
            Assert.Equal(2, material.Documents.Count);
            var addedDoc = material.Documents.Single(d => d.Number == "РУЧНОЙ-77");
            Assert.Equal("Сертификат соответствия", addedDoc.Kind);
            Assert.Equal("Орган сертификации", addedDoc.Issuer);
            Assert.Equal("Введено вручную", addedDoc.Note);
            Assert.EndsWith(".pdf", harness.Acts.Data!.FileName(addedDoc), StringComparison.OrdinalIgnoreCase);
            var versions = ((IVersionedDocumentFiles)harness.Acts.Session!.Files).Inventory(harness.Acts.Data.ObjectFolder!).Versions;
            Assert.Contains(versions, v => v.OriginalName == "Лист.01.pdf");
        }));

    [Fact]
    public void M05_Unrelated_act_error_writes_verified_draft_defers_fields_and_applies_after_save_without_new_post() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var store = EnableApi(harness.Root);
            Assert.True(harness.Acts.Save());

            // Создаём невалидный ввод в чужом разделе (Акты), блокирующий штатный Save.
            harness.Acts.AddRow();
            var actRow = Assert.Single(harness.Acts.Editor.Rows);
            Assert.True(actRow.TrySetCellText("Volume", "12,x", out _));
            Assert.Equal(MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked, harness.Acts.SaveWorkingSetForWorkflow());

            string pdf = CreatePdf(harness.Root, "draft-doc.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026");
            using var handler = new SyntheticPassportHandler();
            using var http = GuardedTransport(store, handler);
            var provider = new OpenRouterVisionProvider(http);

            var report = await vm.AttachMaterialBatchAsync([pdf], store, provider);
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 1);
            Assert.Equal(1, report.DraftCount);
            Assert.Equal(0, report.SavedCount);
            Assert.Equal(1, report.ApiPostCount);
            Assert.Equal(1, handler.Calls);
            Assert.Equal(MaterialFieldsSaveOutcome.DeferredToDraft, report.Rows[0].FieldsSaveOutcome);

            // Невалидный ввод в акте сохранён, в SQLite документ не записан, черновик проверен.
            Assert.Equal("12,x", actRow.GetCellText("Volume"));
            Assert.Empty(harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterial(material.Id)!.Documents);
            var writtenDraft = Assert.Single(harness.Acts.Session.ReadDrafts());
            Assert.NotNull(harness.Acts.Session.VerifyWrittenDraft(writtenDraft.Id, writtenDraft.Stamp));
            Assert.Contains(writtenDraft.Draft!.Content.Inputs, input => input.Text == "12,x");

            // Исправляем ошибку ввода, сохраняем (Ctrl+S) и применяем готовый результат с 0 новых POST.
            Assert.True(actRow.TrySetCellText("Volume", "10", out _));
            Assert.True(harness.Acts.Save());
            await vm.ResumeMaterialRecognitionAsync(store, provider);
            Assert.Equal(1, handler.Calls);
            var savedDoc = Assert.Single(harness.Acts.Session.Repository.LoadCatalog().ObjectMaterial(material.Id)!.Documents);
            Assert.Equal("UCH-42", savedDoc.Number);
        }));

    [Fact]
    public void M05_Library_revision_conflict_blocks_dispatch_with_zero_posts() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, _, card, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.SharedLibrary);
            var store = EnableApi(harness.Root);
            Assert.True(harness.Acts.Save());

            // Имитируем изменение общей библиотеки из другой сессии.
            var otherWorkspace = new FileSystemObjectWorkspace(harness.Root);
            var otherLib = otherWorkspace.OpenLibrary();
            otherLib.Save(new LibraryChanges([new Material { Name = "Чужая карточка" }], [], [], [], [], [], []));
            Assert.False(harness.Acts.Session!.Library.HasCurrentRevision());
            Assert.Equal(MaterialWorkingSetSaveStatus.RevisionConflict, harness.Acts.SaveWorkingSetForWorkflow());

            string pdf = CreatePdf(harness.Root, "conflict.pdf", "Product passport", "Document number: C-1");
            using var handler = new SyntheticPassportHandler();
            using var http = GuardedTransport(store, handler);
            var provider = new OpenRouterVisionProvider(http);

            var report = await vm.AttachMaterialBatchAsync([pdf], store, provider);
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 1);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, report.Rows[0].PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.RevisionConflict, report.Rows[0].PersistenceFailure);
            Assert.Equal(0, report.ApiPostCount);
            Assert.Equal(0, handler.Calls);
        }));

    [Fact]
    public void M06_Batch_24_pause_at_4th_cancel_reopen_resume_produces_24_attempts_20_resumed_23_filled_no_duplicates() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var store = EnableApi(harness.Root);
            string dir = Directory.CreateDirectory(Path.Combine(harness.Root, "m06-24")).FullName;
            string[] paths = Enumerable.Range(1, 24).Select(i =>
                CreatePdf(dir, $"p-{i:D2}.pdf", "Product passport", "Document number: UCH-42",
                    "Date of issue: 05.04.2026", $"Unique {i}")).ToArray();

            using var handler = new SyntheticPassportHandler(pauseAt: 4);
            using var http = GuardedTransport(store, handler);
            var work = vm.AttachMaterialBatchAsync(paths, store, new OpenRouterVisionProvider(http));

            await handler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(24, material.Documents.Count);
            Assert.Equal(24, harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterial(material.Id)!.Documents.Count);
            Assert.Equal(3, material.Documents.Count(d => d.Number == "UCH-42"));

            vm.CancelAutomaticRecognition();
            var report = await work.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 24);
            Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, report.Status);
            Assert.Equal(24, report.SavedCount);
            Assert.Equal(4, report.ApiPostCount);
            Assert.Equal(3, report.Rows.Count(r => r.FieldsSaveOutcome == MaterialFieldsSaveOutcome.Saved));
            Assert.Equal(MaterialAnalysisOutcome.Unknown, report.Rows[3].AnalysisOutcome);

            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            var resumed = harness.Shell.Materials;
            Attach(resumed.ObjectMaterials!);
            Attach(resumed.ObjectDocuments!);

            using var resumeHandler = new SyntheticPassportHandler();
            using var resumeHttp = GuardedTransport(store, resumeHandler);
            var resumeProvider = new OpenRouterVisionProvider(resumeHttp);
            await resumed.ResumeMaterialRecognitionAsync(store, resumeProvider);

            Assert.Equal(20, resumeHandler.Calls);
            Assert.Equal(24, store.Budget.Read().Charges.Count);
            var saved = harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterial(material.Id)!;
            Assert.Equal(24, saved.Documents.Count);
            Assert.Equal(23, saved.Documents.Count(d => d.Number == "UCH-42"));

            // Отчёт resume по checkpoint обновляет строки, статус и действия.
            Assert.NotNull(resumed.LastAttachmentReport);
            Assert.Equal(24, resumed.LastAttachmentReport!.TotalCount);
            Assert.Equal(24, resumed.LastAttachmentReport.SavedCount);
            Assert.Equal(24, resumed.LastAttachmentReportRows.Count);
            Assert.Equal(MaterialAttachmentBatchStatus.Warning, resumed.LastAttachmentReport.Status);
            Assert.Equal("Внимание", resumed.AttachmentReportStatusLabel);
            Assert.Equal(DocSet.Desktop.Controls.StatusTone.Warning, resumed.AttachmentReportTone);
            Assert.Contains("Всего: 24", resumed.AttachmentReportSummary);
            Assert.All(resumed.LastAttachmentReportRows,
                row => Assert.Equal(MaterialRowAction.OpenHistory, row.Row.AvailableAction));

            // Повторный resume не создаёт ни дублей документов, ни новых POST.
            await resumed.ResumeMaterialRecognitionAsync(store, resumeProvider);
            Assert.Equal(20, resumeHandler.Calls);
            Assert.Equal(24, harness.Acts.Session.Repository.LoadCatalog().ObjectMaterial(saved.Id)!.Documents.Count);
            Assert.Equal(24, resumed.LastAttachmentReport!.TotalCount);
            Assert.Equal(24, resumed.LastAttachmentReportRows.Count);
            Assert.Equal(MaterialAttachmentBatchStatus.Warning, resumed.LastAttachmentReport.Status);
        }));

    [Fact]
    public void M07_Resume_v1_and_v2_isolates_corrupt_manifests_and_backup_clears_api_access() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            var session = harness.Acts.Session!;
            var store = EnableApi(harness.Root);
            string queueDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
            var journal = new JsonRecognitionStore(queueDir);

            // Подготовим legacy v1-партию и повреждённый/неизвестный манифест рядом.
            string legacyPdf = CreatePdf(harness.Root, "legacy-v1.pdf", "Product passport", "Document number: LEG-1", "Date of issue: 05.04.2026");
            var legacyAttached = data.AttachRecognizableDocument(MaterialDocumentScope.Object, legacyPdf, session.Files.Hash(legacyPdf));
            Assert.True(harness.Acts.Save());
            var legacyTarget = new MaterialRecognitionTarget(Guid.NewGuid(), material.Id, legacyAttached.Document.Id,
                legacyAttached.Version!.Value, legacyAttached.Document.FileHash!, AttachedMaterialDocument.Fingerprint(legacyAttached.Document), "legacy-v1.pdf");
            var legacyBatch = new MaterialRecognitionBatch(Guid.NewGuid(), data.Catalog.Site.Id, session.Library.StoreId,
                DateTimeOffset.UtcNow, [legacyTarget], ContractVersion: 1, CloudConsentId: store.AutomaticConsentId);
            journal.SaveBatch(legacyBatch);
            journal.SaveCheckpoint(new(legacyTarget.JobId, MaterialRecognitionProgress.Pending));

            // Повреждённый JSON и неизвестная версия контракта.
            string corruptManifestPath = Path.Combine(queueDir, $"batch-{Guid.NewGuid():N}.json");
            File.WriteAllText(corruptManifestPath, "{ broken json");
            Guid unknownId = Guid.NewGuid();
            string unknownManifestPath = Path.Combine(queueDir, $"batch-{unknownId:N}.json");
            File.WriteAllText(unknownManifestPath, JsonSerializer.Serialize(legacyBatch with { Id = unknownId, ContractVersion = 99 }));

            using var handler = new SyntheticPassportHandler();
            using var http = GuardedTransport(store, handler);
            await vm.ResumeMaterialRecognitionAsync(store, new OpenRouterVisionProvider(http));

            // v1 возобновился локально (0 POST), битые манифесты изолированы и не перезаписаны.
            Assert.Equal(0, handler.Calls);
            Assert.Equal("{ broken json", File.ReadAllText(corruptManifestPath));
            Assert.Contains("\"ContractVersion\":99", File.ReadAllText(unknownManifestPath));
            Assert.Single(material.Documents);

            // Проверка backup/restore: восстановленная копия не переносит доступ к API.
            string v2Pdf1 = CreatePdf(harness.Root, "v2-1.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "V2-1");
            string v2Pdf2 = CreatePdf(harness.Root, "v2-2.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "V2-2");
            using var pauseHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var pauseHttp = GuardedTransport(store, pauseHandler);
            var batchWork = vm.AttachMaterialBatchAsync([v2Pdf1, v2Pdf2], store, new OpenRouterVisionProvider(pauseHttp));
            await pauseHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            await batchWork.WaitAsync(TimeSpan.FromSeconds(30));
            harness.Shell.CloseObjectCommand.Execute(null);

            using var external = new FeedbackStoreTests.TempDirectory();
            Directory.CreateDirectory(external.Root);
            string backupDir = Path.Combine(external.Root, "backup");
            string restoredDir = Path.Combine(external.Root, "restored");
            var backup = new WorkspaceBackup("fixture");
            backup.Create(harness.Root, backupDir);
            backup.Restore(backupDir, restoredDir);

            var restoredWorkspace = new FileSystemObjectWorkspace(restoredDir);
            var restoredLocation = Assert.Single(restoredWorkspace.ListObjects());
            var restoredActs = new ActsViewModel { SuppressDialogs = true };
            using var restoredShell = new ShellViewModel(restoredWorkspace, new DocSet.Documents.Aosr.AosrDocumentRenderer(), restoredActs);
            restoredShell.OpenObjectCommand.Execute(restoredLocation);
            using var afterRestoreHandler = new SyntheticPassportHandler();
            using var afterRestoreHttp = GuardedTransport(store, afterRestoreHandler);
            await restoredShell.Materials.ResumeMaterialRecognitionAsync(store, new OpenRouterVisionProvider(afterRestoreHttp));
            Assert.Equal(0, afterRestoreHandler.Calls);
        }));

    [Fact]
    public void Manual_source_store_persists_pdf_copy_detects_edits_tracks_dependencies_and_cleans_safely() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
            var history = new JsonRecognitionStore(recognitionDir);
            var sourceStore = new ManualRecognitionSourceStore(recognitionDir);
            var preparer = MaterialPdfPreparerFactory.CreateDefault();

            string imgPath = CreateImage(harness.Root, "Внешний скан.jpg", jpeg: true, "Product passport", "Number: EXT-1");
            var prepared1 = await sourceStore.PrepareAsync(imgPath, data.Catalog.Site.Id, material.Id, preparer);

            Assert.True(prepared1.WasConverted);
            Assert.False(prepared1.ReusedExistingCopy);
            Assert.EndsWith("Внешний скан.pdf", prepared1.WorkingPdfPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));
            Assert.Empty(material.Documents); // Никакой автопубликации в карточку!
            Assert.True(await sourceStore.VerifySourceUnchangedAsync(prepared1));

            // Сохраняем ручной результат по устойчивому пути; повторное открытие восстанавливает копию и результат.
            var manualResult = new RecognitionResult(
                Guid.NewGuid(),
                new RecognitionSource(prepared1.WorkingPdfPath, prepared1.VersionFileName, prepared1.PdfSha256,
                    new FileInfo(prepared1.WorkingPdfPath).Length),
                RecognizedKind.Passport,
                [new RecognizedPage(1, RecognitionProvider.LocalPdfText, [new RecognitionTextBlock("Product passport")])],
                [new RecognizedField(Requisite.Number, "EXT-1", ValueState.Found, Verification.FormatValid)],
                [], [], new RecognitionOptions(RecognitionMode.LocalOnly));
            history.SaveManualResult(data.Catalog.Site.Id, material.Id, manualResult);

            var prepared2 = await sourceStore.PrepareAsync(imgPath, data.Catalog.Site.Id, material.Id, preparer);
            Assert.True(prepared2.ReusedExistingCopy);
            Assert.Equal(prepared1.WorkingPdfPath, prepared2.WorkingPdfPath);
            Assert.Equal(prepared1.PdfSha256, prepared2.PdfSha256);
            var loaded = await history.ReadManualHistoryAsync(data.Catalog.Site.Id, material.Id, prepared2.WorkingPdfPath, default);
            Assert.Single(loaded);
            Assert.Equal(manualResult.Id, loaded[0].Result.Id);

            // CleanupUnused НЕ удаляет копию, пока на неё ссылается manual-*.json.
            var keepCleanup = sourceStore.CleanupUnused(history);
            Assert.Equal(0, keepCleanup.Removed);
            Assert.Equal(1, keepCleanup.Kept);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));

            // Изменение исходного изображения на диске инвалидирует проверку и создаёт новый слот.
            CreateImage(harness.Root, "Внешний скан.jpg", jpeg: true, "Product passport", "Number: EXT-2-CHANGED");
            Assert.False(await sourceStore.VerifySourceUnchangedAsync(prepared1));
            var preparedModified = await sourceStore.PrepareAsync(imgPath, data.Catalog.Site.Id, material.Id, preparer);
            Assert.NotEqual(prepared1.WorkingPdfPath, preparedModified.WorkingPdfPath);
            Assert.Empty(await history.ReadManualHistoryAsync(data.Catalog.Site.Id, material.Id, preparedModified.WorkingPdfPath, default));

            // Новая неподключённая копия безопасно удаляется при очистке, а подключённая сохраняется.
            using (File.OpenRead(preparedModified.WorkingPdfPath))
            {
                var blocked = sourceStore.CleanupUnused(history);
                Assert.Equal(0, blocked.Removed);
                Assert.Equal(1, blocked.Failed);
                Assert.True(File.Exists(preparedModified.WorkingPdfPath));
            }
            var cleanup = sourceStore.CleanupUnused(history);
            Assert.Equal(1, cleanup.Removed);
            Assert.Equal(1, cleanup.Kept);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));
            Assert.False(File.Exists(preparedModified.WorkingPdfPath));
        }));

    [Fact]
    public void MaterialsView_exposes_stable_automation_ids_for_attach_progress_cancel_summary_and_rows() => Sta(() =>
    {
        EnsureWpfResources();
        using var harness = new DesktopHarness();
        var (vm, _, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
        var view = new MaterialsView { DataContext = vm };

        string[] requiredIds =
        [
            "MaterialsAttachFilesButton",
            "MaterialsObjectDocsAttachFilesButton",
            "MaterialsLibraryAttachFilesButton",
            "MaterialsLibraryDocsAttachFilesButton",
            "MaterialAttachmentSummaryBar",
            "MaterialAttachmentDetailsToggle",
            "MaterialAttachmentDismissButton",
            "MaterialAttachmentStatusBadge",
            "MaterialAttachmentSummaryText",
            "MaterialAttachmentRowsGrid",
            "MaterialAttachmentResumeButton",
            "MaterialAttachmentCancelButton",
            "MaterialAttachmentReopenReportButton",
            "MaterialAttachmentProgressText",
        ];

        var toolbars = FindLogical<RecordGridView>(view).Select(grid => grid.ToolbarContent)
            .OfType<DependencyObject>().SelectMany(FindLogical<FrameworkElement>);
        var found = FindLogical<FrameworkElement>(view).Concat(toolbars)
            .Select(AutomationProperties.GetAutomationId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);

        foreach (string id in requiredIds)
            Assert.Contains(id, found);
    });

    [Fact]
    public void Single_and_batch_attachments_cannot_run_in_parallel() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var store = EnableApi(harness.Root);
            string pdf1 = CreatePdf(harness.Root, "par-1.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "P1");
            string pdf2 = CreatePdf(harness.Root, "par-2.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "P2");
            string pdf3 = CreatePdf(harness.Root, "par-3.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "P3");

            // A) Пока активна партия, одиночное прикрепление / замена заблокированы.
            using var batchHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var batchHttp = GuardedTransport(store, batchHandler);
            var batchProvider = new OpenRouterVisionProvider(batchHttp);
            var batchWork = vm.AttachMaterialBatchAsync([pdf1], store, batchProvider);
            try
            {
                await batchHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.True(vm.IsAttachingMaterialBatch);
                Assert.False(vm.CanAttachMaterialFile);
                Assert.False(vm.AttachFileCommand.CanExecute(null));
                Assert.Null(await vm.AttachAndRecognizeAsync(pdf2, profileStore: store, provider: batchProvider));
                Assert.Null(await vm.AttachFileFromDiskAsync(pdf2, profileStore: store));
            }
            finally
            {
                batchHandler.Release.TrySetResult();
            }

            var batchReport = await batchWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(batchReport);
            Assert.Equal(1, batchReport.SavedCount);
            Assert.Equal(1, batchHandler.Calls);
            Assert.Single(material.Documents);

            // B) Пока активно одиночное прикрепление, пакетное прикрепление и «Добавить документ» заблокированы.
            using var singleHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var singleHttp = GuardedTransport(store, singleHandler);
            var singleProvider = new OpenRouterVisionProvider(singleHttp);
            var singleWork = vm.AttachAndRecognizeAsync(pdf2, profileStore: store, provider: singleProvider);
            try
            {
                await singleHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.True(vm.IsAttachingMaterialBatch);
                Assert.False(vm.CanAttachMaterialFile);
                Assert.Null(await vm.AttachMaterialBatchAsync([pdf3], store, singleProvider));
                Assert.Null(await vm.AttachFilesFromPickerAsync([pdf3], store, singleProvider));
                Assert.Null(await vm.AddDocumentWithFileAsync(
                    new MaterialDocument { Kind = "Паспорт" }, pdf3, store, singleProvider));
            }
            finally
            {
                singleHandler.Release.TrySetResult();
            }

            var singleReport = await singleWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(singleReport);
            Assert.Equal(1, singleReport.SavedCount);
            Assert.Equal(1, singleHandler.Calls);
            Assert.False(vm.IsAttachingMaterialBatch);
            Assert.True(vm.CanAttachMaterialFile);
            Assert.Equal(2, material.Documents.Count);
        }));

    [Fact]
    public void AddDocumentWithFile_binds_to_captured_target_and_rolls_back_without_undoing_unrelated_edits() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, otherMaterial, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            var localStore = new CloudProfileStore(Path.Combine(harness.Root, "local-ai"));

            // A) Смена выделенной строки во время подготовки PDF не переносит создание документа на чужой материал.
            string pdfA = CreatePdf(harness.Root, "target-a.pdf", "Product passport", "Number: TARGET-A");
            var pausedPreparer = new PausedMaterialPdfPreparer(MaterialPdfPreparerFactory.CreateDefault());
            var addWork = vm.AddDocumentWithFileAsync(
                new MaterialDocument { Kind = "Паспорт", Number = "TARGET-A" },
                pdfA,
                localStore,
                preparer: pausedPreparer);
            try
            {
                await pausedPreparer.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(otherMaterial)!);
                Assert.Equal(otherMaterial.Id, data.CurrentObjectMaterial?.Id);
            }
            finally
            {
                pausedPreparer.Release.TrySetResult();
            }

            var addReport = await addWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(addReport);
            AssertReportInvariants(addReport, expectedTotal: 1);
            Assert.Equal(1, addReport.SavedCount);
            Assert.Single(material.Documents);
            Assert.Equal("TARGET-A", material.Documents[0].Number);
            Assert.Empty(otherMaterial.Documents);

            // B) Откат непривязанного документа удаляет только его и не отменяет чужую правку в общей истории сессии.
            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);
            string pdfRollback = CreatePdf(harness.Root, "rollback.pdf", "Product passport", "Number: RB-1");
            bool injected = false;
            void OnHistoryChanged(object? sender, EventArgs args)
            {
                if (injected || !string.Equals(data.ObjectDocuments.History.UndoDescription, "Добавление документа", StringComparison.Ordinal))
                    return;
                injected = true;
                vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(otherMaterial)!);
                data.ObjectMaterials.RowOf(otherMaterial)!["DisplayName"] = "Несвязанная правка";
                File.Delete(pdfRollback);
            }

            data.ObjectDocuments.History.Changed += OnHistoryChanged;
            MaterialAttachmentBatchReport? failedAdd;
            try
            {
                failedAdd = await vm.AddDocumentWithFileAsync(
                    new MaterialDocument { Kind = "Сертификат", Number = "RB-1" },
                    pdfRollback,
                    localStore);
            }
            finally
            {
                data.ObjectDocuments.History.Changed -= OnHistoryChanged;
            }

            Assert.True(injected);
            Assert.NotNull(failedAdd);
            AssertReportInvariants(failedAdd, expectedTotal: 1);
            Assert.Equal(1, failedAdd.FailedCount);
            Assert.Single(material.Documents);
            Assert.DoesNotContain(material.Documents, d => d.Number == "RB-1");
            Assert.Empty(otherMaterial.Documents);
            Assert.Equal("Несвязанная правка", otherMaterial.DisplayName);
        }));

    [Fact]
    public void AddDocumentWithFile_captures_ai_policy_before_pdf_preparation_and_blocks_unplanned_post() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var store = new CloudProfileStore(Path.Combine(harness.Root, "ai-local-start"));
            Assert.False(store.Access.GetSnapshot().Allows(AiPurpose.MaterialRecognition));

            string pdf = CreatePdf(harness.Root, "pinned-local.pdf", "Product passport", "Document number: PIN-1", "Date of issue: 05.04.2026");
            var pausedPreparer = new PausedMaterialPdfPreparer(MaterialPdfPreparerFactory.CreateDefault());
            var countingProvider = new CountingAutomaticVisionProvider();

            var work = vm.AddDocumentWithFileAsync(
                new MaterialDocument { Kind = "Паспорт", Number = "PIN-1" },
                pdf,
                store,
                provider: countingProvider,
                preparer: pausedPreparer);
            try
            {
                await pausedPreparer.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                // Включаем API во время подготовки PDF: ранее захваченный снимок LocalOnly должен запретить POST.
                var profile = new CloudProfile(Guid.NewGuid(), "LateEnabled", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
                store.Save(new(true, profile.Id, Profiles: [profile]), new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
                store.Activate(profile);
                Assert.True(store.Access.GetSnapshot().Allows(AiPurpose.MaterialRecognition));
            }
            finally
            {
                pausedPreparer.Release.TrySetResult();
            }

            var report = await work.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 1);
            Assert.Equal(1, report.SavedCount);
            Assert.Equal(0, report.ApiPostCount);
            Assert.Equal(0, countingProvider.Calls);
            Assert.False(report.PolicySnapshot.Allows(AiPurpose.MaterialRecognition));
            var doc = Assert.Single(material.Documents);
            Assert.Equal("PIN-1", doc.Number);
            Assert.EndsWith(".pdf", harness.Acts.Data!.FileName(doc), StringComparison.OrdinalIgnoreCase);
        }));

    [Fact]
    public void Manual_source_store_cleanup_preserves_corrupted_or_locked_slots() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (_, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
            var history = new JsonRecognitionStore(recognitionDir);
            var sourceStore = new ManualRecognitionSourceStore(recognitionDir);
            var preparer = MaterialPdfPreparerFactory.CreateDefault();

            string imgCorrupt = CreateImage(harness.Root, "corrupt-meta.jpg", jpeg: true, "Product passport", "Number: C-1");
            string imgMissing = CreateImage(harness.Root, "missing-meta.jpg", jpeg: true, "Product passport", "Number: C-2");
            string imgLocked = CreateImage(harness.Root, "locked-valid.jpg", jpeg: true, "Product passport", "Number: C-3");

            var pCorrupt = await sourceStore.PrepareAsync(imgCorrupt, data.Catalog.Site.Id, material.Id, preparer);
            var pMissing = await sourceStore.PrepareAsync(imgMissing, data.Catalog.Site.Id, material.Id, preparer);
            var pLocked = await sourceStore.PrepareAsync(imgLocked, data.Catalog.Site.Id, material.Id, preparer);

            string corruptMetaPath = Path.Combine(Path.GetDirectoryName(pCorrupt.WorkingPdfPath)!, "meta.json");
            File.WriteAllText(corruptMetaPath, "{ broken json");
            string missingMetaPath = Path.Combine(Path.GetDirectoryName(pMissing.WorkingPdfPath)!, "meta.json");
            File.Delete(missingMetaPath);

            using (var activeLease = history.TryOwnManualSource(data.Catalog.Site.Id, material.Id, pLocked.WorkingPdfPath))
            {
                Assert.NotNull(activeLease);
                var whileLocked = sourceStore.CleanupUnused(history);
                Assert.Equal(0, whileLocked.Removed);
                Assert.Equal(3, whileLocked.Kept);
                Assert.True(File.Exists(pCorrupt.WorkingPdfPath));
                Assert.True(File.Exists(pMissing.WorkingPdfPath));
                Assert.True(File.Exists(pLocked.WorkingPdfPath));
            }

            // После снятия блокировки валидный неиспользуемый слот удаляется, а слоты с битым/отсутствующим meta.json сохраняются.
            var afterUnlock = sourceStore.CleanupUnused(history);
            Assert.Equal(1, afterUnlock.Removed);
            Assert.Equal(2, afterUnlock.Kept);
            Assert.True(File.Exists(pCorrupt.WorkingPdfPath));
            Assert.True(File.Exists(pMissing.WorkingPdfPath));
            Assert.False(File.Exists(pLocked.WorkingPdfPath));
        }));

    [Fact]
    public void M05_Save_failure_marks_unconfirmed_sends_zero_posts_keeps_edits_and_resumes_after_save() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, otherMaterial, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            var store = EnableApi(harness.Root);
            Assert.True(harness.Acts.Save());

            data.ObjectMaterials.RowOf(otherMaterial)!["DisplayName"] = "Сохранить ввод";
            bool failSave = true;
            harness.Acts.CommitForSave = () =>
            {
                if (failSave) throw new IOException("Синтетический отказ записи");
            };
            Assert.Equal(MaterialWorkingSetSaveStatus.Failed, harness.Acts.SaveWorkingSetForWorkflow());

            string pdf = CreatePdf(harness.Root, "save-fail.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026");
            using var handler = new SyntheticPassportHandler();
            using var http = GuardedTransport(store, handler);
            var provider = new OpenRouterVisionProvider(http);

            var report = await vm.AttachMaterialBatchAsync([pdf], store, provider);
            Assert.NotNull(report);
            AssertReportInvariants(report, expectedTotal: 1);
            Assert.Equal(MaterialPersistenceState.Unconfirmed, report.Rows[0].PersistenceState);
            Assert.Equal(MaterialPersistenceFailureKind.SaveFailed, report.Rows[0].PersistenceFailure);
            Assert.Equal(0, report.ApiPostCount);
            Assert.Equal(0, handler.Calls);
            Assert.Empty(harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterial(material.Id)!.Documents);
            Assert.Empty(harness.Acts.Session.ReadDrafts());
            Assert.Equal("Сохранить ввод", otherMaterial.DisplayName);

            // До успешного сохранения resume также не отправляет POST.
            await vm.ResumeMaterialRecognitionAsync(store, provider);
            Assert.Equal(0, handler.Calls);

            // После устранения сбоя и штатного Save resume подтверждает оригинал и завершает анализ.
            failSave = false;
            Assert.True(harness.Acts.Save());
            await vm.ResumeMaterialRecognitionAsync(store, provider);
            Assert.Equal(1, handler.Calls);
            var savedDoc = Assert.Single(harness.Acts.Session.Repository.LoadCatalog().ObjectMaterial(material.Id)!.Documents);
            Assert.Equal("UCH-42", savedDoc.Number);
        }));

    [Fact]
    public void Manual_import_of_legacy_image_result_converts_to_pdf_without_post_and_keeps_receipt() => Sta(() =>
    {
        EnsureWpfResources();
        using var harness = new DesktopHarness();
        var (_, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
        var data = harness.Acts.Data!;
        var store = EnableApi(harness.Root);
        var activeProfile = store.ReadState().Settings.Profiles!.Single(p => p.Id == store.Snapshot.ProfileId);

        string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
        var history = new JsonRecognitionStore(recognitionDir);
        string legacyImg = CreateImage(harness.Root, "legacy-scan.jpg", jpeg: true, "Product passport", "Number: OLD-77");
        string imageSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(legacyImg)));

        var cloudOp = new CloudOperation(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddMinutes(-5),
            activeProfile.Provider,
            activeProfile.Model,
            CloudRecognitionMode.DirectVision,
            CloudRequisiteSchema.PromptVersion,
            PageCount: 1,
            Usage: null,
            Failure: null,
            Pending: false,
            Route: activeProfile.Endpoint,
            Output: activeProfile.Output,
            MaxOutputTokens: activeProfile.MaxOutputTokens,
            OperationId: Guid.NewGuid(),
            ProfileId: activeProfile.Id,
            SelectedPages: [1],
            KindHint: RecognizedKind.Passport,
            RequestedModel: activeProfile.Model,
            Dispatched: true);

        var legacyResult = new RecognitionResult(
            Guid.NewGuid(),
            new RecognitionSource(legacyImg, Path.GetFileName(legacyImg), imageSha256, new FileInfo(legacyImg).Length),
            RecognizedKind.Passport,
            [new RecognizedPage(1, RecognitionProvider.LocalOcr, [new RecognitionTextBlock("Product passport")])],
            [
                new RecognizedField(Requisite.Number, "OLD-77", ValueState.Found, Verification.FormatValid),
                new RecognizedField(Requisite.Date, "05.04.2026", ValueState.Found, Verification.FormatValid),
                new RecognizedField(Requisite.ValidFrom, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Expiration, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Manufacturer, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Product, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Model, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Standards, null, ValueState.NotFound, Verification.Review)
            ],
            [],
            [],
            new RecognitionOptions(RecognitionMode.LocalOnly),
            Cloud: cloudOp);
        history.SaveManualResult(data.Catalog.Site.Id, material.Id, legacyResult);

        string receiptFile = Assert.Single(Directory.GetFiles(recognitionDir, "manual-*.json"));
        byte[] receiptBytesBefore = File.ReadAllBytes(receiptFile);

        using var handler = new SyntheticPassportHandler();
        using var http = GuardedTransport(store, handler);
        var providers = CloudProfilesDialog.Providers(http);

        var owner = new Window { ShowInTaskbar = false, Width = 100, Height = 100 };
        owner.Show();
        Exception? failure = null;
        bool importRequested = false;
        var dispatcher = owner.Dispatcher;
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            try
            {
                var dialog = await ChildWindow(owner, "CloudRecognitionWindow");
                var reviewButton = Control<Button>(dialog, "CloudRecognitionReviewButton");
                await Until(() => reviewButton.IsEnabled);
                Assert.Equal(0, handler.Calls);

                _ = dispatcher.BeginInvoke(new Action(() => Click(reviewButton)));
                var reviewWindow = await ChildWindow(dialog, "RecognitionReviewWindow");
                var confirmedCheck = Control<CheckBox>(reviewWindow, "RecognitionReviewConfirmedCheck");
                var importButton = Control<Button>(reviewWindow, "RecognitionReviewImportButton");
                confirmedCheck.IsChecked = true;
                importRequested = true;
                Click(importButton);
            }
            catch (Exception error)
            {
                failure = error;
                owner.Close();
            }
        }));

        bool imported;
        try
        {
            imported = CloudRecognitionDialog.ShowDocument(owner, data, data.ObjectFolder!, legacyImg, material, store, providers);
            if (failure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (owner.IsVisible) owner.Close();
        }

        Assert.True(importRequested);
        Assert.True(imported);
        Assert.Equal(0, handler.Calls);
        var doc = Assert.Single(material.Documents);
        Assert.Equal("OLD-77", doc.Number);
        Assert.EndsWith(".pdf", data.FileName(doc), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(doc.FileHash);
        Assert.NotEqual(imageSha256, doc.FileHash, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(receiptBytesBefore, File.ReadAllBytes(receiptFile));

        static T Control<T>(Window window, string id) where T : FrameworkElement =>
            FindLogical<T>(window).Single(item => AutomationProperties.GetAutomationId(item) == id);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task Until(Func<bool> ready)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!ready()) await Task.Delay(20, timeout.Token);
        }
        static async Task<Window> ChildWindow(Window parent, string id)
        {
            Window? Find() => parent.OwnedWindows.Cast<Window>().SingleOrDefault(window =>
                window.IsLoaded && window.IsVisible && AutomationProperties.GetAutomationId(window) == id);
            await Until(() => Find() is not null);
            return Find()!;
        }
    });

    [Fact]
    public void Manual_source_store_persists_external_pdf_copy_survives_source_deletion_and_verifies_both_hashes() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (_, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
            var history = new JsonRecognitionStore(recognitionDir);
            var sourceStore = new ManualRecognitionSourceStore(recognitionDir);
            var preparer = MaterialPdfPreparerFactory.CreateDefault();

            string pdfPath = CreatePdf(harness.Root, "external-manual.pdf", "Product passport", "Number: EXT-PDF-1");
            var prepared1 = await sourceStore.PrepareAsync(pdfPath, data.Catalog.Site.Id, material.Id, preparer);

            Assert.False(prepared1.WasConverted);
            Assert.False(prepared1.ReusedExistingCopy);
            Assert.NotEqual(Path.GetFullPath(pdfPath), Path.GetFullPath(prepared1.WorkingPdfPath), StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith(Path.GetFullPath(sourceStore.RootDirectory), Path.GetFullPath(prepared1.WorkingPdfPath), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(prepared1.SourceSha256, prepared1.PdfSha256, StringComparer.OrdinalIgnoreCase);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));
            Assert.Empty(material.Documents);
            Assert.True(await sourceStore.VerifySourceUnchangedAsync(prepared1));

            // Повторное открытие переиспользует устойчивую копию внешнего PDF.
            var prepared2 = await sourceStore.PrepareAsync(pdfPath, data.Catalog.Site.Id, material.Id, preparer);
            Assert.True(prepared2.ReusedExistingCopy);
            Assert.False(prepared2.WasConverted);
            Assert.Equal(prepared1.WorkingPdfPath, prepared2.WorkingPdfPath);
            Assert.Equal(prepared1.PdfSha256, prepared2.PdfSha256);

            // Подмена рабочей копии PDF выявляется даже при неизменном исходнике (проверяются оба SHA).
            byte[] validWorkingBytes = File.ReadAllBytes(prepared1.WorkingPdfPath);
            File.WriteAllText(prepared1.WorkingPdfPath, "%PDF-1.7\ntampered");
            Assert.False(await sourceStore.VerifySourceUnchangedAsync(prepared1));
            File.WriteAllBytes(prepared1.WorkingPdfPath, validWorkingBytes);
            Assert.True(await sourceStore.VerifySourceUnchangedAsync(prepared1));

            // Сохраняем ручной результат; после удаления внешнего PDF устойчивая копия и результат доступны для восстановления.
            var manualResult = new RecognitionResult(
                Guid.NewGuid(),
                new RecognitionSource(prepared1.WorkingPdfPath, prepared1.VersionFileName, prepared1.PdfSha256,
                    new FileInfo(prepared1.WorkingPdfPath).Length),
                RecognizedKind.Passport,
                [new RecognizedPage(1, RecognitionProvider.LocalPdfText, [new RecognitionTextBlock("Product passport")])],
                [new RecognizedField(Requisite.Number, "EXT-PDF-1", ValueState.Found, Verification.FormatValid)],
                [], [], new RecognitionOptions(RecognitionMode.LocalOnly));
            history.SaveManualResult(data.Catalog.Site.Id, material.Id, manualResult);

            File.Delete(pdfPath);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));
            var loadedAfterDelete = await history.ReadManualHistoryAsync(data.Catalog.Site.Id, material.Id, prepared1.WorkingPdfPath, default);
            Assert.Single(loadedAfterDelete);
            Assert.Equal(manualResult.Id, loadedAfterDelete[0].Result.Id);

            var keepCleanup = sourceStore.CleanupUnused(history);
            Assert.Equal(0, keepCleanup.Removed);
            Assert.Equal(1, keepCleanup.Kept);
            Assert.True(File.Exists(prepared1.WorkingPdfPath));
            Assert.False(await sourceStore.VerifySourceUnchangedAsync(prepared1));
        }));

    [Fact]
    public void Local_queue_prepared_image_and_review_reject_apply_when_original_image_changed() => Sta(() =>
    {
        EnsureWpfResources();
        using var harness = new DesktopHarness();
        var (_, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
        var data = harness.Acts.Data!;
        string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
        var queueStore = new JsonRecognitionStore(recognitionDir);
        var manualSources = new ManualRecognitionSourceStore(recognitionDir);
        var preparer = MaterialPdfPreparerFactory.CreateDefault();
        var images = new WindowsPageImages();
        var rules = new RequisiteRules();

        string queueImg = CreateImage(harness.Root, "queue-scan.jpg", jpeg: true, "Product passport", "Number: Q-11");
        var prepared = Task.Run(() => manualSources.PrepareAsync(queueImg, data.Catalog.Site.Id, null, preparer)).GetAwaiter().GetResult();
        Assert.True(prepared.WasConverted);
        Assert.True(File.Exists(prepared.WorkingPdfPath));

        var verifyBefore = Task.Run(() => manualSources.VerifyWorkingPdfForApplyAsync(
            prepared.WorkingPdfPath, prepared.PdfSha256, data.Catalog.Site.Id, material.Id)).GetAwaiter().GetResult();
        Assert.Equal(ManualWorkingSourceStatus.Verified, verifyBefore.Status);

        Guid jobId = Guid.NewGuid();
        var readyResult = new RecognitionResult(
            jobId,
            new RecognitionSource(prepared.WorkingPdfPath, prepared.VersionFileName, prepared.PdfSha256,
                new FileInfo(prepared.WorkingPdfPath).Length),
            RecognizedKind.Passport,
            [new RecognizedPage(1, RecognitionProvider.LocalOcr, [new RecognitionTextBlock("Product passport")])],
            [
                new RecognizedField(Requisite.Number, "Q-11", ValueState.Found, Verification.FormatValid),
                new RecognizedField(Requisite.Date, "05.04.2026", ValueState.Found, Verification.FormatValid),
                new RecognizedField(Requisite.ValidFrom, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Expiration, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Manufacturer, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Product, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Model, null, ValueState.NotFound, Verification.Review),
                new RecognizedField(Requisite.Standards, null, ValueState.NotFound, Verification.Review)
            ],
            [],
            [],
            new RecognitionOptions(RecognitionMode.LocalOnly));

        queueStore.Save(new RecognitionJob(
            jobId,
            prepared.WorkingPdfPath,
            new RecognitionOptions(RecognitionMode.LocalOnly),
            RecognitionJobState.Ready,
            Result: readyResult,
            Sha256: prepared.PdfSha256,
            ContractVersion: 1,
            CreatedAt: DateTimeOffset.UtcNow,
            Attempts: 1,
            ObjectId: data.Catalog.Site.Id));

        // Изменяем исходный JPG после подготовки рабочего PDF в локальной очереди.
        CreateImage(harness.Root, "queue-scan.jpg", jpeg: true, "Product passport", "Number: Q-11-MODIFIED");
        var verifyAfter = Task.Run(() => manualSources.VerifyWorkingPdfForApplyAsync(
            prepared.WorkingPdfPath, prepared.PdfSha256, data.Catalog.Site.Id, material.Id)).GetAwaiter().GetResult();
        Assert.Equal(ManualWorkingSourceStatus.Invalid, verifyAfter.Status);

        // 1) RecognitionDialog блокирует переход к Review при изменении исходного изображения.
        var localAiStore = new CloudProfileStore(Path.Combine(harness.Root, "local-queue-ai"));
        var owner = new Window { ShowInTaskbar = false, Width = 100, Height = 100 };
        owner.Show();
        try
        {
            Exception? queueFailure = null;
            bool queueChecked = false;
            var dispatcher = owner.Dispatcher;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                try
                {
                    var dialog = await ChildWindow(owner, "RecognitionWorkspaceWindow");
                    var grid = Control<DataGrid>(dialog, "RecognitionQueueGrid");
                    var importBtn = Control<Button>(dialog, "RecognitionImportButton");
                    var statusText = Control<System.Windows.Controls.TextBlock>(dialog, "RecognitionStatusText");
                    await Until(() => grid.Items.Count == 1 && grid.SelectedItem is not null);
                    Click(importBtn);
                    await Until(() => statusText.Text.Contains("изменился", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(dialog.OwnedWindows.Cast<Window>(),
                        w => AutomationProperties.GetAutomationId(w) == "RecognitionReviewWindow");
                    queueChecked = true;
                    dialog.Close();
                }
                catch (Exception ex)
                {
                    queueFailure = ex;
                    owner.Close();
                }
            }));

            bool dialogChanged = RecognitionDialog.Show(owner, data, harness.Shell, localAiStore, _ => [], null, preparer);
            if (queueFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(queueFailure).Throw();
            Assert.True(queueChecked);
            Assert.False(dialogChanged);
            Assert.Empty(material.Documents);

            // 2) Непосредственный RecognitionReviewDialog также сверяет SHA исходника через meta.json и блокирует импорт.
            Exception? reviewFailure = null;
            bool reviewChecked = false;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                try
                {
                    var reviewWindow = await ChildWindow(owner, "RecognitionReviewWindow");
                    var confirmedCheck = Control<CheckBox>(reviewWindow, "RecognitionReviewConfirmedCheck");
                    var importButton = Control<Button>(reviewWindow, "RecognitionReviewImportButton");
                    var statusText = Control<System.Windows.Controls.TextBlock>(reviewWindow, "RecognitionReviewStatusText");
                    confirmedCheck.IsChecked = true;
                    Click(importButton);
                    await Until(() => statusText.Text.Contains("изменился", StringComparison.OrdinalIgnoreCase) && confirmedCheck.IsEnabled);
                    Assert.Empty(material.Documents);
                    reviewChecked = true;
                    reviewWindow.Close();
                }
                catch (Exception ex)
                {
                    reviewFailure = ex;
                    owner.Close();
                }
            }));

            bool reviewImported = RecognitionReviewDialog.Show(owner, data, queueStore, images, rules,
                new ProposedPageGroup([readyResult], "", false), material, preparer: preparer);
            if (reviewFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(reviewFailure).Throw();
            Assert.True(reviewChecked);
            Assert.False(reviewImported);
            Assert.Empty(material.Documents);
        }
        finally
        {
            if (owner.IsVisible) owner.Close();
        }

        static T Control<T>(Window window, string id) where T : FrameworkElement =>
            FindLogical<T>(window).Single(item => AutomationProperties.GetAutomationId(item) == id);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task Until(Func<bool> ready)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!ready()) await Task.Delay(20, timeout.Token);
        }
        static async Task<Window> ChildWindow(Window parent, string id)
        {
            Window? Find() => parent.OwnedWindows.Cast<Window>().SingleOrDefault(window =>
                window.IsLoaded && window.IsVisible && AutomationProperties.GetAutomationId(window) == id);
            await Until(() => Find() is not null);
            return Find()!;
        }
    });

    [Fact]
    public void AddDocumentWithFile_cancelled_during_preparation_publishes_single_cancelled_row_for_return_and_exception() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var localStore = new CloudProfileStore(Path.Combine(harness.Root, "cancel-add-ai"));
            string pdfPath = CreatePdf(harness.Root, "cancel-add.pdf", "Product passport", "Number: C-1");

            // 1) Ветвь возврата MaterialPdfPreparationFailureKind.Cancelled без выброса исключения.
            var returningPreparer = new CancelledReturningMaterialPdfPreparer();
            var returnWork = vm.AddDocumentWithFileAsync(
                new MaterialDocument { Kind = "Паспорт", Number = "C-1" },
                pdfPath,
                localStore,
                preparer: returningPreparer);
            await returningPreparer.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            returningPreparer.Release.TrySetResult();

            var returnedReport = await returnWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(returnedReport);
            AssertReportInvariants(returnedReport, expectedTotal: 1);
            Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, returnedReport.Status);
            Assert.Equal(1, returnedReport.CancelledOrNotStartedCount);
            Assert.Equal(1, returnedReport.AnalysisCancelledCount);
            Assert.Equal(MaterialImportOutcome.CancelledOrNotStarted, returnedReport.Rows[0].ImportOutcome);
            Assert.Equal(MaterialAnalysisOutcome.Cancelled, returnedReport.Rows[0].AnalysisOutcome);
            Assert.Equal(MaterialPdfPreparationFailureKind.Cancelled, returnedReport.Rows[0].PreparationFailure);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.Single(vm.LastAttachmentReportRows);
            Assert.Empty(material.Documents);
            Assert.False(vm.IsAttachingMaterialBatch);

            // 2) Ветвь catch (OperationCanceledException) при отмене подготовки.
            var throwingPreparer = new PausedMaterialPdfPreparer(MaterialPdfPreparerFactory.CreateDefault());
            var throwWork = vm.AddDocumentWithFileAsync(
                new MaterialDocument { Kind = "Паспорт", Number = "C-2" },
                pdfPath,
                localStore,
                preparer: throwingPreparer);
            await throwingPreparer.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();

            var caughtReport = await throwWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(caughtReport);
            AssertReportInvariants(caughtReport, expectedTotal: 1);
            Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, caughtReport.Status);
            Assert.Equal(1, caughtReport.CancelledOrNotStartedCount);
            Assert.Equal(1, caughtReport.AnalysisCancelledCount);
            Assert.Equal(MaterialImportOutcome.CancelledOrNotStarted, caughtReport.Rows[0].ImportOutcome);
            Assert.Equal(MaterialAnalysisOutcome.Cancelled, caughtReport.Rows[0].AnalysisOutcome);
            Assert.Equal(MaterialPdfPreparationFailureKind.Cancelled, caughtReport.Rows[0].PreparationFailure);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.Single(vm.LastAttachmentReportRows);
            Assert.Equal(2, vm.AttachmentReportHistory.Count);
            Assert.Empty(material.Documents);
            Assert.False(vm.IsAttachingMaterialBatch);
        }));

    [Fact]
    public void RetryAnalysis_row_action_resumes_only_selected_job_without_touching_sibling_jobs_other_batches_or_library() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            EnsureWpfResources();
            using var harness = new DesktopHarness();
            var (vm, material, card, otherMaterial, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            var store = EnableApi(harness.Root);

            string libPdf1 = CreatePdf(harness.Root, "lib-1.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "L1");
            string libPdf2 = CreatePdf(harness.Root, "lib-2.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "L2");
            string otherPdf1 = CreatePdf(harness.Root, "other-1.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "O1");
            string otherPdf2 = CreatePdf(harness.Root, "other-2.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "O2");
            string p1 = CreatePdf(harness.Root, "target-1.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "T1");
            string p2 = CreatePdf(harness.Root, "target-2.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "T2");
            string p3 = CreatePdf(harness.Root, "target-3.pdf", "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", "T3");

            // 1) Незавершённая партия в общей библиотеке.
            vm.IsLibraryMode = true;
            vm.Library!.SelectRow(data.LibraryMaterials.RowOf(card)!);
            using var libHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var libHttp = GuardedTransport(store, libHandler);
            var libWork = vm.AttachMaterialBatchAsync([libPdf1, libPdf2], store, new OpenRouterVisionProvider(libHttp));
            await libHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            var libReport = await libWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(libReport);
            Assert.Equal(MaterialRowAction.RetryAnalysis, libReport.Rows[1].AvailableAction);
            Guid libJob2 = libReport.Rows[1].JobId!.Value;
            Guid libDoc2Id = libReport.Rows[1].DocumentId!.Value;

            // 2) Незавершённая партия на другом материале объекта.
            vm.IsLibraryMode = false;
            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(otherMaterial)!);
            using var otherHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var otherHttp = GuardedTransport(store, otherHandler);
            var otherWork = vm.AttachMaterialBatchAsync([otherPdf1, otherPdf2], store, new OpenRouterVisionProvider(otherHttp));
            await otherHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            var otherReport = await otherWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(otherReport);
            Assert.Equal(MaterialRowAction.RetryAnalysis, otherReport.Rows[1].AvailableAction);
            Guid otherJob2 = otherReport.Rows[1].JobId!.Value;
            Guid otherDoc2Id = otherReport.Rows[1].DocumentId!.Value;

            // 3) Целевая партия с двумя ожидающими строками (p2 и p3) в одном материале.
            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);
            using var targetHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var targetHttp = GuardedTransport(store, targetHandler);
            var targetWork = vm.AttachMaterialBatchAsync([p1, p2, p3], store, new OpenRouterVisionProvider(targetHttp));
            await targetHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            var targetReport = await targetWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(targetReport);
            AssertReportInvariants(targetReport, expectedTotal: 3);
            Assert.Equal(MaterialRowAction.RetryAnalysis, targetReport.Rows[1].AvailableAction);
            Assert.Equal(MaterialRowAction.RetryAnalysis, targetReport.Rows[2].AvailableAction);
            Guid job2 = targetReport.Rows[1].JobId!.Value;
            Guid job3 = targetReport.Rows[2].JobId!.Value;
            Guid doc2Id = targetReport.Rows[1].DocumentId!.Value;
            Guid doc3Id = targetReport.Rows[2].DocumentId!.Value;

            // Действие строки «Повторить анализ» на p2 должно обработать ТОЛЬКО job2.
            var view = new MaterialsView { DataContext = vm };
            var row2Vm = vm.LastAttachmentReportRows[1];
            Assert.Equal(job2, row2Vm.Row.JobId);
            Assert.Equal(targetReport.BatchId, row2Vm.BatchId);

            using var retryHandler = new SyntheticPassportHandler();
            using var retryHttp = GuardedTransport(store, retryHandler);
            var retryProvider = new OpenRouterVisionProvider(retryHttp);
            await view.ExecuteAttachmentReportRowActionAsync(row2Vm, profileStore: store, provider: retryProvider);

            Assert.Equal(3, vm.LastAttachmentReportRows.Count);
            Assert.True(vm.IsAttachmentReportExpanded);
            Assert.Equal(MaterialRowAction.OpenHistory, vm.LastAttachmentReportRows[1].Row.AvailableAction);
            Assert.Equal(MaterialRowAction.RetryAnalysis, vm.LastAttachmentReportRows[2].Row.AvailableAction);
            Assert.Equal(1, retryHandler.Calls);
            Assert.Equal("UCH-42", material.Documents.Single(d => d.Id == doc2Id).Number);
            Assert.Equal("", material.Documents.Single(d => d.Id == doc3Id).Number);
            Assert.Equal("", otherMaterial.Documents.Single(d => d.Id == otherDoc2Id).Number);
            Assert.Equal("", card.Documents.Single(d => d.Id == libDoc2Id).Number);

            var objJournal = new JsonRecognitionStore(Path.Combine(data.ObjectFolder!, ".docset", "recognition"));
            var libJournal = new JsonRecognitionStore(Path.Combine(data.LibraryFolder!, ".docset", "recognition"));
            Assert.Equal(MaterialRecognitionProgress.Finished, objJournal.ReadCheckpoint(job2).Progress);
            Assert.Equal(MaterialRecognitionProgress.Pending, objJournal.ReadCheckpoint(job3).Progress);
            Assert.Equal(MaterialRecognitionProgress.Pending, objJournal.ReadCheckpoint(otherJob2).Progress);
            Assert.Equal(MaterialRecognitionProgress.Pending, libJournal.ReadCheckpoint(libJob2).Progress);

            // Общее возобновление без JobId продолжает оставшиеся 3 ожидающих задания.
            await vm.ResumeMaterialRecognitionAsync(store, retryProvider);
            Assert.Equal(4, retryHandler.Calls);
            Assert.Equal("UCH-42", material.Documents.Single(d => d.Id == doc3Id).Number);
            Assert.Equal("UCH-42", otherMaterial.Documents.Single(d => d.Id == otherDoc2Id).Number);
            Assert.Equal("UCH-42", card.Documents.Single(d => d.Id == libDoc2Id).Number);
        }));

    [Fact]
    public void Attachment_row_actions_switch_to_row_target_and_restore_selection_by_id() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            EnsureWpfResources();
            using var harness = new DesktopHarness();
            var (vm, material, _, otherMaterial, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;
            var localStore = new CloudProfileStore(Path.Combine(harness.Root, "row-action-ai"));

            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);
            vm.AddDocument(new MaterialDocument { Kind = "Паспорт", Number = "OWN-1" }, null);
            Guid ownDocId = vm.ObjectDocuments!.Current!.Id;

            vm.ObjectMaterials.SelectRow(data.ObjectMaterials.RowOf(otherMaterial)!);
            vm.AddDocument(new MaterialDocument { Kind = "Сертификат", Number = "OTHER-1" }, null);
            Guid otherDocId = vm.ObjectDocuments!.Current!.Id;

            vm.ObjectMaterials.SelectRow(data.ObjectMaterials.RowOf(material)!);
            vm.SelectDocumentByIdInActiveTable(ownDocId);
            Assert.Equal(material.Id, data.CurrentObjectMaterial?.Id);
            Assert.Equal(ownDocId, vm.ObjectDocuments!.Current?.Id);

            // «История»: переключается на материал и документ строки, затем возвращает исходное выделение.
            var historyRow = PublishRowReport(vm, data, MaterialDocumentScope.Object, otherMaterial.Id,
                otherDocId, MaterialRowAction.OpenHistory);
            var view = new MaterialsView { DataContext = vm };
            var window = new Window { Content = view, ShowInTaskbar = false, Width = 320, Height = 200 };
            window.Show();
            try
            {
                bool observed = false;
                Exception? observerError = null;
                var dispatcher = view.Dispatcher;
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
                {
                    try
                    {
                        Window? historyWindow = null;
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        while ((historyWindow = window.OwnedWindows.Cast<Window>().SingleOrDefault(candidate =>
                                   candidate.IsLoaded && candidate.IsVisible &&
                                   AutomationProperties.GetAutomationId(candidate) == "AutomaticRecognitionHistoryWindow")) is null)
                            await Task.Delay(20, timeout.Token);
                        Assert.Equal(otherMaterial.Id, data.CurrentObjectMaterial?.Id);
                        Assert.Equal(otherDocId, vm.ObjectDocuments!.Current?.Id);
                        observed = true;
                        historyWindow!.Close();
                    }
                    catch (Exception error)
                    {
                        observerError = error;
                        window.Close();
                    }
                }));

                await view.ExecuteAttachmentReportRowActionAsync(historyRow);
                if (observerError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(observerError).Throw();
                Assert.True(observed);
                Assert.Equal(material.Id, data.CurrentObjectMaterial?.Id);
                Assert.Same(material, vm.ObjectMaterials!.Current);
                Assert.Equal(ownDocId, vm.ObjectDocuments!.Current?.Id);
            }
            finally
            {
                if (window.IsVisible) window.Close();
            }

            // «Повторить»: цель строки удерживается до завершения асинхронного прикрепления и затем восстанавливается.
            var preparationRow = PublishRowReport(vm, data, MaterialDocumentScope.Object, otherMaterial.Id,
                null, MaterialRowAction.RetryPreparation);
            string retryPdf = CreatePdf(harness.Root, "retry-prep.pdf", "Product passport", "Document number: RP-1");
            var pausedPreparer = new PausedMaterialPdfPreparer(MaterialPdfPreparerFactory.CreateDefault());
            Guid? pickerTarget = null;
            view.PickAttachmentFiles = () =>
            {
                pickerTarget = data.CurrentObjectMaterial?.Id;
                return [retryPdf];
            };
            var retryWork = view.ExecuteAttachmentReportRowActionAsync(
                preparationRow, profileStore: localStore, preparer: pausedPreparer);
            await pausedPreparer.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.ObjectMaterials.SelectRow(data.ObjectMaterials.RowOf(material)!);
            pausedPreparer.Release.TrySetResult();
            await retryWork.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(otherMaterial.Id, vm.LastAttachmentReport?.MaterialId);
            Assert.Equal(2, otherMaterial.Documents.Count);
            Assert.Single(material.Documents);
            Assert.Equal(otherMaterial.Id, pickerTarget);
            Assert.Equal(material.Id, data.CurrentObjectMaterial?.Id);
            Assert.Same(material, vm.ObjectMaterials!.Current);
            Assert.Equal(ownDocId, vm.ObjectDocuments!.Current?.Id);
        }));

    [Fact]
    public void Attachment_row_action_ignores_foreign_target_guids_and_keeps_selection() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, otherMaterial, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var data = harness.Acts.Data!;

            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);
            vm.AddDocument(new MaterialDocument { Kind = "Паспорт", Number = "OWN-1" }, null);
            Guid ownDocId = vm.ObjectDocuments!.Current!.Id;

            var view = new MaterialsView { DataContext = vm };
            bool pickerCalled = false;
            Guid? pickerMaterialId = null;
            Guid? pickerDocumentId = null;
            view.PickAttachmentFiles = () =>
            {
                pickerCalled = true;
                pickerMaterialId = data.CurrentObjectMaterial?.Id;
                pickerDocumentId = vm.ObjectDocuments!.Current?.Id;
                return [];
            };

            // Чужой материал: переключение игнорируется, выделение не меняется.
            var foreignMaterialRow = PublishRowReport(vm, data, MaterialDocumentScope.Object,
                Guid.NewGuid(), Guid.NewGuid(), MaterialRowAction.RetryPreparation);
            await view.ExecuteAttachmentReportRowActionAsync(foreignMaterialRow);
            Assert.False(pickerCalled);
            Assert.Null(pickerMaterialId);
            Assert.Equal(material.Id, data.CurrentObjectMaterial?.Id);
            Assert.Equal(ownDocId, vm.ObjectDocuments!.Current?.Id);

            // Чужой документ не разрешает ни повторную подготовку, ни открытие истории.
            pickerCalled = false;
            pickerMaterialId = null;
            pickerDocumentId = null;
            var foreignDocumentRow = PublishRowReport(vm, data, MaterialDocumentScope.Object,
                otherMaterial.Id, Guid.NewGuid(), MaterialRowAction.RetryPreparation);
            await view.ExecuteAttachmentReportRowActionAsync(foreignDocumentRow);
            await view.ExecuteAttachmentReportRowActionAsync(PublishRowReport(vm, data, MaterialDocumentScope.Object,
                otherMaterial.Id, ownDocId, MaterialRowAction.OpenHistory));
            Assert.False(pickerCalled);
            Assert.Null(pickerMaterialId);
            Assert.Null(pickerDocumentId);
            Assert.Equal(material.Id, data.CurrentObjectMaterial?.Id);
            Assert.Equal(ownDocId, vm.ObjectDocuments!.Current?.Id);
        }));

    [Fact]
    public void Resume_cancelled_mid_flow_publishes_terminal_cancelled_report_with_rows() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material, _, _, _) = SetupWorkspace(harness, TargetWorkspaceMode.Object);
            var store = EnableApi(harness.Root);
            string dir = Directory.CreateDirectory(Path.Combine(harness.Root, "resume-cancel")).FullName;
            string[] paths = Enumerable.Range(1, 2).Select(i =>
                CreatePdf(dir, $"rc-{i}.pdf", "Product passport", "Document number: UCH-42",
                    "Date of issue: 05.04.2026", $"Cancel {i}")).ToArray();

            using var handler = new SyntheticPassportHandler(pauseAt: 1);
            using var http = GuardedTransport(store, handler);
            var work = vm.AttachMaterialBatchAsync(paths, store, new OpenRouterVisionProvider(http));
            await handler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            var first = await work.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(first);
            Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, first.Status);
            Assert.Equal(2, material.Documents.Count);

            using var resumeHandler = new SyntheticPassportHandler(pauseAt: 1);
            using var resumeHttp = GuardedTransport(store, resumeHandler);
            var resumeWork = vm.ResumeMaterialRecognitionAsync(store, new OpenRouterVisionProvider(resumeHttp));
            await resumeHandler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            vm.CancelAutomaticRecognition();
            await resumeWork.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.NotNull(vm.LastAttachmentReport);
            Assert.Equal(MaterialAttachmentBatchStatus.Cancelled, vm.LastAttachmentReport!.Status);
            Assert.Equal("Отменено", vm.AttachmentReportStatusLabel);
            Assert.Equal(DocSet.Desktop.Controls.StatusTone.Neutral, vm.AttachmentReportTone);
            Assert.Equal(2, vm.LastAttachmentReport.Rows.Count);
            Assert.Equal(2, vm.LastAttachmentReportRows.Count);
            Assert.Equal(2, vm.LastAttachmentReport.SavedCount);
            Assert.All(vm.LastAttachmentReportRows,
                row => Assert.Equal(MaterialRowAction.OpenHistory, row.Row.AvailableAction));
            Assert.Equal(2, material.Documents.Count);
        }));

    private static MaterialAttachmentReportRowViewModel PublishRowReport(
        MaterialsViewModel vm,
        ObjectData data,
        MaterialDocumentScope scope,
        Guid materialId,
        Guid? documentId,
        MaterialRowAction action)
    {
        var row = new MaterialAttachmentRowReport(
            SequenceNumber: 1,
            ChunkIndex: 1,
            JobId: null,
            OriginalName: "scan.pdf",
            PdfVersionName: null,
            SourceSha256: null,
            PdfSha256: null,
            WasConverted: false,
            PageCount: 1,
            DocumentId: documentId,
            VersionId: null,
            Stage: MaterialAttachmentStage.Completed,
            ImportOutcome: action == MaterialRowAction.RetryPreparation
                ? MaterialImportOutcome.Failed
                : MaterialImportOutcome.Saved,
            PersistenceState: MaterialPersistenceState.ConfirmedSaved,
            AnalysisChannel: MaterialAnalysisChannel.None,
            AnalysisOutcome: action == MaterialRowAction.RetryPreparation
                ? MaterialAnalysisOutcome.NotRun
                : MaterialAnalysisOutcome.Full,
            FieldsSaveOutcome: MaterialFieldsSaveOutcome.NotApplicable,
            ApiRequestSent: false,
            HasFolderProjectionWarning: false,
            PreparationFailure: MaterialPdfPreparationFailureKind.None,
            SafeReason: null,
            AvailableAction: action);
        var report = new MaterialAttachmentBatchReport(
            Guid.NewGuid(), Guid.NewGuid(), data.Catalog.Site.Id, Guid.NewGuid(),
            scope, materialId, AiAccessSnapshot.LocalOnly(),
            MaterialAttachmentBatchStatus.Completed, 1, [row], [], false, null);
        vm.PublishAttachmentReport(report, expandDetails: true);
        return vm.LastAttachmentReportRows.Single();
    }

    private static void AssertReportInvariants(MaterialAttachmentBatchReport report, int expectedTotal)
    {
        Assert.Equal(expectedTotal, report.TotalCount);
        Assert.Equal(expectedTotal, report.Rows.Count);
        Assert.Equal(expectedTotal,
            report.SavedCount + report.DraftCount + report.DuplicateCount + report.FailedCount + report.CancelledOrNotStartedCount);
        Assert.Equal(expectedTotal,
            report.AnalysisFullCount + report.AnalysisPartialCount + report.AnalysisNeedsReviewCount +
            report.AnalysisErrorCount + report.AnalysisCancelledCount + report.AnalysisUnknownCount + report.AnalysisNotRunCount);
        Assert.True(report.AlwaysShowReport);
    }

    private static (MaterialsViewModel Vm, ObjectMaterial Material, Material Card, ObjectMaterial OtherMaterial, Material OtherCard)
        SetupWorkspace(DesktopHarness harness, TargetWorkspaceMode mode)
    {
        harness.Shell.CreateObject("Учебный объект M01", "Адрес");
        var vm = harness.Shell.Materials;
        Attach(vm.ObjectMaterials!);
        Attach(vm.ObjectDocuments!);
        Attach(vm.Library!);
        Attach(vm.CardDocuments!);
        var data = harness.Acts.Data!;
        var material = data.ObjectMaterials.Add(new ObjectMaterial
            { ObjectId = data.Catalog.Site.Id, DisplayName = "Материал А" }).Item;
        var otherMaterial = data.ObjectMaterials.Add(new ObjectMaterial
            { ObjectId = data.Catalog.Site.Id, DisplayName = "Материал Б" }).Item;
        var card = data.CreateCard("Карточка А");
        var otherCard = data.CreateCard("Карточка Б");
        vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material)!);
        vm.Library!.SelectRow(data.LibraryMaterials.RowOf(card)!);

        if (mode == TargetWorkspaceMode.SharedLibrary)
        {
            vm.IsLibraryMode = true;
            vm.Library.SelectRow(data.LibraryMaterials.RowOf(card)!);
        }
        else if (mode == TargetWorkspaceMode.AllObjectDocuments)
        {
            vm.IsAllDocumentsMode = true;
            Attach(vm.AllObjectDocuments!);
        }

        return (vm, material, card, otherMaterial, otherCard);
    }

    private static CloudProfileStore EnableApi(string root)
    {
        var store = new CloudProfileStore(Path.Combine(root, "ai"));
        var profile = new CloudProfile(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
        store.Save(new(true, profile.Id, Profiles: [profile]), new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
        store.Activate(profile);
        return store;
    }

    private static CloudVisionHttp GuardedTransport(CloudProfileStore store, HttpMessageHandler handler) =>
        store.Ai.CreateProviderManagedTransport(store.Snapshot, AiPurpose.MaterialRecognition, handler,
            capture: false, disposeHandler: true);

    private static string CreatePdf(string root, string fileName, params string[] lines)
    {
        string path = Path.Combine(root, fileName);
        using var pdf = new PdfDocumentBuilder();
        var page = pdf.AddPage(PageSize.A4);
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        for (int i = 0; i < lines.Length; i++)
            page.AddText(lines[i], i == 0 ? 22 : 16, new PdfPoint(40, 760 - 40 * i), font);
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private static string CreateImage(string root, string fileName, bool jpeg, params string[] lines)
    {
        string path = Path.Combine(root, fileName);
        const int width = 420, height = 560;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            var typeface = new Typeface("Arial");
            for (int i = 0; i < lines.Length; i++)
            {
                var ft = new FormattedText(lines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, i == 0 ? 20 : 14, Brushes.Black, 1.0);
                dc.DrawText(ft, new Point(24, 30 + i * 32));
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static void RunOnDispatcher(Func<Task> action)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var task = action();
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static void EnsureWpfResources()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.MergedDictionaries.Count == 0)
        {
            foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                });
            }
        }
    }

    private static IEnumerable<T> FindLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object? child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            if (dep is T match) yield return match;
            foreach (var nested in FindLogical<T>(dep)) yield return nested;
        }
    }

    private sealed class SyntheticPassportHandler(int? pauseAt = null) : HttpMessageHandler
    {
        private const string Body = """
            {"type":"passport","type_source":{"page":1,"quote":"Product passport"},
             "number":{"page":1,"quote":"Document number: UCH-42","value":"UCH-42","meaning":"document"},
             "date":{"page":1,"quote":"Date of issue: 05.04.2026","value":"2026-04-05","meaning":"issue"},
             "valid_from":null,"expiration":null,"ambiguous":false}
            """;

        public int Calls { get; private set; }
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls == pauseAt)
            {
                Paused.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    id = $"gen-m01-{Calls}",
                    choices = new[] { new { finish_reason = "stop", message = new { content = Body } } }
                })
            };
        }
    }

    private sealed class PausedMaterialPdfPreparer(IMaterialPdfPreparer inner) : IMaterialPdfPreparer
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await inner.PrepareAsync(sourcePath, cancellationToken);
        }
    }

    private sealed class CancelledReturningMaterialPdfPreparer : IMaterialPdfPreparer
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.ConfigureAwait(false);
            return MaterialPdfPreparationResult.Failed(
                MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(sourcePath),
                MaterialPdfPreparationFailureKind.Cancelled,
                "Подготовка файла отменена.");
        }
    }

    private sealed class CountingAutomaticVisionProvider : IAutomaticVisionProvider
    {
        public int Calls { get; private set; }
        public CloudProviderKind Kind => CloudProviderKind.OpenRouter;

        public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Unplanned cloud call.");
        }

        public Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Unplanned cloud call.");
        }
    }
}
