using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Pdf;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

public sealed class AutomaticMaterialRecognitionTests
{
    [Fact]
    public void Damaged_pdf_cannot_replace_a_saved_original() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var profile = new CloudProfileStore(harness.Root);
            string source = CreatePdf(harness.Root);
            await vm.AttachAndRecognizeAsync(source, profileStore: profile);
            var document = Assert.Single(material.Documents);
            var data = harness.Acts.Data!;
            var before = data.CaptureRecognitionOriginal(document)!;
            string damaged = Path.Combine(harness.Root, "повреждённый.pdf");
            File.WriteAllText(damaged, "%PDF-1.7\nIncomplete test file");

            await vm.AttachFileFromDiskAsync(damaged, document, profile);

            var after = data.CaptureRecognitionOriginal(document)!;
            Assert.Equal(before.Version, after.Version);
            Assert.Equal(before.Baseline.FileHash, after.Baseline.FileHash);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(after.Path));
            Assert.False(harness.Acts.HasUnsavedChanges);
            Assert.Contains("исходный файл", vm.Message);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttachingPdfUsesTheExistingSaveBoundaryOrPreauthorizesRecognition(bool automaticRecognitionEnabled) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var profileStore = automaticRecognitionEnabled ? Enable(harness.Root) : new CloudProfileStore(harness.Root);
            var data = harness.Acts.Data!;
            var session = harness.Acts.Session!;
            int confirmations = 0;
            vm.ConfirmAction = _ => { confirmations++; return false; };
            var mock = new PausedProvider();
            mock.Release.TrySetResult();
            string source = CreatePdf(harness.Root);
            await vm.AttachAndRecognizeAsync(source, profileStore: profileStore, provider: mock);

            var document = Assert.Single(material.Documents);
            Assert.Equal(0, confirmations);
            Assert.False(harness.Acts.HasUnsavedChanges);
            Assert.Equal(automaticRecognitionEnabled ? 1 : 0, mock.Calls);
            var access = session.LocateMaterialFolder(false, material.Id, data, document.Id);
            Assert.Equal(MaterialFolderAccessState.Ready, access.State);
            Assert.Equal(Path.GetFileName(source), Path.GetFileName(access.Path));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(access.Path!));
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pdf_batch_keeps_its_material_and_saves_valid_originals_before_recognition(bool library) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var data = harness.Acts.Data!;
            var card = data.CreateCard("Учебная карточка");
            var nextCard = data.CreateCard("Другая карточка");
            var nextMaterial = Assert.Single(data.AddObjectMaterialsFromText("Другой материал"));
            if (library)
            {
                Attach(vm.Library!);
                Attach(vm.CardDocuments!);
                vm.IsLibraryMode = true;
                vm.Library!.SelectRow(data.LibraryMaterials.RowOf(card));
            }
            string first = CreatePdf(harness.Root);
            string secondDir = Directory.CreateDirectory(Path.Combine(harness.Root, "second")).FullName;
            string second = CreatePdf(secondDir, "Product passport", "Document number: UCH-42",
                "Date of issue: 05.04.2026", "Test series B");
            string damaged = Path.Combine(harness.Root, "damaged.pdf");
            File.WriteAllText(damaged, "%PDF-1.7\nIncomplete test file");
            string duplicate = Path.Combine(harness.Root, "other name.pdf");
            File.Copy(first, duplicate);
            var provider = new PausedProvider();
            var profile = Enable(harness.Root);
            vm.ConfirmAction = _ => throw new InvalidOperationException("The active profile already permits this batch.");
            var work = vm.AttachMaterialBatchAsync([first, damaged, second, duplicate], profile, provider);
            if (library) vm.Library!.SelectRow(data.LibraryMaterials.RowOf(nextCard));
            else vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(nextMaterial));
            var documents = library ? card.Documents : material.Documents;
            try
            {
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(25));
                Assert.Equal(2, documents.Count);
                Assert.False(harness.Acts.HasUnsavedChanges);
                Assert.Contains("/4", vm.BatchProgress);
                Assert.Empty(nextCard.Documents);
                Assert.Empty(nextMaterial.Documents);
            }
            finally
            {
                provider.Release.TrySetResult();
            }
            var result = await work.WaitAsync(TimeSpan.FromSeconds(25));
            Assert.NotNull(result);
            Assert.Equal(4, result.Rows.Count);
            Assert.Equal(2, result.SavedCount);
            Assert.Equal(1, result.DuplicateCount);
            Assert.Equal(1, result.FailedCount);
            Assert.Equal(2, result.ApiPostCount);
            Assert.True(vm.IsAttachmentReportVisible);
            Assert.Equal(4, vm.LastAttachmentReportRows.Count);
            Assert.Contains("damaged.pdf", Assert.Single(result.Issues));
            Assert.Contains("Дубликатов: 1", result.Summary);
            Assert.All(documents, document =>
            {
                Assert.Equal("Паспорт", document.Kind);
                Assert.Equal("UCH-42", document.Number);
                Assert.NotNull(data.CaptureRecognitionOriginal(document)!.Version);
            });
            if (library) vm.Library!.SelectRow(data.LibraryMaterials.RowOf(card));
            else vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material));
            Assert.Contains("Дубликатов: 2", (await vm.AttachMaterialBatchAsync([first, second], profile, provider))!.Summary);
            Assert.Equal(2, provider.Calls);

            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            data = harness.Acts.Data!;
            var restored = library ? data.Catalog.Material(card.Id)!.Documents : data.Catalog.ObjectMaterial(material.Id)!.Documents;
            Assert.Equal(2, restored.Count);
            Assert.All(restored, document => Assert.EndsWith(" — Паспорт — UCH-42.pdf", data.FileName(document)));
        }));

    [Theory]
    [InlineData("certificate", "", null)]
    [InlineData("certificate", "expiration", "Не заполнена дата окончания действия.")]
    [InlineData("certificate", "date", "Не заполнена дата регистрации, выдачи или начала действия.")]
    [InlineData("declaration", "number", "Не заполнен регистрационный номер.")]
    [InlineData("declaration", "number,expiration", "Не заполнены: регистрационный номер, дата окончания действия.")]
    [InlineData("certificate", "indefinite", null)]
    [InlineData("certificate", "not_applicable", null)]
    [InlineData("certificate", "not_stated", "Не заполнена дата окончания действия.")]
    public void Attachment_checks_document_completeness_and_grid_edits_recompute_it_after_restart(
        string kind, string scenario, string? expected) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            bool declaration = kind == "declaration";
            string title = declaration ? "Declaration of Conformity" : "Certificate of Conformity";
            string number = declaration ? "RU D-RU.AB03.B.00438/26" : "RU C-RU.AB03.B.00438/26";
            string numberQuote = $"Registration number: {number}";
            const string issued = "Date of issue: 05.04.2026";
            string expires = scenario switch
            {
                "indefinite" => "Valid indefinitely",
                "not_applicable" => "Validity: not applicable",
                "not_stated" => "Validity: not stated",
                _ => "Valid until: 05.04.2029"
            };
            var response = JsonSerializer.Serialize(new
            {
                type = kind, type_source = new { page = 1, quote = title },
                number = scenario.Contains("number", StringComparison.Ordinal) ? null :
                    new { page = 1, value = number, quote = numberQuote, meaning = "registration" },
                date = scenario == "date" ? null : new { page = 1, value = "2026-04-05", quote = issued, meaning = "issue" },
                valid_from = (object?)null,
                expiration = scenario switch
                {
                    "expiration" or "number,expiration" => null,
                    "indefinite" or "not_applicable" => (object)new { page = 1, quote = expires, state = "not_applicable" },
                    "not_stated" => new { page = 1, quote = expires, state = "not_stated" },
                    _ => new { page = 1, value = "2029-04-05", quote = expires, meaning = "expiration" }
                },
                ambiguous = false
            });
            var provider = new PausedProvider(response);
            provider.Release.TrySetResult();
            var profile = Enable(harness.Root);
            string source = CreatePdf(harness.Root, title, numberQuote, issued, expires);
            await vm.AttachAndRecognizeAsync(source, profileStore: profile, provider: provider);
            var document = Assert.Single(material.Documents);
            var data = harness.Acts.Data!;
            Assert.Equal(declaration ? "Декларация о соответствии" : "Сертификат соответствия", document.Kind);
            Assert.Equal(expected, document.CompletenessWarning);
            Assert.Equal(expected is not null, document.NeedsAttention);
            Assert.Null(document.Dates.ValidFrom);
            Assert.Equal(scenario == "date", document.Dates.DocumentDate is null);
            Assert.Equal(scenario.Contains("number", StringComparison.Ordinal), document.Number.Length == 0);
            if (scenario == "indefinite") Assert.Equal(DocumentDateState.Indefinite, document.Dates.ValidUntil?.State);
            if (scenario == "not_applicable") Assert.Equal(DocumentDateState.NotApplicable, document.Dates.ValidUntil?.State);
            if (expected is not null) Assert.Equal("Требует внимания", data.MaterialStatus(material));
            var entry = Assert.Single(vm.ReadAutomaticHistory());
            Assert.Equal(RecognitionTechnicalResult.Received, entry.TechnicalResult);
            Assert.Equal(expected is null ? RecognitionRequisitesState.Filled : RecognitionRequisitesState.Partial, entry.RequisitesState);
            Assert.Equal([1], entry.Pages);
            Assert.Equal(1, provider.Calls);
            await vm.AttachAndRecognizeAsync(source, profileStore: profile, provider: provider);
            Assert.Same(document, Assert.Single(material.Documents));
            Assert.Equal(1, provider.Calls);

            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            vm = harness.Shell.Materials;
            data = harness.Acts.Data!;
            var reopened = Assert.Single(data.Catalog.ObjectMaterials);
            var restored = Assert.Single(reopened.Documents);
            Assert.Equal(expected, restored.CompletenessWarning);
            Assert.Equal(expected is not null, restored.NeedsAttention);
            Assert.False(restored.HasAttentionMark);
            if (expected is null) return;
            Attach(vm.ObjectMaterials!);
            Attach(vm.ObjectDocuments!);
            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(reopened)!);
            var row = data.ObjectDocuments.RowOf(restored)!;
            Assert.Equal(expected, row["CompletenessWarning"]);
            if (scenario == "number,expiration")
            {
                row["AttentionNote"] = "Запросить читаемую печать";
                row["Attention"] = "! Требует внимания";
            }
            if (restored.Number.Length == 0) row["Number"] = number;
            if (restored.Dates.DocumentDate is null) row["Date"] = "05.04.2026";
            if (restored.Dates.ValidUntil?.Value is null) row["ValidUntil"] = "05.04.2029";
            Assert.Null(restored.CompletenessWarning);
            Assert.Equal("", row["CompletenessWarning"]);
            Assert.Equal(scenario == "number,expiration", restored.NeedsAttention);
            if (restored.NeedsAttention) Assert.Equal("Запросить читаемую печать", restored.AttentionReason);
            Assert.Equal(1, provider.Calls);
            Assert.True(harness.Acts.Save());
            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            var corrected = Assert.Single(Assert.Single(harness.Acts.Data!.Catalog.ObjectMaterials).Documents);
            Assert.Null(corrected.CompletenessWarning);
            Assert.Equal(scenario == "number,expiration", corrected.NeedsAttention);
        }));

    [Fact]
    public void Two_grid_dates_preserve_distinct_slots_and_manual_values_on_replay() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            const string title = "Certificate of Conformity";
            const string number = "RU C-RU.AB03.B.00438/26";
            const string numberQuote = "Registration number: " + number;
            const string fromQuote = "Valid from: 09.08.2023";
            const string endQuote = "Valid until: 08.08.2026";
            var provider = new PausedProvider(JsonSerializer.Serialize(new
            {
                type = "certificate", type_source = new { page = 1, quote = title },
                number = new { page = 1, quote = numberQuote, value = number, meaning = "registration" },
                date = (object?)null,
                valid_from = new { page = 1, quote = fromQuote, value = "2023-08-09", meaning = "valid_from" },
                expiration = new { page = 1, quote = endQuote, value = "2026-08-08", meaning = "expiration" },
                ambiguous = false
            }));
            provider.Release.TrySetResult();
            await vm.AttachAndRecognizeAsync(CreatePdf(harness.Root, title, numberQuote, fromQuote, endQuote),
                profileStore: Enable(harness.Root), provider: provider);

            var document = Assert.Single(material.Documents);
            var table = vm.ObjectDocuments!.Table;
            var row = table.RowOf(document)!;
            Assert.False(table.Columns.TryGet("ValidFrom", out _));
            Assert.Equal("Дата документа / с", table.Columns.Get("Date")!.Header);
            Assert.Equal("09.08.2023", row["Date"]);
            Assert.Equal("08.08.2026", row["ValidUntil"]);
            Assert.Null(document.Dates.DocumentDate);
            Assert.Null(document.CompletenessWarning);
            Assert.Equal(AutomaticRecognitionStatus.Recognized, Assert.Single(vm.ReadAutomaticHistory()).Status);

            row["Date"] = "08.2023";
            row["ValidUntil"] = "2027";
            Assert.Equal(new MaterialDateValue(2023, 8), document.Dates.ValidFrom?.Value);
            Assert.Null(document.Dates.DocumentDate);
            var data = harness.Acts.Data!;
            data.EditMaterialDocumentDates(document, document.Dates.WithDate(MaterialDateSlot.Document,
                new(new(2023, 8, 1), DocumentDateMeaning.Issue)));
            Assert.Equal("01.08.2023", row["Date"]);
            Assert.True(table.History.Undo());
            Assert.Equal("08.2023", row["Date"]);
            Assert.True(table.History.Redo());
            Assert.True(harness.Acts.Save());
            await vm.ApplySavedAutomaticRecognitionAsync();
            Assert.Equal(1, provider.Calls);
            Assert.Equal(new MaterialDateValue(2023, 8, 1), document.Dates.DocumentDate?.Value);
            Assert.Equal(new MaterialDateValue(2023, 8), document.Dates.ValidFrom?.Value);
            Assert.Equal(new MaterialDateValue(2027), document.Dates.ValidUntil?.Value);
        }));

    [Fact]
    public void Unreadable_source_is_journaled_before_creating_a_card_or_sending() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider();
            string missing = Path.Combine(harness.Root, "missing.pdf");
            await vm.AttachAndRecognizeAsync(missing, profileStore: Enable(harness.Root), provider: mock);
            Assert.Empty(material.Documents);
            Assert.Equal(0, mock.Calls);
            Assert.Contains("Не удалось прочитать исходный файл", vm.Message);
            var directory = Path.Combine(harness.Acts.Data!.ObjectFolder!, ".docset", "recognition");
            string json = File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "attachment-*.json")));
            using var log = JsonDocument.Parse(json);
            Assert.Equal("ReadSource", log.RootElement.GetProperty("Stage").GetString());
            Assert.Equal("FileNotFoundException", log.RootElement.GetProperty("Error").GetString());
            Assert.DoesNotContain("missing.pdf", json);
        }));

    [Fact]
    public void Attach_persists_original_and_recognition_before_manual_undo_and_restart() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var source = CreatePdf(harness.Root);
            var store = Enable(harness.Root);
            var mock = new PausedProvider();
            var work = vm.AttachAndRecognizeAsync(source, profileStore: store, provider: mock);
            await mock.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            Assert.Equal("", doc.Number);
            Assert.NotNull(doc.FilePath);
            Assert.False(harness.Acts.HasUnsavedChanges);
            Assert.Equal("Завод", material.LocalManufacturer);
            mock.Release.TrySetResult();
            await work;
            Assert.Equal("UCH-42", doc.Number);
            Assert.Equal("05.04.2026", doc.DateText);
            Assert.Equal(1, doc.SheetCount);
            Assert.Equal(1, mock.Calls);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(harness.Acts.Data!.FullPath(doc)!));
            var log = new JsonRecognitionStore(Path.Combine(harness.Acts.Data.ObjectFolder!, ".docset", "recognition"));
            var entry = Assert.Single(log.ReadAutomatic(doc.Id));
            Assert.True(entry.Applied);
            Assert.Equal(AutomaticRecognitionStatus.Recognized, entry.Status);
            Assert.NotNull(entry.VersionId);
            Assert.Equal(1, entry.Fields.Single(field => field.Field == Requisite.Number).Source!.Page);
            var recognized = Assert.Single(Assert.Single(harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterials).Documents);
            Assert.Equal(("UCH-42", doc.FileHash), (recognized.Number, recognized.FileHash));
            Assert.True(vm.ObjectDocuments!.Table.History.Undo());
            Assert.Equal("", doc.Number);
            Assert.Null(doc.Dates.DocumentDate);
            Assert.Null(doc.SheetCount);
            Assert.True(harness.Acts.HasUnsavedChanges);
            Assert.True(vm.ObjectDocuments.Table.History.Redo());
            Assert.Equal("UCH-42", doc.Number);
            Assert.Equal(1, mock.Calls);
            var sourceDate = doc.Dates.DocumentDate;
            var row = vm.ObjectDocuments.Table.RowOf(doc)!;
            row["Date"] = "с 12.2026";
            row["ValidUntil"] = "2028";
            row["Date"] = "07.04.2026";
            Assert.Equal(new MaterialDateValue(2026, 12), doc.Dates.ValidFrom?.Value);
            Assert.Equal(new MaterialDateValue(2028), doc.Dates.ValidUntil?.Value);
            Assert.True(vm.ObjectDocuments.Table.History.Undo());
            Assert.Equal(sourceDate, doc.Dates.DocumentDate);
            Assert.True(vm.ObjectDocuments.Table.History.Redo());
            Assert.Equal(new MaterialDateValue(2026, 4, 7), doc.Dates.DocumentDate?.Value);
            await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: mock);
            Assert.Same(doc, Assert.Single(material.Documents));
            Assert.Equal(1, mock.Calls);
            Assert.True(harness.Acts.Save());
            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            var reopened = Assert.Single(harness.Acts.Data!.Catalog.ObjectMaterials);
            Assert.Equal("Завод", reopened.LocalManufacturer);
            var restored = Assert.Single(reopened.Documents);
            Assert.Equal(doc.Id, restored.Id);
            Assert.Equal(doc.Number, restored.Number);
            Assert.Equal(doc.Dates, restored.Dates);
            Assert.Equal(doc.FileHash, restored.FileHash);
        }));

    [Fact]
    public void Batch_recovery_does_not_trust_historical_applied_after_a_saved_undo() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var source = CreatePdf(harness.Root);
            var provider = new PausedProvider();
            var work = vm.AttachMaterialBatchAsync([source], Enable(harness.Root), provider);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            provider.Release.TrySetResult();
            await work;
            Assert.Equal("UCH-42", doc.Number);
            Assert.True(vm.ObjectDocuments!.Table.History.Undo());
            Assert.True(harness.Acts.Save());

            var session = harness.Acts.Session!;
            var store = new JsonRecognitionStore(Path.Combine(session.Location.Folder, ".docset", "recognition"));
            var target = Assert.Single(Assert.Single(store.ReadBatches()).Targets);
            var result = Assert.Single(store.ReadAutomatic(doc.Id));
            Assert.True(result.Applied);
            var current = store.ReadCheckpoint(target.JobId);
            File.WriteAllText(Path.Combine(session.Location.Folder, ".docset", "recognition", $"target-{target.JobId:N}.json"),
                JsonSerializer.Serialize(current with { Progress = MaterialRecognitionProgress.ResultReady }));
            await vm.ResumeMaterialRecognitionAsync();

            Assert.Equal(MaterialRecognitionProgress.NeedsReview, store.ReadCheckpoint(target.JobId).Progress);
            Assert.Equal("", Assert.Single(Assert.Single(session.Repository.LoadCatalog().ObjectMaterials).Documents).Number);
            Assert.Equal(result.Id, Assert.Single(store.ReadAutomatic(doc.Id)).Id);
            Assert.Equal(1, provider.Calls);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(harness.Acts.Data!.FullPath(doc)!));
        }));

    [Theory]
    [InlineData(false, MaterialRecognitionProgress.NeedsReview)]
    [InlineData(true, MaterialRecognitionProgress.Finished)]
    public void Interrupted_application_checks_sqlite_before_finishing(bool commit, MaterialRecognitionProgress expected) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var source = CreatePdf(harness.Root);
            var provider = new PausedProvider();
            var work = vm.AttachMaterialBatchAsync([source], Enable(harness.Root), provider);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            provider.Release.TrySetResult();
            await work;

            var session = harness.Acts.Session!;
            var store = new JsonRecognitionStore(Path.Combine(session.Location.Folder, ".docset", "recognition"));
            var target = Assert.Single(Assert.Single(store.ReadBatches()).Targets);
            var finished = store.ReadCheckpoint(target.JobId);
            Assert.Equal(AttachedMaterialDocument.Fingerprint(doc), finished.AppliedFingerprint);
            Assert.Equal(MaterialRecognitionProgress.Finished, finished.Progress);

            if (!commit)
            {
                Assert.True(vm.ObjectDocuments!.Table.History.Undo());
                Assert.True(harness.Acts.Save());
                vm.ObjectDocuments.Table.RowOf(doc)!["Number"] = "MANUAL-42";
                harness.Acts.AutosaveDraft();
            }

            File.WriteAllText(Path.Combine(session.Location.Folder, ".docset", "recognition", $"target-{target.JobId:N}.json"),
                JsonSerializer.Serialize(finished with { Progress = MaterialRecognitionProgress.Applying }));
            await vm.ResumeMaterialRecognitionAsync();
            Assert.Equal(expected, store.ReadCheckpoint(target.JobId).Progress);
            Assert.Equal(commit ? "UCH-42" : "MANUAL-42", doc.Number);
            Assert.Equal(commit ? "UCH-42" : "", Assert.Single(Assert.Single(session.Repository.LoadCatalog().ObjectMaterials).Documents).Number);
            Assert.Equal(1, provider.Calls);
        }));

    [Fact]
    public void Batch_recovery_does_not_apply_the_result_of_a_different_job_on_the_same_document() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var provider = new PausedProvider();
            var work = vm.AttachMaterialBatchAsync([CreatePdf(harness.Root)], Enable(harness.Root), provider);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            provider.Release.TrySetResult();
            await work;
            var doc = Assert.Single(material.Documents);
            Assert.True(vm.ObjectDocuments!.Table.History.Undo());
            Assert.True(harness.Acts.Save());

            var session = harness.Acts.Session!;
            var store = new JsonRecognitionStore(Path.Combine(session.Location.Folder, ".docset", "recognition"));
            var target = Assert.Single(Assert.Single(store.ReadBatches()).Targets);
            var unrelated = Assert.Single(store.ReadAutomatic(doc.Id)) with
            {
                Id = Guid.NewGuid(), JobId = Guid.NewGuid(), Applied = false, Cloud = null,
                PendingFields = [], Status = AutomaticRecognitionStatus.Partial
            };
            store.RecordAutomatic(unrelated);
            var current = store.ReadCheckpoint(target.JobId);
            File.WriteAllText(Path.Combine(session.Location.Folder, ".docset", "recognition", $"target-{target.JobId:N}.json"),
                JsonSerializer.Serialize(current with { Progress = MaterialRecognitionProgress.ResultReady, ResultId = unrelated.Id }));
            await vm.ResumeMaterialRecognitionAsync();

            Assert.Equal(MaterialRecognitionProgress.NeedsReview, store.ReadCheckpoint(target.JobId).Progress);
            var saved = Assert.Single(Assert.Single(session.Repository.LoadCatalog().ObjectMaterials).Documents);
            Assert.Empty(saved.Number);
            Assert.Equal(1, provider.Calls);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Activated_api_with_old_zero_limit_attaches_and_sends_once(bool batch) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var store = Enable(harness.Root);
            var profile = store.ReadAutomaticProfile()!;
            var source = CreatePdf(harness.Root);
            var tariff = new CloudTariff("USD", "https://example.com/synthetic", DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(1), "fixture", [new(CloudBillingUnit.Page, .25m)], ContractBound: true);
            store.Budget.SetLimit(new("USD", 0m), new(profile.Id, profile.Model,
                CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 1m, 5m, 5m, Tariff: tariff));
            using var handler = new PartialReply();
            using var http = GuardedTransport(store, handler);
            var provider = new OpenRouterVisionProvider(http);

            if (batch)
                await vm.AttachMaterialBatchAsync([source], store, provider);
            else
                await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: provider);

            Assert.Single(material.Documents);
            Assert.Equal(1, handler.Calls);
            Assert.NotEmpty(store.Budget.Read().Charges);
        }));

    [Fact]
    public void Local_only_with_old_zero_limit_attaches_without_network() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var store = new CloudProfileStore(Path.Combine(harness.Root, "local-ai"));
            var profile = new CloudProfile(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
            store.Save(new(true, profile.Id, Profiles: [profile]), new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
            store.Budget.SetLimit(new("USD", 0m), new(profile.Id, profile.Model,
                CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 1m, 5m, 5m));
            var mock = new PausedProvider();
            mock.Release.TrySetResult();
            string source = CreatePdf(harness.Root);

            await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: mock);

            var document = Assert.Single(material.Documents);
            Assert.Equal(0, mock.Calls);
            Assert.Null(store.ReadAutomaticProfile());
            Assert.Null(store.AutomaticConsentId);
            Assert.True(File.Exists(harness.Acts.Data!.FullPath(document)));
        }));

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void Benchmark_requires_applicable_price_and_budget_before_network(bool allow, int exitCode) =>
        CheckBenchmarkAdmission(allow, verified: true, exitCode);

    [Fact]
    public void Strict_benchmark_rejects_manual_estimate_with_available_funds() =>
        CheckBenchmarkAdmission(allow: true, verified: false, exitCode: 2);

    [Fact]
    public void Strict_benchmark_keeps_original_revision_and_stops_on_revocation() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            string directory = Path.Combine(harness.Root, "ai");
            var store = Enable(harness.Root, verifiedFixtureTariff: true);
            var profile = store.ReadAutomaticProfile()!;
            var original = store.Snapshot;
            var tariff = new CloudTariff("USD", "https://example.com/synthetic", DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(1), "fixture", [new(CloudBillingUnit.Page, .1m)], ContractBound: true);
            store.Budget.SetLimit(new("USD", 10m), new(profile.Id, profile.Model,
                CloudEndpoints.Validate(profile).AbsoluteUri, "USD", .1m, 10m, 10m, Tariff: tariff));
            string first = CreatePdf(harness.Root);
            string second = Path.Combine(harness.Root, "second.pdf");
            File.Copy(first, second);
            string manifest = Path.Combine(harness.Root, "manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                Directory = ".",
                Documents = new[] { first, second }.Select(path => new
                {
                    File = Path.GetFileName(path), Kind = "Passport", Pages = new[] { 1 },
                    Expected = new Dictionary<string, string?> { ["Type"] = null, ["Number"] = null, ["Date"] = null,
                        ["Expiration"] = null, ["Manufacturer"] = null, ["Product"] = null, ["Model"] = null }
                })
            }));
            string report = Path.Combine(harness.Root, "benchmark-revoked.json");
            var other = new CloudProfileStore(directory);
            Guid? observed = null;
            using var handler = new PartialReply(onPost: () => other.SetLocalOnly(original.PolicyRevision));
            CloudVisionHttp Factory(CloudProfileStore keys, AiAccessSnapshot snapshot)
            {
                observed = snapshot.PolicyRevision;
                return new CloudVisionHttp(keys, handler, budget: keys.Budget, requireFinancialApproval: true,
                    mode: CloudProcessingMode.Strict,
                    consentIsCurrent: (candidate, _) => snapshot.ProfileId == candidate.Id && candidate.Enabled &&
                        keys.Access.IsCurrent(snapshot, AiPurpose.MaterialRecognition),
                    policyRevision: snapshot.PolicyRevision);
            }
            var args = new[] { "--j2-benchmark", manifest, report, "direct", "--allow-cloud", profile.Name,
                profile.Endpoint, "--max-reserve", "1", "USD" };
            foreach (var (index, replacement) in new[] { (4, "--offline"), (5, "Other"), (6, "https://example.org/v1"), (8, "0") })
            {
                var invalid = args.ToArray();
                invalid[index] = replacement;
                Assert.Equal(2, await CloudRecognitionBenchmark.RunAsync(invalid, store, Factory));
                Assert.Null(observed);
                Assert.Equal(0, handler.Calls);
                Assert.False(File.Exists(report));
            }
            int result = await CloudRecognitionBenchmark.RunAsync(args, store, Factory);
            Assert.Equal(1, result);
            Assert.Equal(original.PolicyRevision, observed);
            Assert.Equal(1, handler.Calls);
            Assert.Contains("ConsentRevoked", File.ReadAllText(report));
            using var parsed = JsonDocument.Parse(File.ReadAllText(report));
            Assert.Equal(1, parsed.RootElement.GetProperty("documents").GetArrayLength());
            Assert.False(store.Snapshot.CanUseApi);
            args[2] = Path.Combine(harness.Root, "local-only.json");
            observed = null;
            Assert.Equal(2, await CloudRecognitionBenchmark.RunAsync(args, store, Factory));
            Assert.Null(observed);
            Assert.False(File.Exists(args[2]));
            Assert.Equal(1, handler.Calls);
        }));

    private static void CheckBenchmarkAdmission(bool allow, bool verified, int exitCode) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var store = Enable(harness.Root, verified);
            var profile = store.ReadAutomaticProfile()!;
            var tariff = new CloudTariff("USD", "https://example.com/synthetic", DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(1), "fixture", [new(CloudBillingUnit.Page, .1m)], ContractBound: true);
            store.Budget.SetLimit(new("USD", verified ? 0m : 1m), new(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri,
                "USD", .1m, 1m, 1m, Tariff: tariff, AllowManualEstimate: true));
            Assert.True(store.Snapshot.Allows(AiPurpose.MaterialRecognition));
            var quote = store.Budget.Quote(profile, 1, automatic: true, mode: CloudProcessingMode.Strict, batch: true);
            Assert.Equal(verified ? CloudFailure.BudgetExceeded : CloudFailure.UnknownPrice, quote!.Failure);
            var source = CreatePdf(harness.Root);
            string manifest = Path.Combine(harness.Root, "manifest.json");
            File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new
            {
                Directory = ".",
                Documents = new[] { new { File = Path.GetFileName(source), Kind = "Passport", Pages = new[] { 1 },
                    Expected = new Dictionary<string, string?> { ["Type"] = null, ["Number"] = null, ["Date"] = null,
                        ["Expiration"] = null, ["Manufacturer"] = null, ["Product"] = null, ["Model"] = null } } }
            }));
            string report = Path.Combine(harness.Root, "benchmark.json");
            using var handler = new PartialReply();
            var args = new List<string> { "--j2-benchmark", manifest, report, "direct", "--allow-cloud", profile.Name,
                profile.Endpoint };
            if (allow) args.AddRange(["--max-reserve", "1", "USD"]);
            int result = await CloudRecognitionBenchmark.RunAsync(args.ToArray(), store,
                keys => GuardedTransport(keys, handler));
            Assert.Equal(exitCode, result);
            Assert.Equal(0, handler.Calls);
            Assert.Empty(store.Budget.Read().Charges);
        }));

    [Fact]
    public void Attached_pdf_applies_confirmed_number_and_reuses_partial_response_without_post() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var data = harness.Acts.Data!;
            var source = CreatePdf(harness.Root);
            var store = Enable(harness.Root);
            store.SetAutomaticRecognition(store.ReadAutomaticProfile()!.Id, captureNextResponse: true);
            var handler = new PartialReply();
            using var http = store.Ai.CreateProviderManagedTransport(store.Snapshot, AiPurpose.MaterialRecognition, handler, capture: true);
            var provider = new OpenRouterVisionProvider(http);
            await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: provider);

            var document = Assert.Single(material.Documents);
            Assert.Equal("UCH-42", document.Number);
            Assert.Null(document.Dates.DocumentDate);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(data.FullPath(document)!));
            var history = Assert.Single(vm.ReadAutomaticHistory());
            Assert.Equal(AutomaticRecognitionStatus.Review, history.Status);
            Assert.Equal([1], history.Pages);
            Assert.NotEmpty(history.LocalFields!);
            Assert.Contains(Requisite.Number, history.AppliedFields!);
            Assert.DoesNotContain(Requisite.Date, history.AppliedFields!);
            Assert.Equal("2026-04-05", history.Fields.Single(field => field.Field == Requisite.Date).RawValue);
            Assert.Equal(new(CloudResponseStage.Structure, CloudResponseIssue.MissingKey, "$.date.meaning"),
                Assert.Single(history.Cloud!.Problems!));
            Assert.True(history.Cloud.Response!.DiagnosticSaved);
            Assert.Equal(PartialReply.Body, store.ReadDiagnosticResponse(history.Cloud.Id));
            var replay = CloudRecognition.ReplayRequisiteResponse(store.ReadDiagnosticResponse(history.Cloud.Id)!, history.Pages, 1);
            Assert.Equal("UCH-42", replay.Manual.Fields.Single(field => field.Field == Requisite.Number).Value);
            Assert.Equal("UCH-42", replay.Automatic.Fields.Single(field => field.Field == Requisite.Number).Value);
            Assert.Contains(history.Cloud.Problems![0], replay.Automatic.Problems);
            Assert.False(store.CaptureNextResponse);
            string encrypted = Assert.Single(Directory.GetFiles(Path.Combine(harness.Root, "ai", "automatic-diagnostics")));
            Assert.DoesNotContain("UCH-42", File.ReadAllText(encrypted));

            var second = new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Второй датчик" };
            vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.Add(second));
            await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: provider);
            await vm.ApplySavedAutomaticRecognitionAsync();
            var copied = Assert.Single(second.Documents);
            Assert.Equal("UCH-42", copied.Number);
            Assert.Null(copied.Dates.DocumentDate);
            var other = Assert.Single(vm.ReadAutomaticHistory());
            Assert.NotEqual(history.Id, other.Id);
            Assert.Equal(history.Cloud.Id, other.Cloud?.Id);
            Assert.False(data.ApplyAutomaticRequisites(data.CaptureRecognitionOriginal(copied)!, history));
            Assert.Equal(1, handler.Calls);

            store.ClearDiagnosticResponses();
            Assert.Null(store.ReadDiagnosticResponse(history.Cloud.Id));
            Assert.False(store.SaveIfEnabled(Guid.NewGuid(), PartialReply.Body));
        }));

    [Fact]
    public void Vision_date_without_local_confirmation_is_saved_and_manual_edits_are_preserved() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider();
            mock.Release.TrySetResult();
            var source = CreatePdf(harness.Root, "Product passport", "Document number: UCH-42");
            await vm.AttachAndRecognizeAsync(source, profileStore: Enable(harness.Root), provider: mock);
            var doc = Assert.Single(material.Documents);
            var entry = Assert.Single(vm.ReadAutomaticHistory());
            var date = Assert.Single(entry.Fields, field => field.Field == Requisite.Date);
            Assert.Equal(LocalEvidence.NoConfirmation, date.LocalEvidence);
            Assert.Contains(Requisite.Date, entry.AppliedFields!);
            Assert.True(doc.Dates.DocumentDate!.NeedsReview);
            Assert.True(doc.NeedsAttention);
            Assert.Contains("Записано в карточку", AutomaticRecognitionHistory.FormatOutcome(entry, date));
            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            vm = harness.Shell.Materials;
            DesktopHarness.Attach(vm.ObjectMaterials!);
            DesktopHarness.Attach(vm.ObjectDocuments!);
            var data = harness.Acts.Data!;
            var restored = Assert.Single(Assert.Single(data.Catalog.ObjectMaterials).Documents);
            vm.ObjectMaterials!.SelectRow(vm.ObjectMaterials.Table.RowOf(Assert.Single(data.Catalog.ObjectMaterials))!);
            var row = vm.ObjectDocuments!.Table.RowOf(restored)!;
            vm.ObjectDocuments.SelectRow(row);
            Assert.Equal("05.04.2026", row["Date"]);
            Assert.True(restored.Dates.DocumentDate!.NeedsReview);
            await vm.ApplySavedAutomaticRecognitionAsync(entry.Id, Requisite.Date);
            Assert.False(restored.Dates.DocumentDate.NeedsReview);
            Assert.Contains(Requisite.Date, Assert.Single(vm.ReadAutomaticHistory()).UserConfirmedFields!);
            row["Date"] = "07.04.2026";
            Assert.True(harness.Acts.Save());
            await vm.ApplySavedAutomaticRecognitionAsync(entry.Id, Requisite.Date);
            Assert.Equal("07.04.2026", row["Date"]);
            Assert.Equal(new MaterialDateValue(2026, 4, 7), restored.Dates.DocumentDate.Value);
            Assert.Equal(1, mock.Calls);
        }));

    [Fact]
    public void Conflicting_date_is_blocked_automatically_and_only_selected_candidate_is_applied_by_user() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider();
            mock.Release.TrySetResult();
            var source = CreatePdf(harness.Root, "Product passport", "Document number: UCH-42", "Date of issue: 06.04.2026");
            await vm.AttachAndRecognizeAsync(source, profileStore: Enable(harness.Root), provider: mock);
            var doc = Assert.Single(material.Documents);
            var entry = Assert.Single(vm.ReadAutomaticHistory());
            var date = Assert.Single(entry.Fields, field => field.Field == Requisite.Date);
            Assert.Null(doc.Dates.DocumentDate);
            Assert.Equal(LocalEvidence.Conflict, date.LocalEvidence);
            Assert.Contains("Не записано", AutomaticRecognitionHistory.FormatOutcome(entry, date));
            Assert.Contains("другое значение", Assert.Single(entry.WriteBlocks!, block => block.Field == Requisite.Date).Reason);
            await vm.ApplySavedAutomaticRecognitionAsync(entry.Id, Requisite.Date);
            Assert.Equal(new MaterialDateValue(2026, 4, 5), doc.Dates.DocumentDate?.Value);
            Assert.False(doc.Dates.DocumentDate!.NeedsReview);
            Assert.Contains(Requisite.Date, Assert.Single(vm.ReadAutomaticHistory()).UserConfirmedFields!);
            Assert.Equal(1, mock.Calls);
        }));

    [Fact]
    public void Date_without_label_is_only_written_after_user_confirms_the_original() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider("""
                {"type":"passport","type_source":{"page":1,"quote":"Product passport"},
                 "number":null,"date":{"page":1,"quote":"05.04.2026","value":"2026-04-05","meaning":"issue"},
                 "valid_from":null,"expiration":null,"ambiguous":false}
                """);
            mock.Release.TrySetResult();
            var source = CreatePdf(harness.Root);
            await vm.AttachAndRecognizeAsync(source, profileStore: Enable(harness.Root), provider: mock);
            var doc = Assert.Single(material.Documents);
            var entry = Assert.Single(vm.ReadAutomaticHistory());
            Assert.Null(doc.Dates.DocumentDate);
            Assert.True(AutomaticRequisiteSchema.CanConfirmDateFromOriginal(Assert.Single(entry.Fields,
                field => field.Field == Requisite.Date)));
            await vm.ApplySavedAutomaticRecognitionAsync(entry.Id, Requisite.Date);
            Assert.Equal("05.04.2026", doc.DateText);
            Assert.Contains(Requisite.Date, Assert.Single(vm.ReadAutomaticHistory()).UserConfirmedFields!);
            Assert.Equal(1, mock.Calls);
        }));

    [Theory]
    [InlineData(CloudProcessingMode.Controlled)]
    [InlineData(CloudProcessingMode.LocalOnly)]
    [InlineData(CloudProcessingMode.Strict)]
    public void Concurrent_cards_share_attempt_and_recover_saved_answer_without_sending(CloudProcessingMode replayMode) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, firstMaterial) = CreateMaterial(harness);
            var data = harness.Acts.Data!;
            var source = CreatePdf(harness.Root);
            var store = Enable(harness.Root);
            var mock = new PausedProvider();
            var first = vm.AttachAndRecognizeAsync(source, profileStore: store, provider: mock);
            try
            {
                await mock.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
                var secondMaterial = new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Второй датчик" };
                vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.Add(secondMaterial));
                await vm.AttachAndRecognizeAsync(source, profileStore: store, provider: mock).WaitAsync(TimeSpan.FromSeconds(20));
                var second = Assert.Single(secondMaterial.Documents);
                Assert.Empty(second.Number);
                Assert.Equal(AutomaticRecognitionStatus.Uncertain, Assert.Single(vm.ReadAutomaticHistory()).Status);
                mock.Release.TrySetResult();
                await first;
                Assert.Equal("UCH-42", Assert.Single(firstMaterial.Documents).Number);
                if (replayMode == CloudProcessingMode.LocalOnly) store.SetLocalOnly();
                else store.Activate(store.ReadAutomaticProfile()!.Id);
                Assert.Equal(replayMode == CloudProcessingMode.LocalOnly ? CloudProcessingMode.LocalOnly : CloudProcessingMode.Controlled,
                    store.ProcessingMode);
                await vm.ApplySavedAutomaticRecognitionAsync();
                Assert.Equal("UCH-42", second.Number);
                Assert.Equal(1, mock.Calls);
                Assert.True(Assert.Single(vm.ReadAutomaticHistory()).Applied);
            }
            finally { mock.Release.TrySetResult(); }
        }));

    [Fact]
    public void Failed_card_save_retains_answer_for_retry_without_another_post() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider();
            var work = vm.AttachAndRecognizeAsync(CreatePdf(harness.Root), profileStore: Enable(harness.Root), provider: mock);
            await mock.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            var row = vm.ObjectDocuments!.Table.RowOf(doc)!;
            row["ValidUntil"] = "31.02.2029";
            mock.Release.TrySetResult();
            await work;
            var failedSave = Assert.Single(vm.ReadAutomaticHistory());
            Assert.False(failedSave.Applied);
            Assert.Equal("UCH-42", failedSave.Fields.Single(field => field.Field == Requisite.Number).Value);
            Assert.True(harness.Acts.HasUnsavedChanges);
            row["ValidUntil"] = "";
            await vm.ApplySavedAutomaticRecognitionAsync();
            Assert.True(Assert.Single(vm.ReadAutomaticHistory()).Applied);
            Assert.False(harness.Acts.HasUnsavedChanges);
            Assert.Equal("UCH-42", doc.Number);
            Assert.Equal(1, mock.Calls);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Editing_or_cancelling_while_request_is_in_flight_preserves_manual_number(bool cancel) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var mock = new PausedProvider();
            var work = vm.AttachAndRecognizeAsync(CreatePdf(harness.Root), profileStore: Enable(harness.Root), provider: mock);
            await mock.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            vm.ObjectDocuments!.Table.RowOf(doc)!["Number"] = "Ручной номер";
            if (cancel) vm.CancelAutomaticRecognition();
            mock.Release.TrySetResult();
            await work;
            Assert.Equal("Ручной номер", doc.Number);
            Assert.NotNull(doc.FilePath);
            var log = new JsonRecognitionStore(Path.Combine(harness.Acts.Data!.ObjectFolder!, ".docset", "recognition"));
            var entry = Assert.Single(log.ReadAutomatic(doc.Id));
            Assert.Equal(cancel ? AutomaticRecognitionStatus.Uncertain : AutomaticRecognitionStatus.Review, entry.Status);
            if (!cancel)
                Assert.Equal(new RecognitionConflict(Requisite.Number, "Ручной номер", "UCH-42"), Assert.Single(entry.Conflicts!));
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Late_provider_answer_is_durable_without_applying_after_cancel_or_close(bool closeObject) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var provider = new PausedProvider(returnAfterCancellation: true);
            var work = vm.AttachMaterialBatchAsync([CreatePdf(harness.Root)], Enable(harness.Root), provider);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var doc = Assert.Single(material.Documents);
            string objectFolder = harness.Acts.Session!.Location.Folder;
            if (closeObject) harness.Shell.CloseObjectCommand.Execute(null);
            else vm.CancelAutomaticRecognition();
            provider.Release.TrySetResult();
            await work.WaitAsync(TimeSpan.FromSeconds(20));

            var store = new JsonRecognitionStore(Path.Combine(objectFolder, ".docset", "recognition"));
            var target = Assert.Single(Assert.Single(store.ReadBatches()).Targets);
            var state = store.ReadCheckpoint(target.JobId);
            Assert.Equal(MaterialRecognitionProgress.Cancelled, state.Progress);
            var answer = Assert.Single(store.ReadAutomatic(doc.Id));
            Assert.False(answer.Applied);
            Assert.Equal(state.ResultId, answer.Id);
            Assert.Equal("UCH-42", answer.Fields.Single(field => field.Field == Requisite.Number).Value);
            if (closeObject) harness.OpenRecent();
            else await vm.ResumeMaterialRecognitionAsync();
            var saved = Assert.Single(Assert.Single(harness.Acts.Session!.Repository.LoadCatalog().ObjectMaterials).Documents);
            Assert.Equal("", saved.Number);
            Assert.Equal(doc.FileHash, saved.FileHash);
            Assert.Equal(1, provider.Calls);
        }));

    [Fact]
    public void Replacement_while_request_is_pending_can_only_apply_the_new_version() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var settings = Enable(harness.Root);
            var oldProvider = new PausedProvider();
            var newProvider = new PausedProvider(PartialReply.Body.Replace("UCH-42", "UCH-99", StringComparison.Ordinal));
            string source = CreatePdf(harness.Root);
            var oldTask = vm.AttachAndRecognizeAsync(source, profileStore: settings, provider: oldProvider);
            try
            {
                await oldProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
                var doc = Assert.Single(material.Documents);
                var data = harness.Acts.Data!;
                var original = data.CaptureRecognitionOriginal(doc)!;
                source = CreatePdf(harness.Root, "Product passport", "Document number: UCH-99", "Date of issue: 05.04.2026");
                newProvider.Release.TrySetResult();
                await vm.AttachAndRecognizeAsync(source, replace: doc, profileStore: settings, provider: newProvider)
                    .WaitAsync(TimeSpan.FromSeconds(20));
                await oldTask.WaitAsync(TimeSpan.FromSeconds(20));
                var current = data.CaptureRecognitionOriginal(doc)!;
                Assert.NotEqual(original.Version, current.Version);
                Assert.Equal("UCH-99", doc.Number);
                Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(current.Path));
                Assert.Contains(vm.ReadAutomaticHistory(), entry => entry.VersionId == original.Version &&
                    entry.Status == AutomaticRecognitionStatus.Uncertain && !entry.Applied);
                Assert.Contains(vm.ReadAutomaticHistory(), entry => entry.VersionId == current.Version && entry.Applied);
                Assert.Equal(1, oldProvider.Calls);
                Assert.Equal(1, newProvider.Calls);
            }
            finally { oldProvider.Release.TrySetResult(); }
        }));

    [Fact]
    public void Diagnostic_capture_expires_without_deleting_unrelated_files() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        var store = Enable(harness.Root);
        var profile = store.ReadAutomaticProfile()!;
        store.SetAutomaticRecognition(profile.Id, captureNextResponse: true);
        var expired = Guid.NewGuid();
        Assert.True(store.SaveIfEnabled(expired, "{\"fixture\":true}"));
        string dir = Path.Combine(harness.Root, "ai", "automatic-diagnostics");
        string file = Path.Combine(dir, $"response-{expired:N}.dpapi");
        string unrelated = Path.Combine(dir, "response-unrelated.dpapi");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-8));
        File.WriteAllText(unrelated, "fixture");
        Assert.Null(store.ReadDiagnosticResponse(expired));
        Assert.False(File.Exists(file));
        store.ClearDiagnosticResponses();
        Assert.True(File.Exists(unrelated));
    });

    [Fact]
    public void Profile_activation_is_one_step_and_key_change_revokes_previous_grant() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        string directory = Path.Combine(harness.Root, "ai");
        var store = new CloudProfileStore(directory);
        var profile = new CloudProfile(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
        var settings = new CloudSettings(true, profile.Id, Profiles: [profile]);
        store.Save(settings, new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
        Assert.Null(store.ReadAutomaticProfile());
        Assert.Equal(CloudProcessingMode.LocalOnly, store.ProcessingMode);
        Assert.Null(store.AutomaticConsentId);

        store.Activate(profile);
        Assert.Equal(profile, store.ReadAutomaticProfile());
        Assert.Equal(CloudProcessingMode.Controlled, store.ProcessingMode);
        var firstGrant = store.AutomaticConsentId;
        Assert.NotNull(firstGrant);
        var firstPolicy = store.DispatchPolicy();
        Assert.True(firstPolicy.IsCurrent(profile, true));
        using (var dispatchGate = firstPolicy.Authorize(profile, true))
        {
            Assert.NotNull(dispatchGate);
            Assert.Null(RecognitionStorageLock.TryAcquire(store.Ai.ProfilesPath + ".lock"));
        }

        store.Save(settings, new Dictionary<Guid, string?> { [profile.Id] = "another-test-key" });
        Assert.Equal(profile, store.ReadAutomaticProfile());
        Assert.NotEqual(firstGrant, store.AutomaticConsentId);
        Assert.False(firstPolicy.IsCurrent(profile, true));

        var secondGrant = store.AutomaticConsentId;
        var other = new CloudProfileStore(directory);
        other.SetLocalOnly();
        Assert.Null(store.ReadAutomaticProfile());
        Assert.Null(store.AutomaticConsentId);
        Assert.False(store.DispatchPolicy().IsCurrent(profile, true));
        other.Activate(profile);
        Assert.NotEqual(secondGrant, store.AutomaticConsentId);
        Assert.Equal(profile, store.ReadAutomaticProfile());
        store.Save(settings with { UseOwnApi = false }, new Dictionary<Guid, string?>());
        Assert.Null(store.ReadAutomaticProfile());
        store.Save(settings, new Dictionary<Guid, string?>());
        Assert.Null(store.ReadAutomaticProfile());
    });

    [Fact]
    public void Stale_profile_form_cannot_write_key_or_activation_partially() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        string directory = Path.Combine(harness.Root, "ai-stale");
        var store = new CloudProfileStore(directory);
        var first = new CloudProfile(Guid.NewGuid(), "First", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
        var second = new CloudProfile(Guid.NewGuid(), "Second", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "second");
        store.Save(new CloudSettings(true, first.Id, Profiles: [first]),
            new Dictionary<Guid, string?> { [first.Id] = "first-key" });
        var initial = store.Snapshot;
        var active = store.SavePolicy(AiAccessMode.UseApi, first.Id, store.ReadState().Settings, null, initial.PolicyRevision);
        var staleRevision = active.PolicyRevision;
        var staleSettings = store.ReadState().Settings with { Profiles = [first, second] };
        var other = new CloudProfileStore(directory);
        var changed = other.SavePolicy(AiAccessMode.UseApi, first.Id,
            other.ReadState().Settings with { Profiles = [first with { Model = "model-v2" }] },
            new Dictionary<Guid, string?> { [first.Id] = "rotated-key" }, staleRevision);
        Assert.NotEqual(staleRevision, changed.PolicyRevision);
        string currentFile = File.ReadAllText(Path.Combine(directory, "profiles.json"));
        Assert.Throws<InvalidOperationException>(() => store.SavePolicy(staleSettings,
            new Dictionary<Guid, string?> { [second.Id] = "second-key" }, staleRevision, activateProfileId: second.Id));
        Assert.Equal(currentFile, File.ReadAllText(Path.Combine(directory, "profiles.json")));
        Assert.Equal(changed.PolicyRevision, store.Snapshot.PolicyRevision);
        Assert.Equal("model-v2", store.ReadAutomaticProfile()!.Model);
        Assert.Equal("rotated-key", store.Read(first with { Model = "model-v2" }));
        Assert.False(store.HasKey(second.Id));
        Assert.Single(store.ReadSettings().Profiles!);
        var noKey = store.ReadSettings() with { Profiles = [first with { Model = "model-v2" }, second] };
        Assert.Throws<CloudRequestException>(() => store.SavePolicy(noKey, null, changed.PolicyRevision, activateProfileId: second.Id));
        Assert.Single(store.ReadSettings().Profiles!);
        Assert.Equal(currentFile, File.ReadAllText(Path.Combine(directory, "profiles.json")));
    });

    [Theory]
    [InlineData(CloudProcessingMode.Strict, false)]
    [InlineData(CloudProcessingMode.Strict, true)]
    [InlineData(CloudProcessingMode.Controlled, true)]
    public void Legacy_strict_or_zero_limit_requires_explicit_activation_then_ignores_old_limit(
        CloudProcessingMode mode, bool zeroLimit) => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            string directory = Path.Combine(harness.Root, "ai-legacy-strict");
            string path = Path.Combine(directory, "profiles.json");
            var profile = new CloudProfile(Guid.NewGuid(), "Legacy", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "model");
            var seeded = new CloudProfileStore(directory);
            seeded.Save(new CloudSettings(true, profile.Id, Profiles: [profile]),
                new Dictionary<Guid, string?> { [profile.Id] = "legacy-key" });
            if (zeroLimit)
                seeded.Budget.SetLimit(new("USD", 0m), new(profile.Id, profile.Model,
                    CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 1m, 5m, 5m));
            var legacyRevision = Guid.NewGuid();
            var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var settingsNode = node["Settings"]!.AsObject();
            settingsNode["UseOwnApi"] = true;
            settingsNode["Primary"] = profile.Id.ToString();
            node["PolicyVersion"] = 0;
            node.Remove("AccessMode");
            node.Remove("ActiveProfileId");
            node.Remove("AllowedPurposes");
            node.Remove("MigrationConfirmationRequired");
            node.Remove("MigrationNotice");
            node.Remove("StoredUnavailableReason");
            node["AutomaticProfile"] = profile.Id.ToString();
            node["AutomaticTerms"] = "foundation-f3-profile-text-and-images-v1";
            node["Mode"] = (int)mode;
            node["CaptureNextResponse"] = false;
            node["PolicyRevision"] = legacyRevision.ToString();
            File.WriteAllText(path, node.ToJsonString());

            var migrated = new CloudProfileStore(directory);
            var state = migrated.ReadState();
            Assert.False(state.Snapshot.Allows(AiPurpose.MaterialRecognition));
            Assert.Equal(AiAccessUnavailableReason.MigrationConfirmationRequired, state.Snapshot.UnavailableReason);
            Assert.True(state.MigrationConfirmationRequired);
            Assert.Equal(profile.Id, state.ActiveProfileId);
            Assert.NotEqual(legacyRevision, state.Snapshot.PolicyRevision);
            Assert.Equal(node.ToJsonString(), File.ReadAllText(migrated.Ai.LegacyBackupPath));
            Assert.DoesNotContain("legacy-key", File.ReadAllText(migrated.Ai.LegacyBackupPath));
            Assert.Equal(state.Snapshot.PolicyRevision, new CloudProfileStore(directory).Snapshot.PolicyRevision);
            Assert.True(migrated.HasKey(profile.Id));

            using var handler = new PartialReply();
            var request = new AiStructuredRequest(AiPurpose.MaterialRecognition, "legacy-strict/v1",
                new string('B', 64), "v1", "Return synthetic JSON",
                Images: [new AiInputImage(1, new byte[] { 0xFF, 0xD8, 0x01 }, null)]);
            var dispatcher = new AiRequestDispatcher(migrated.Ai, migrated.Ai.CreateDispatcherTransport(handler));
            var blocked = await dispatcher.DispatchAsync(state.Snapshot, request);
            Assert.Equal(AiDispatchStatus.DeniedByPolicy, blocked.Status);
            Assert.False(blocked.TransportInvoked);
            Assert.Equal(0, handler.Calls);

            var activated = migrated.SavePolicy(AiAccessMode.UseApi, profile.Id, state.Settings, null,
                state.Snapshot.PolicyRevision);
            Assert.True(activated.Allows(AiPurpose.MaterialRecognition));
            Assert.False(migrated.ReadState().MigrationConfirmationRequired);
            Assert.NotEqual(state.Snapshot.PolicyRevision, activated.PolicyRevision);
            Assert.True(migrated.HasKey(profile.Id));
            var sent = await dispatcher.DispatchAsync(activated, request);
            Assert.True(sent.IsSuccess);
            Assert.True(sent.TransportInvoked);
            Assert.Equal(1, handler.Calls);
            var charge = Assert.Single(migrated.Budget.Read().Charges);
            Assert.False(charge.HasMonetaryReserve);
            Assert.Equal(0m, charge.Reserved);
            Assert.Equal(CloudAdmissionStrategy.ProviderManaged, charge.AdmissionStrategy);
            if (zeroLimit) Assert.Equal(0m, Assert.Single(migrated.Budget.Read().Settings.UserLimits).Monthly);
            var restarted = new CloudProfileStore(directory);
            Assert.True(restarted.Snapshot.Allows(AiPurpose.MaterialRecognition));
            Assert.Equal(activated.PolicyRevision, restarted.Snapshot.PolicyRevision);
            restarted.DeleteKey(profile.Id, activated.PolicyRevision);
            Assert.False(migrated.HasKey(profile.Id));
            Assert.False(migrated.Snapshot.CanUseApi);
            Assert.Empty(JsonNode.Parse(File.ReadAllText(migrated.Ai.LegacyBackupPath))!["Keys"]!.AsObject());
            Assert.Single(migrated.Budget.Read().Charges);
        }));

    [Fact]
    public void Profile_verification_dispatches_as_ProfileVerification_from_fixed_snapshot() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            string directory = Path.Combine(harness.Root, "ai-verify");
            var store = new CloudProfileStore(directory);
            var profile = new CloudProfile(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "model");
            store.Save(new CloudSettings(true, profile.Id, Profiles: [profile]),
                new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
            var snapshot = store.Activate(profile);
            var dispatcher = new RecordingDispatcher(SampleVerificationReply);
            var subject = new CloudProfileStore(directory, null, store.Ai, dispatcher);
            string result = await ProfileVerification.RunAsync(subject, profile, snapshot,
                (_, _) => Task.FromResult(true), default);
            Assert.Equal("Модель ответила и прочитала номер образца.", result);
            Assert.Equal(1, dispatcher.Calls);
            Assert.Equal(AiPurpose.ProfileVerification, dispatcher.Request!.Purpose);
            Assert.Equal(ProfileVerification.TaskKind, dispatcher.Request.TaskKind);
            Assert.Equal(CloudRequisiteSchema.PromptVersion, dispatcher.Request.PromptVersion);
            Assert.Equal(snapshot.PolicyRevision, dispatcher.Snapshot!.PolicyRevision);
            Assert.Equal(profile.Id, dispatcher.Snapshot.ProfileId);
            Assert.Single(dispatcher.Request.Images!);
            var other = new CloudProfileStore(directory);
            other.SetLocalOnly(snapshot.PolicyRevision);
            var localSnapshot = subject.Snapshot;
            Assert.False(localSnapshot.Allows(AiPurpose.ProfileVerification));
            await Assert.ThrowsAsync<CloudRequestException>(() =>
                ProfileVerification.RunAsync(subject, profile, snapshot, (_, _) => Task.FromResult(true), default));
            var refused = await Assert.ThrowsAsync<CloudRequestException>(() =>
                ProfileVerification.RunAsync(subject, profile, localSnapshot, (_, _) => Task.FromResult(true), default));
            Assert.Equal(CloudFailure.ConsentRevoked, refused.Failure);
            Assert.Equal(1, dispatcher.Calls);
        }));

    [Fact]
    public void Model_comparison_keeps_active_profile_and_requires_a_fresh_decision_for_each_repeat() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var store = Enable(harness.Root);
            var snapshot = store.Snapshot;
            using var handler = new PartialReply();
            using var http = store.Ai.CreateProviderManagedTransport(snapshot, AiPurpose.ModelComparison, handler);
            var cloud = new CloudRecognition(new LocalPdfText(), new WindowsPageImages(), new TesseractImageOcr(),
                CloudProfilesDialog.Providers(http));
            var history = new AiTestingStore(store.TestingHistoryDirectory, store.ReadKnownSecrets);
            var runner = new AiTestRunner(cloud, history);
            var plan = await cloud.PrepareAsync(CreatePdf(harness.Root), CloudRecognitionMode.DirectVision, default);
            var test = AiTestCase.Create(plan, [1]);
            var route = new OpenRouterRoute("fixture", CloudTokenParameter.MaxTokens);
            const string model = "fixture/comparison";
            Task<AiTestRun> Run(CloudRepeatApproval? repeat = null,
                Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirm = null) =>
                runner.RunAsync(test, plan, snapshot, store.Access, default, model, route,
                    repeatApproval: repeat, confirmAdditionalCharge: confirm);

            Assert.Equal(0, handler.Calls);
            Assert.Equal(AiTestStatus.Succeeded, (await Run()).Status);
            Assert.Equal(model, handler.LastModel);
            Assert.Equal(1, handler.Calls);
            Assert.Equal(CloudFailure.AutomaticAttemptExists, (await Run(confirm: (_, _) => Task.FromResult(false))).Failure);
            Assert.Equal(1, handler.Calls);
            CloudRepeatApproval? decision = null;
            var accepted = await Run(confirm: (approval, _) =>
            {
                decision = approval;
                return Task.FromResult(true);
            });
            Assert.Equal(AiTestStatus.Succeeded, accepted.Status);
            Assert.NotNull(decision);
            Assert.Equal(snapshot.PolicyRevision, decision.PolicyRevision);
            Assert.Null(decision.Maximum);
            Assert.Equal(CloudFailure.AutomaticAttemptExists, (await Run(decision)).Failure);
            Assert.Equal(2, handler.Calls);
            Assert.True(store.Snapshot.MatchesRevision(snapshot));
            Assert.Equal("model", store.ReadAutomaticProfile()!.Model);
            store.SetLocalOnly();
            var saved = Assert.Single(history.ReadHistory().Cases);
            Assert.Equal([1], saved.Pages);
            Assert.Equal(2, saved.Runs.Count(run => run.Status == AiTestStatus.Succeeded && run.Model == model));
            Assert.Equal(2, handler.Calls);
        }));

    [Fact]
    public void Revocation_during_manual_ocr_blocks_post() => Sta(() =>
        RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var store = Enable(harness.Root);
            string directory = Path.Combine(harness.Root, "ai");
            var snapshot = store.Snapshot;
            string source = Path.Combine(harness.Root, "synthetic-ocr.pdf");
            File.WriteAllText(source, "synthetic-pdf-source");
            using var handler = new PartialReply();
            using var http = store.Ai.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler);
            var ocr = new PausedPageOcr();
            var cloud = new CloudRecognition(new EmptyPdfText(), new FixedPageImages(13), ocr,
                [new OpenRouterVisionProvider(http)]);
            var plan = await cloud.PrepareAsync(source, CloudRecognitionMode.TextAndVision, default);
            var read = cloud.ReadAsync(plan.Approve(snapshot, RecognizedKind.Other, [13], store.Access), default);
            await ocr.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var other = new CloudProfileStore(directory);
            try
            {
                var local = other.SetLocalOnly(snapshot.PolicyRevision);
                other.Activate(snapshot.ProfileId!.Value, local.PolicyRevision);
            }
            finally { ocr.Release.TrySetResult(); }
            var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
                read.WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Equal(CloudFailure.ConsentRevoked, error.Failure);
            Assert.False(error.Dispatched);
            Assert.Equal(0, handler.Calls);
            Assert.Empty(store.Budget.Read().Charges);
        }));

    [Fact]
    public void Estimate_hints_distinguish_failed_quote_from_provider_managed()
    {
        var failed = new CloudBudgetQuote(null, new CloudCostEstimate("USD", null, null, null, false, false, null),
            null, null, null, CanDispatch: false, Failure: CloudFailure.BudgetUnavailable);
        Assert.Equal(new CloudRequestException(CloudFailure.BudgetUnavailable).Message,
            CloudProfileStore.DescribeEstimate(failed));
        Assert.Equal("Стоимость неизвестна.", CloudProfileStore.DescribeEstimate(null));
        var provider = new CloudBudgetQuote(null, new CloudCostEstimate("USD", null, null, null, false, false, null),
            null, null, null);
        Assert.Contains("провайдер", CloudProfileStore.DescribeEstimate(provider));
    }

    [Fact]
    public void Controlled_batch_resumes_many_pdfs_without_a_tariff_or_monthly_limit() => Sta(() => RunOnDispatcher(async () =>
    {
        using var harness = new DesktopHarness();
        var (vm, material) = CreateMaterial(harness);
        var store = Enable(harness.Root);
        var paths = Enumerable.Range(1, 24).Select(index =>
        {
            string folder = Path.Combine(harness.Root, $"input-{index}");
            Directory.CreateDirectory(folder);
            return CreatePdf(folder, "Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026", $"Fixture {index}");
        }).ToArray();
        using var handler = new PartialReply(pauseAt: 4);
        using var http = GuardedTransport(store, handler);
        vm.ConfirmAction = _ => throw new InvalidOperationException("The batch already has profile consent.");
        var work = vm.AttachMaterialBatchAsync(paths, store, new OpenRouterVisionProvider(http));
        await handler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.False(work.IsCompleted);
        Assert.True(vm.IsAttachingMaterialBatch);
        Assert.Equal(24, material.Documents.Count);
        Assert.Equal(3, material.Documents.Count(document => document.Number == "UCH-42"));
        vm.CancelAutomaticRecognition();
        await work;

        harness.Shell.CloseObjectCommand.Execute(null);
        harness.OpenRecent();
        var resumed = harness.Shell.Materials;
        Attach(resumed.ObjectMaterials!);
        Attach(resumed.ObjectDocuments!);
        using var restartHandler = new PartialReply();
        using var restartHttp = GuardedTransport(store, restartHandler);
        await resumed.ResumeMaterialRecognitionAsync(store, new OpenRouterVisionProvider(restartHttp));
        Assert.Equal(20, restartHandler.Calls);
        Assert.Equal(24, store.Budget.Read().Charges.Count);
        var data = harness.Acts.Data!;
        var saved = Assert.Single(data.Catalog.ObjectMaterials);
        Assert.Equal(23, saved.Documents.Count(document => document.Number == "UCH-42"));
        Assert.All(saved.Documents, document => Assert.True(File.Exists(data.FullPath(document))));
        resumed.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(saved));
        var recognized = saved.Documents.First(document => document.Number == "UCH-42");
        resumed.ObjectDocuments!.SelectRow(data.ObjectDocuments.RowOf(recognized));
        var result = Assert.Single(resumed.ReadAutomaticHistory());
        await resumed.ApplySavedAutomaticRecognitionAsync(result.Id);
        Assert.Equal(20, restartHandler.Calls);
    }));

    [Fact]
    public void Policy_revision_is_shared_and_rejects_reenabled_or_changed_consent() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        var store = Enable(harness.Root);
        var other = new CloudProfileStore(Path.Combine(harness.Root, "ai"));
        var profile = store.ReadAutomaticProfile()!;
        var originalGrant = store.DispatchPolicy();
        Assert.True(originalGrant.IsCurrent(profile, true));
        other.SetLocalOnly();
        Assert.False(originalGrant.IsCurrent(profile, true));
        Assert.Null(originalGrant.Authorize(profile, true));
        other.Activate(profile);
        Assert.False(originalGrant.IsCurrent(profile, true));
        Assert.True(store.DispatchPolicy().IsCurrent(profile, true));
        other.Save(other.ReadSettings() with { Profiles = [profile with { Model = "other/model" }] },
            new Dictionary<Guid, string?>());
        Assert.Equal("other/model", store.ReadAutomaticProfile()?.Model);
        Assert.False(originalGrant.IsCurrent(profile, true));
        Assert.Equal(CloudProcessingMode.Controlled, store.ProcessingMode);
        other.SetLocalOnly();
        Assert.Null(store.AutomaticConsentId);
        Assert.Null(store.ReadAutomaticProfile());
    });

    [Theory]
    [InlineData(false, RecognitionTechnicalResult.ApiError)]
    [InlineData(true, RecognitionTechnicalResult.Cancelled)]
    public void Error_or_cancellation_preserves_original_and_attempt_on_restart(bool cancel, RecognitionTechnicalResult expected) =>
        Sta(() => RunOnDispatcher(async () =>
        {
            using var harness = new DesktopHarness();
            var (vm, material) = CreateMaterial(harness);
            var provider = new PausedProvider(failure: CloudFailure.RateLimit);
            var profile = Enable(harness.Root);
            string source = CreatePdf(harness.Root);
            var work = vm.AttachAndRecognizeAsync(source, profileStore: profile, provider: provider);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (cancel) vm.CancelAutomaticRecognition();
            provider.Release.TrySetResult();
            await work;
            var original = Assert.Single(material.Documents);
            harness.Shell.CloseObjectCommand.Execute(null);
            harness.OpenRecent();
            var data = harness.Acts.Data!;
            var restored = Assert.Single(Assert.Single(data.Catalog.ObjectMaterials).Documents);
            Assert.Equal(original.Id, restored.Id);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(data.FullPath(restored)!));
            var history = new JsonRecognitionStore(Path.Combine(data.ObjectFolder!, ".docset", "recognition"));
            Assert.Equal(expected, Assert.Single(history.ReadAutomatic(restored.Id)).TechnicalResult);
            Assert.Equal(1, provider.Calls);
        }));

    private static (MaterialsViewModel Vm, ObjectMaterial Material) CreateMaterial(DesktopHarness harness)
    {
        harness.Shell.CreateObject("Учебный объект", "Учебный адрес");
        var vm = harness.Shell.Materials;
        Attach(vm.ObjectMaterials!);
        Attach(vm.ObjectDocuments!);
        var data = harness.Acts.Data!;
        var material = new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Учебный датчик", LocalManufacturer = "Завод" };
        vm.ObjectMaterials!.SelectRow(data.ObjectMaterials.Add(material));
        return (vm, material);
    }

    private static CloudVisionHttp GuardedTransport(CloudProfileStore store, HttpMessageHandler handler)
    {
        var snapshot = store.Snapshot;
        return store.Ai.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition, handler,
            capture: false, disposeHandler: true);
    }

    private static CloudProfileStore Enable(string root, bool verifiedFixtureTariff = false)
    {
        string directory = Path.Combine(root, "ai");
        var ledger = verifiedFixtureTariff ? new CloudBudgetLedger(directory, null, (_, tariff, _) => tariff.Version == "fixture") : null;
        var store = new CloudProfileStore(directory, ledger);
        var profile = new CloudProfile(Guid.NewGuid(), "Test", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "model");
        store.Save(new(true, profile.Id, Profiles: [profile]), new Dictionary<Guid, string?> { [profile.Id] = "test-key" });
        store.Activate(profile);
        return store;
    }

    private static string CreatePdf(string root, params string[] lines)
    {
        var path = Path.Combine(root, "учебный паспорт.pdf");
        using var pdf = new PdfDocumentBuilder();
        var page = pdf.AddPage(PageSize.A4);
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        if (lines.Length == 0) lines = ["Product passport", "Document number: UCH-42", "Date of issue: 05.04.2026"];
        for (int index = 0; index < lines.Length; index++)
            page.AddText(lines[index], index == 0 ? 23 : 19, new PdfPoint(45, 770 - 50 * index), font);
        File.WriteAllBytes(path, pdf.Build());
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

    private const string SampleVerificationReply = """
        {"type":"passport","type_source":{"page":1,"quote":"ПАСПОРТ"},
         "number":{"page":1,"quote":"Номер паспорта: TEST-42","value":"TEST-42"},
         "issued":null,"expires":null,"manufacturer":null,"product":null,"models":null}
        """;

    private sealed class RecordingDispatcher(string rawJson) : IAiRequestDispatcher
    {
        public AiAccessSnapshot? Snapshot { get; private set; }
        public AiStructuredRequest? Request { get; private set; }
        public int Calls { get; private set; }

        public Task<AiDispatchResult> DispatchAsync(AiAccessSnapshot snapshot, AiStructuredRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Snapshot = snapshot;
            Request = request;
            return Task.FromResult(new AiDispatchResult(AiDispatchStatus.Succeeded, Guid.NewGuid(), Guid.NewGuid(),
                snapshot.ProfileId, snapshot.PolicyRevision, snapshot.Route?.Model, RawJson: rawJson,
                TransportInvoked: true));
        }
    }

    private sealed class EmptyPdfText : IPdfTextExtractor
    {
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) => [];
    }

    private sealed class FixedPageImages(int count) : IPageImages
    {
        public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IPageImageDocument>(new Document(count));

        private sealed class Document(int count) : IPageImageDocument
        {
            public int Count => count;
            public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) =>
                Task.FromResult(new PageImage(new byte[] { 0xFF, 0xD8, 0x01 }, 16, 16));
            public void Dispose() { }
        }
    }

    private sealed class PausedPageOcr : IImageOcr
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken)
        {
            if (page > 12)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return new RecognizedPage(page, RecognitionProvider.LocalOcr,
                [new TextBlock($"Synthetic OCR page {page}")], Unreadable: false);
        }
    }

    private sealed class PausedProvider(string? response = null, CloudFailure? failure = null,
        bool returnAfterCancellation = false) : IAutomaticVisionProvider
    {
        public CloudProviderKind Kind => CloudProviderKind.OpenRouter;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();

        public async Task<CloudReply> ExtractRequisitesAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken)
        {
            Calls++;
            Started.TrySetResult();
            if (returnAfterCancellation) await Release.Task;
            else await Release.Task.WaitAsync(cancellationToken);
            if (failure is { } problem) throw new CloudRequestException(problem);
            return new(response ?? """
                {"type":"passport","type_source":{"page":1,"quote":"Product passport"},
                 "number":{"page":1,"quote":"Document number: UCH-42","value":"UCH-42","meaning":"document"},
                 "date":{"page":1,"quote":"Date of issue: 05.04.2026","value":"2026-04-05","meaning":"issue"},
                 "valid_from":null,"expiration":null,"ambiguous":false}
                """, profile.Model, new());
        }
    }

    private sealed class PartialReply(int? pauseAt = null, Action? onPost = null) : HttpMessageHandler
    {
        public const string Body = """
            {"type":"passport","type_source":{"page":1,"quote":"Product passport"},
             "number":{"page":1,"quote":"Document number: UCH-42","value":"UCH-42","meaning":"document"},
             "date":{"page":1,"quote":"Date of issue: 05.04.2026","value":"2026-04-05"},
             "valid_from":null,"expiration":null,"ambiguous":false}
            """;
        public int Calls { get; private set; }
        public string? LastModel { get; private set; }
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            onPost?.Invoke();
            if (Calls == pauseAt)
            {
                Paused.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(45), cancellationToken);
            }
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            LastModel = json.RootElement.GetProperty("model").GetString();
            Assert.Single(json.RootElement.GetProperty("messages")[1].GetProperty("content").EnumerateArray(),
                part => part.GetProperty("type").GetString() == "image_url");
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { id = "gen-partial-pdf", choices = new[] { new
                    { finish_reason = "stop", message = new { content = Body } } } })
            };
        }
    }
}
