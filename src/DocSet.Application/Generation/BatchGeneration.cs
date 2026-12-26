using System.Text.Json;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;

namespace DocSet.Application.Generation;

public sealed record BatchOutputOptions(bool Docx = true, bool Xlsx = true, bool CopyAttachments = true, bool Pdf = false, bool CombinedPdf = false)
{
    public IReadOnlyList<KitSection>? PdfSections { get; init; }
    public IReadOnlyList<PdfAttachmentSelection>? ExcludedPdfAttachments { get; init; }
}

public enum BatchActStatus { Published, Draft, Skipped, Failed, Cancelled, EditableOnly }
public enum BatchStatus { Published, WithDrafts, Partial, Failed, Cancelled, Rejected, Interrupted }

public sealed record BatchActResult(Guid ActId, Guid? GenerationId, Guid? InputVersionId, string Title, string? Folder,
    BatchActStatus Status, IReadOnlyList<BatchIssue> Issues)
{
    public BatchPdfOutput? Pdf { get; init; }
}
public sealed record BatchResult(Guid GenerationId, string? Folder, DateTimeOffset StartedAt, BatchStatus Status,
    IReadOnlyList<BatchActResult> Acts)
{
    public BatchPdfOutput? CombinedPdf { get; init; }
    public IReadOnlyList<BatchIssue> Issues { get; init; } = [];
}
public sealed record BatchProgress(int Completed, int Total, string Message);

public sealed class BatchGenerationService(AosrGenerationService acts, IDocumentFiles files, ObjectLocation location, IPdfBatchEngine? engine = null)
{
    public const string StartManifest = ".docset-batch-start.json";
    public const string ResultManifest = ".docset-batch.json";
    private readonly BatchPdfProcessor? _pdf = engine is null ? null : new(engine, files);
    private readonly BatchJournal _journal = new(location, files);

    public IReadOnlyList<BatchResult> History() => _journal.Read();

    public IReadOnlyList<BatchIssue> Verify(Guid generationId, CancellationToken cancellationToken = default) =>
        _journal.Verify(generationId, cancellationToken);

    public BatchPlan Prepare(BatchPlan plan, BatchOutputOptions options, CancellationToken cancellationToken = default) =>
        CheckPdf(plan, options, cancellationToken).Plan;

    private (BatchPlan Plan, string Version) CheckPdf(BatchPlan plan, BatchOutputOptions options, CancellationToken cancellationToken)
    {
        if (options.Pdf)
            return _pdf?.Check(plan, options, cancellationToken) ?? (BatchPdfProcessor.WithUnavailable(plan, "Компоненты PDF не подключены"), "");
        return (plan with { Acts = plan.Acts.Select(a => a with { Issues = a.Issues.Where(i => !i.Code.StartsWith("pdf.", StringComparison.Ordinal)).ToArray() }).ToArray() }, "");
    }

    public BatchResult Generate(BatchPlan plan, BatchOutputOptions options, string destination,
        BatchReleaseMode mode = BatchReleaseMode.ReadyOnly, IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (plan.Acts.Count == 0) throw new ArgumentException("Выберите хотя бы один акт", nameof(plan));
        if (!options.Docx && !options.Xlsx && !options.CopyAttachments && !options.Pdf)
            throw new ArgumentException("Выберите выходные файлы", nameof(options));
        if (options.CombinedPdf && !options.Pdf) throw new ArgumentException("Общий PDF требует PDF отдельных актов", nameof(options));
        DateTimeOffset now = DateTimeOffset.Now;
        var generationId = Guid.NewGuid();
        string version;
        try { (plan, version) = CheckPdf(plan, options, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(generationId, null, now, BatchStatus.Cancelled,
                plan.Acts.Select(a => NotPublished(a, BatchActStatus.Cancelled, "Выпуск отменён")).ToArray());
        }
        if (mode == BatchReleaseMode.RequireAllReady && plan.Acts.Any(a => !a.IsReady))
            return new(generationId, null, now, BatchStatus.Rejected,
                plan.Acts.Select(a => NotPublished(a, BatchActStatus.Skipped, "Весь пакет отменён по результатам проверки")).ToArray());

        if (cancellationToken.IsCancellationRequested)
            return new(generationId, null, now, BatchStatus.Cancelled,
                plan.Acts.Select(a => NotPublished(a, BatchActStatus.Cancelled, "Выпуск отменён")).ToArray());

        string parent = Path.GetFullPath(destination);
        string relativeToObject = Path.GetRelativePath(location.Folder, parent);
        if (!Path.IsPathRooted(relativeToObject) && relativeToObject != ".." && !relativeToObject.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Выберите папку вне внутреннего каталога объекта", nameof(destination));
        using var held = files.HoldDirectory(parent, create: true);
        string folder = StoragePath.Require(parent, $"Выпуск АОСР {now:yyyy-MM-dd HH-mm-ss} {generationId:N}");
        using var batchDirectory = files.HoldDirectory(folder, create: true);
        var start = new BatchStart(generationId, now, options, mode, plan.IncludeDesign,
            plan.Acts.Select(a => new BatchSelection(a.ActId, a.InputVersionId, a.Title)).ToArray());
        _journal.Start(start, folder);
        WriteJson(folder, StartManifest, start);

        var results = new List<BatchActResult>();
        foreach (var act in plan.Acts)
        {
            int order = results.Count + 1;
            progress?.Report(new(order - 1, plan.Acts.Count, act.Title));
            var result = cancellationToken.IsCancellationRequested
                ? NotPublished(act, BatchActStatus.Cancelled, "Выпуск отменён")
                : ReleaseAct(act, plan.IncludeDesign, options, mode, folder, generationId, order, version, cancellationToken);
            _journal.ActFinished(generationId, order, result);
            results.Add(result);
        }
        BatchPdfOutput? combined = null;
        var issues = new List<BatchIssue>();
        if (options.CombinedPdf && !cancellationToken.IsCancellationRequested && results.Any(a => a.Pdf is not null))
        {
            progress?.Report(new(results.Count, plan.Acts.Count, "Формирование общего PDF"));
            try { combined = _pdf!.Combine(folder, results, version, pdf => _journal.CombinedPrepared(generationId, pdf), cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (IOException e) { issues.Add(new(BatchIssueLevel.Error, "pdf.combined", e.Message)); }
            catch (UnauthorizedAccessException e) { issues.Add(new(BatchIssueLevel.Error, "pdf.combined", e.Message)); }
        }
        var status = cancellationToken.IsCancellationRequested ? BatchStatus.Cancelled :
            issues.Count > 0 ? BatchStatus.Partial : Summarize(results);
        var batch = new BatchResult(generationId, folder, now, status, results.AsReadOnly()) { CombinedPdf = combined, Issues = issues };
        WriteJson(folder, ResultManifest, batch);
        _journal.Finish(batch, files.Hash(StoragePath.Require(folder, ResultManifest)));
        progress?.Report(new(results.Count, plan.Acts.Count, "Выпуск завершён"));
        return batch;
    }

    private BatchActResult ReleaseAct(BatchActPlan act, bool includeDesign, BatchOutputOptions options, BatchReleaseMode mode,
        string folder, Guid batchId, int order, string pdfVersion, CancellationToken cancellationToken)
    {
        if (!act.CanRelease(mode)) return NotPublished(act, BatchActStatus.Skipped, "Акт пропущен по результатам проверки");
        var preflight = act.Preflight!;
        if (!options.Pdf && !options.Docx && (!options.Xlsx || preflight.Texts.Registries.Count == 0) &&
            (!options.CopyAttachments || !preflight.Attachments.Any(a => a.Exists)))
            return NotPublished(act, BatchActStatus.Skipped, "Выбранных выходных файлов для этого акта нет");

        try
        {
            var kit = acts.GenerateForBatch(act, includeDesign, mode);
            cancellationToken.ThrowIfCancellationRequested();
            bool draft = mode == BatchReleaseMode.DraftOnly ||
                         kit.Intent == ReleaseIntent.Draft ||
                         kit.Artifact.Status is GeneratedArtifact.StatusDraft or GeneratedArtifact.StatusDraftPreview ||
                         !act.IsReady;
            string relative = $"{order:D3} {DocumentFileNames.Segment((draft ? "Черновик " : "") + act.Title)}";
            string final = StoragePath.Require(folder, relative);
            string staging = StoragePath.Require(folder, $".incomplete-{order:D3}-{kit.Artifact.Id:N}");
            var source = kit.Manifest!;
            var issues = source.Issues.Concat(act.Issues.Where(i => i.Code.StartsWith("pdf.", StringComparison.Ordinal))).ToList();
            var status = draft ? BatchActStatus.Draft : BatchActStatus.Published;
            BatchPdfOutput? pdf = null;
            BatchActResult outcome;
            using (files.HoldDirectory(staging, create: true))
            {
                var selected = kit.Files.Where(f => f.Kind switch
                {
                    "Приложение" => options.CopyAttachments,
                    GeneratedArtifact.KindMaterialRegistry or GeneratedArtifact.KindSupportingRegistry => options.Xlsx,
                    _ => options.Docx,
                }).ToArray();
                foreach (var file in selected)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    files.CopyVerified(file.FullPath, StoragePath.Require(staging, Path.GetFileName(file.FullPath)), file.Hash!);
                }

                var names = selected.Select(f => Path.GetFileName(f.FullPath)).ToList();
                var outputs = source.Outputs.Where(o => names.Contains(o.Name)).ToList();
                if (options.Pdf)
                {
                    issues.AddRange(kit.Preflight.Attachments.Where(a => !BatchPdfSections.Includes(act, options, a))
                        .Select(a => new BatchIssue(BatchIssueLevel.Information, "pdf.excluded", "Исключено из PDF — " + a.Description, a.DocumentId, a.Context)));
                    try
                    {
                        pdf = _pdf!.Act(act, kit, options, staging, pdfVersion, draft, cancellationToken);
                        names.Add(pdf.Name);
                        outputs.Add(new(pdf.Name, pdf.Hash, "PDF-комплект"));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
                    {
                        if (selected.Length == 0) throw new IOException("PDF не сформирован: " + e.Message, e);
                        issues.Add(new(BatchIssueLevel.Error, "pdf.conversion", "PDF не сформирован: " + e.Message));
                        status = BatchActStatus.EditableOnly;
                    }
                }
                var published = source with
                {
                    BatchGenerationId = batchId,
                    BatchOrder = order,
                    Status = status == BatchActStatus.EditableOnly ? "Ошибка PDF. Сохранены редактируемые файлы" : draft ? GeneratedArtifact.StatusDraft : source.Status,
                    ReleaseKind = draft ? "Draft" : "Final",
                    Outputs = outputs,
                    Files = names,
                    Attachments = source.Attachments.Where(a => names.Contains(a.Name)).ToArray(),
                    Issues = issues,
                    Pdf = pdf,
                };
                cancellationToken.ThrowIfCancellationRequested();
                WriteJson(staging, AosrGenerationService.ManifestName, published);
                outcome = new(act.ActId, source.GenerationId, source.InputVersionId, act.Title, relative, status, issues) { Pdf = pdf };
            }
            var expectedPin = kit.Intent == ReleaseIntent.Draft ? act.ReleaseRevision?.PinnedInputId : kit.Manifest!.InputVersionId;
            acts.PublishBatchOutput(act, expectedPin, () =>
            {
                _journal.ActPrepared(batchId, order, outcome, files.Hash(StoragePath.Require(staging, AosrGenerationService.ManifestName)));
                Directory.Move(staging, final);
            });
            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return NotPublished(act, BatchActStatus.Cancelled, "Выпуск отменён");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PreflightException or TemplateValidationException or ArgumentException)
        {
            return NotPublished(act, BatchActStatus.Failed, e.Message);
        }
    }

    private static BatchActResult NotPublished(BatchActPlan act, BatchActStatus status, string message) => new(
        act.ActId, null, act.InputVersionId, act.Title, null, status,
        [.. act.Issues, new(status == BatchActStatus.Failed ? BatchIssueLevel.Error : BatchIssueLevel.Information, "batch." + status, message)]);

    private static BatchStatus Summarize(IReadOnlyList<BatchActResult> results)
    {
        if (results.Any(a => a.Status == BatchActStatus.Cancelled)) return BatchStatus.Cancelled;
        if (results.All(a => a.Status == BatchActStatus.Published)) return BatchStatus.Published;
        if (results.All(a => a.Status is BatchActStatus.Published or BatchActStatus.Draft)) return BatchStatus.WithDrafts;
        return results.Any(a => a.Status is BatchActStatus.Published or BatchActStatus.Draft or BatchActStatus.EditableOnly) ? BatchStatus.Partial : BatchStatus.Failed;
    }

    internal static void WriteJson<T>(string folder, string name, T value)
    {
        string temporary = StoragePath.Require(folder, $".pending-{Guid.NewGuid():N}.json");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true });
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, StoragePath.Require(folder, name), overwrite: false);
    }

}
