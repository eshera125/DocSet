using DocSet.Application.Objects;
using DocSet.Domain.Acts;

namespace DocSet.Application.Generation;

public sealed record PdfAttachmentSelection(Guid ActId, string Context, Guid DocumentId);
public sealed record BatchPdfPart(string Name, string Hash, string Title, int FirstPage, int Pages, Guid? FileVersionId = null);
public sealed record BatchPdfOutput(string Name, string Hash, int Pages, string Engine,
    IReadOnlyList<BatchPdfPart> Parts, IReadOnlyList<PdfBookmark> Bookmarks);

public static class BatchPdfSections
{
    public static IReadOnlyList<KitSection> All { get; } = Array.AsReadOnly(Enum.GetValues<KitSection>());

    public static string Title(KitSection section) => section switch
    {
        KitSection.Schemes => "Исполнительные схемы", KitSection.Protocols => "Протоколы испытаний",
        KitSection.Materials => "Документы на материалы и оборудование", KitSection.Design => "Рабочая документация",
        _ => "Другие приложения",
    };

    public static IEnumerable<KitSection> Order(BatchActPlan act, BatchOutputOptions options) =>
        options.PdfSections?.Distinct() ?? act.SectionOrder.Concat(All).Distinct();

    internal static bool Includes(BatchActPlan act, BatchOutputOptions options, KitAttachment attachment) =>
        Order(act, options).Contains(attachment.Section) &&
        (attachment.DocumentId is not { } id || options.ExcludedPdfAttachments?.Contains(new(act.ActId, attachment.Context, id)) != true);
}

internal sealed class BatchPdfProcessor(IPdfBatchEngine engine, IDocumentFiles files)
{
    public (BatchPlan Plan, string Version) Check(BatchPlan plan, BatchOutputOptions options, CancellationToken cancellationToken)
    {
        string version;
        try { version = engine.CheckAvailability(cancellationToken); }
        catch (IOException e) { return (WithUnavailable(plan, e.Message), ""); }
        var acts = new List<BatchActPlan>();
        var pdfFailures = new Dictionary<(string Hash, bool Image), string?>();
        foreach (var act in plan.Acts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var issues = act.Issues.Where(i => !i.Code.StartsWith("pdf.", StringComparison.Ordinal)).ToList();
            foreach (var attachment in act.Preflight?.Attachments.Where(a => a.Exists && BatchPdfSections.Includes(act, options, a)) ?? [])
            {
                string extension = Extension(attachment);
                if (extension is ".pdf" or ".png" or ".jpg" or ".jpeg")
                {
                    var key = (attachment.Hash!, extension != ".pdf");
                    if (!pdfFailures.TryGetValue(key, out var reason))
                    {
                        try
                        {
                            if (key.Item2) engine.ValidateImage(attachment.SourcePath, cancellationToken);
                            else engine.Inspect(attachment.SourcePath, cancellationToken);
                        }
                        catch (IOException e) { reason = e.Message; }
                        pdfFailures.Add(key, reason);
                    }
                    if (reason is not null)
                        issues.Add(new(BatchIssueLevel.Warning, "pdf.invalid", $"{attachment.Description} — {reason}", attachment.DocumentId, attachment.Context));
                }
                else
                {
                    issues.Add(new(BatchIssueLevel.Warning, "pdf.unsupported", $"{attachment.Description} — формат {extension} пропускается в PDF", attachment.DocumentId, attachment.Context));
                }
            }
            acts.Add(act with { Issues = issues });
        }
        return (plan with { Acts = acts }, version);
    }

    public static BatchPlan WithUnavailable(BatchPlan plan, string reason) => plan with
    {
        Acts = plan.Acts.Select(a => a with { Issues = [.. a.Issues.Where(i => !i.Code.StartsWith("pdf.", StringComparison.Ordinal)),
            new(BatchIssueLevel.Error, "pdf.engine", reason)] }).ToArray(),
    };

    public BatchPdfOutput Act(BatchActPlan act, AosrGenerationOutcome kit, BatchOutputOptions options,
        string staging, string version, bool draft, CancellationToken cancellationToken)
    {
        string work = StoragePath.Require(staging, ".pdf-work");
        Directory.CreateDirectory(work);
        try
        {
            var documents = kit.Files.Where(f => f.Source is null).ToArray();
            var sources = new List<PdfSource>();
            var parts = new List<BatchPdfPart>();
            var sections = new List<PdfBookmark>();
            int nextPage = 0;

            void Add(KitFile file, string title)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Verify(file.FullPath, file.Hash!);
                string output = StoragePath.Require(work, $"{sources.Count + 1:D4}.pdf");
                var attachment = file.Source;
                int pages;
                if (attachment is null) pages = engine.ConvertOffice(file.FullPath, output, cancellationToken);
                else if (Extension(attachment) == ".pdf")
                {
                    output = file.FullPath;
                    pages = engine.Inspect(output, cancellationToken);
                }
                else pages = engine.ConvertImage(file.FullPath, output, cancellationToken);
                Verify(file.FullPath, file.Hash!);
                if (pages <= 0 || (attachment is not null && Extension(attachment) != ".pdf" && pages != 1))
                    throw new IOException("Некорректное число страниц PDF: " + title);
                sources.Add(new(output, pages));
                parts.Add(new(Path.GetFileName(file.FullPath), file.Hash!, title, nextPage + 1, pages, attachment?.VersionId));
                nextPage += pages;
            }

            Add(documents.Single(f => f.Kind == ActTypes.Aosr), act.Title);
            var registries = documents.Where(f => f.Kind != ActTypes.Aosr).ToArray();
            if (registries.Length > 0) sections.Add(new("Реестры", nextPage, []));
            foreach (var registry in registries) Add(registry, registry.Kind);

            foreach (var section in BatchPdfSections.Order(act, options))
            {
                var selected = kit.Files.Where(f => f.Source is { } a && a.Section == section && BatchPdfSections.Includes(act, options, a) &&
                    !act.Issues.Any(i => (i.Code is "pdf.invalid" or "pdf.unsupported") && i.DocumentId == a.DocumentId && i.Context == a.Context)).ToArray();
                if (selected.Length == 0) continue;
                sections.Add(new(BatchPdfSections.Title(section), nextPage, []));
                foreach (var file in selected) Add(file, file.Source!.Description);
            }

            string heading = (draft ? "Черновик " : "") + act.Title;
            PdfBookmark[] bookmarks = [new(heading, 0, sections)];
            string name = DocumentFileNames.Name("комплект.pdf", heading + " - комплект");
            // Отдельная рабочая папка защищает уже скопированные приложения при конфликте имён.
            var built = Merge(work, work, name, sources, bookmarks, parts, version, cancellationToken);
            foreach (var source in kit.Files) Verify(source.FullPath, source.Hash!);
            string allocated = name;
            for (int suffix = 2; File.Exists(Path.Combine(staging, allocated)); suffix++)
                allocated = $"{Path.GetFileNameWithoutExtension(name)} ({suffix}).pdf";
            File.Move(StoragePath.Require(work, name), StoragePath.Require(staging, allocated), overwrite: false);
            return built with { Name = allocated };
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    public BatchPdfOutput Combine(string folder, IReadOnlyList<BatchActResult> acts, string version,
        Action<BatchPdfOutput> record, CancellationToken cancellationToken)
    {
        var sources = new List<PdfSource>();
        var parts = new List<BatchPdfPart>();
        var bookmarks = new List<PdfBookmark>();
        int nextPage = 0;
        foreach (var act in acts.Where(a => a.Pdf is not null))
        {
            var pdf = act.Pdf!;
            string path = StoragePath.Require(folder, Path.Combine(act.Folder!, pdf.Name));
            Verify(path, pdf.Hash);
            sources.Add(new(path, pdf.Pages));
            parts.Add(new(Path.Combine(act.Folder!, pdf.Name), pdf.Hash, act.Title, nextPage + 1, pdf.Pages));
            bookmarks.AddRange(pdf.Bookmarks.Select(b => Offset(b, nextPage)));
            nextPage += pdf.Pages;
        }
        string work = StoragePath.Require(folder, ".pdf-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string name = acts.All(a => a.Status == BatchActStatus.Published) ? "АОСР - общий комплект.pdf" : "АОСР - общий комплект с замечаниями.pdf";
            var output = Merge(work, work, name, sources, bookmarks, parts, version, cancellationToken);
            foreach (var part in parts) Verify(StoragePath.Require(folder, part.Name), part.Hash);
            cancellationToken.ThrowIfCancellationRequested();
            record(output);
            File.Move(StoragePath.Require(work, name), StoragePath.Require(folder, name), overwrite: false);
            return output;
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    private BatchPdfOutput Merge(string outputFolder, string work, string name, List<PdfSource> sources,
        IReadOnlyList<PdfBookmark> bookmarks, List<BatchPdfPart> parts, string version, CancellationToken cancellationToken)
    {
        string output = StoragePath.Require(outputFolder, name);
        int total = engine.Merge(sources, bookmarks, output, work, cancellationToken);
        if (total <= 0 || total != sources.Sum(s => s.Pages)) throw new IOException("Количество страниц комплекта не соответствует плану");
        using (var stream = new FileStream(output, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) stream.Flush(flushToDisk: true);
        return new(name, files.Hash(output), total, version, parts, bookmarks);
    }

    private static PdfBookmark Offset(PdfBookmark bookmark, int amount) =>
        bookmark with { Page = bookmark.Page + amount, Children = bookmark.Children.Select(b => Offset(b, amount)).ToArray() };

    private void Verify(string path, string hash)
    {
        if (!string.Equals(files.Hash(path), hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 изменился: " + Path.GetFileName(path));
    }

    private static string Extension(KitAttachment file) => Path.GetExtension(file.OriginalName ?? file.FileName).ToLowerInvariant();
}
