using System.Text;
using DocSet.Application.Objects;

namespace DocSet.Application.Library;

public sealed record DocumentExportItem(ObjectDocumentFile Document, string RelativeTarget, DocumentFileStatus Source);
public sealed record DocumentExportPreview(IReadOnlyList<DocumentExportItem> Items)
{
    public int AvailableCount => Items.Count(i => i.Source.State == DocumentFileState.Verified);
    public long AvailableBytes => Items.Where(i => i.Source.State == DocumentFileState.Verified).Sum(i => i.Source.Length ?? 0);
    public int SkippedCount => Items.Count - AvailableCount;
}
public sealed record DocumentExportResult(string Folder, int Files, long Bytes, int Skipped);
public sealed record DocumentExportProgress(int Done, int Total);

public sealed partial class ObjectData
{
    public DocumentExportPreview PreviewExport(IReadOnlyList<ObjectDocumentFile> documents, CancellationToken cancellationToken = default,
        IProgress<DocumentExportProgress>? progress = null)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inspected = new Dictionary<(string?, string?), DocumentFileStatus>();
        var items = new List<DocumentExportItem>(documents.Count);
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Folders.Any(folder => !StoragePath.IsWindowsSegment(folder)) || !StoragePath.IsWindowsSegment(document.Name))
                throw new InvalidOperationException("В плане экспорта есть небезопасное имя");
            string folder = Path.Combine(document.Folders.ToArray());
            string stem = Path.GetFileNameWithoutExtension(document.Name);
            string extension = Path.GetExtension(document.Name);
            string target = Path.Combine(folder, DocumentFileNames.FitPortableSegment(stem, extension));
            for (int i = 2; !paths.Add(target); i++)
                target = Path.Combine(folder, DocumentFileNames.FitPortableSegment(stem, $" ({i})" + extension));
            var key = (document.RelativePath, document.ExpectedHash);
            if (!inspected.TryGetValue(key, out var status)) inspected.Add(key, status = Inspect(document, cancellationToken));
            items.Add(new(document, target, status));
            progress?.Report(new(items.Count, documents.Count));
        }
        return new(items.AsReadOnly());
    }

    public DocumentExportResult PublishExport(DocumentExportPreview preview, string destination, bool allowSkipped = false,
        CancellationToken cancellationToken = default, IProgress<DocumentExportProgress>? progress = null)
    {
        if (preview.AvailableCount == 0 || preview.SkippedCount > 0 && !allowSkipped)
            throw new InvalidOperationException("Полный экспорт заблокирован. Проверьте пропущенные документы.");
        cancellationToken.ThrowIfCancellationRequested();
        var files = Files ?? throw new InvalidOperationException("Хранилище недоступно");
        string parent = CheckExportFolder(destination);
        using var held = files.HoldDirectory(parent, create: true);
        CheckExportFolder(parent);
        string staging = StoragePath.Require(parent, ".incomplete-docset-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            int count = 0;
            long bytes = 0;
            var missing = new List<string>();
            foreach (var item in preview.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.Source.State != DocumentFileState.Verified)
                {
                    missing.Add($"{item.RelativeTarget} — {item.Source.Text}");
                }
                else
                {
                    var source = Inspect(item.Document, cancellationToken);
                    if (source.State != DocumentFileState.Verified || source.Path is null || source.Length != item.Source.Length)
                        throw new IOException($"Файл изменился после проверки: {item.RelativeTarget}. {source.Text}");
                    string target = StoragePath.Require(staging, item.RelativeTarget);
                    using var targetFolder = files.HoldDirectory(Path.GetDirectoryName(target)!, create: true);
                    files.CopyVerified(source.Path, target, item.Document.ExpectedHash!, cancellationToken);
                    count++;
                    bytes += source.Length ?? 0;
                }
                progress?.Report(new(count + missing.Count, preview.Items.Count));
            }
            if (missing.Count > 0)
            {
                string report = StoragePath.Require(staging, "Отчёт о пропущенных документах.txt");
                using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                writer.WriteLine("Выгружены только проверенные документы. Пропущено: " + missing.Count);
                foreach (string line in missing) writer.WriteLine(line);
            }
            string baseName = DocumentFileNames.Segment("Экспорт " + Catalog.Site.Name, "Экспорт объекта");
            if (missing.Count > 0) baseName = DocumentFileNames.Segment("Неполный экспорт " + Catalog.Site.Name);
            var existing = Directory.EnumerateFileSystemEntries(parent).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int suffix = 1; ; suffix++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = DocumentFileNames.FitPortableSegment(baseName, suffix == 1 ? "" : $" ({suffix})");
                if (existing.Contains(name)) continue;
                string target = StoragePath.Require(parent, name);
                try
                {
                    Directory.Move(staging, target);
                    return new(target, count, bytes, missing.Count);
                }
                catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
        {
            try
            {
                if (StoragePath.HasLink(staging)) throw new IOException("Временный каталог был изменён");
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Экспорт прерван. Временный результат остался в " + staging, new AggregateException(error, cleanup));
            }
            throw;
        }
    }

    private string CheckExportFolder(string folder)
    {
        if (folder.StartsWith(@"\\?\", StringComparison.Ordinal) || folder.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new InvalidOperationException("Выберите обычную папку Windows.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (string root in new[] { ObjectFolder, LibraryFolder }.OfType<string>())
        {
            string managed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (string.Equals(full, managed, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(Path.EndsInDirectorySeparator(managed) ? managed : managed + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выберите папку вне управляемого хранилища DocSet.");
        }
        if (StoragePath.HasLink(full)) throw new InvalidOperationException("Путь экспорта содержит файловую ссылку.");
        (Files as IExportDestinationGuard)?.CheckExportDestination(full);
        return full;
    }
}
