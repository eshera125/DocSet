using System.Text.Json;
using DocSet.Application.Objects;

namespace DocSet.Application.Generation;

internal sealed record BatchSelection(Guid ActId, Guid? InputVersionId, string Title);
internal sealed record BatchStart(Guid GenerationId, DateTimeOffset StartedAt, BatchOutputOptions Options, BatchReleaseMode Mode,
    bool IncludeDesign, IReadOnlyList<BatchSelection> Acts);

internal sealed class BatchJournal(ObjectLocation location, IDocumentFiles files)
{
    private const string StartName = "start.json";
    private const string EndName = "result.json";
    private const string PdfName = "pdf.json";
    private string Root => StoragePath.Require(location.Folder, Path.Combine("generated", "batches"));
    private string Folder(Guid id) => StoragePath.Require(Root, id.ToString("N"));

    public void Start(BatchStart start, string destination) => Write(start.GenerationId, StartName, new Started(start, destination));

    public void ActPrepared(Guid id, int order, BatchActResult result, string hash) => Write(id, At(order, "ready"), new Prepared(result, hash));

    public void ActFinished(Guid id, int order, BatchActResult result)
    {
        if (result.Folder is null) Write(id, At(order, "outcome"), result);
    }

    public void CombinedPrepared(Guid id, BatchPdfOutput pdf) => Write(id, PdfName, pdf);

    public void Finish(BatchResult result, string hash) => Write(result.GenerationId, EndName, new Completed(result, hash));

    public IReadOnlyList<BatchResult> Read()
    {
        string root = Root;
        if (!Directory.Exists(root)) return [];
        using var held = files.HoldDirectory(root, false);
        var results = new List<BatchResult>();
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            try
            {
                string folder = Folder(id);
                var start = Read<Started>(folder, StartName);
                if (start is null) continue;
                if (start.Plan.GenerationId != id) throw new InvalidDataException("GenerationId журнала отличается от имени каталога");
                var result = Read<Completed>(folder, EndName)?.Result ?? Interrupted(folder, start);
                results.Add(Path.IsPathFullyQualified(start.Destination) ? result : result with { Folder = Destination(start) });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                results.Add(new(id, null, DateTimeOffset.MinValue, BatchStatus.Interrupted, [])
                { Issues = [new(BatchIssueLevel.Error, "history.unreadable", e.Message)] });
            }
        }
        return results.OrderByDescending(r => r.StartedAt).ToArray();
    }

    public IReadOnlyList<BatchIssue> Verify(Guid generationId, CancellationToken cancellationToken)
    {
        var issues = new List<BatchIssue>();
        string journal = Folder(generationId);
        var start = Read<Started>(journal, StartName);
        if (start is null || start.Plan.GenerationId != generationId)
            return [new(BatchIssueLevel.Error, "history.missing", "Нет записи журнала для выбранного выпуска")];
        string folder = Destination(start);
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) || StoragePath.HasLink(folder))
            return [new(BatchIssueLevel.Error, "history.destination", "Папка выпуска недоступна по сохранённому пути")];

        void VerifyFile(string root, string name, string? expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Matches(root, name, expected)) issues.Add(new(BatchIssueLevel.Error, "history.hash", $"Файл отсутствует или изменён — {name}"));
        }

        var completed = Read<Completed>(journal, EndName);
        var result = completed?.Result ?? Interrupted(journal, start);
        if (completed is not null) VerifyFile(folder, BatchGenerationService.ResultManifest, completed.Hash);
        var inventory = (files as IVersionedDocumentFiles)?.Inventory(location.Folder);
        var versions = inventory?.Versions.ToDictionary(v => v.Id);
        var locations = inventory?.Locations.ToDictionary(l => l.VersionId);
        for (int i = 0; i < result.Acts.Count; i++)
        {
            var item = result.Acts[i];
            if (item.Folder is null) continue;
            var ready = Read<Prepared>(journal, At(i + 1, "ready"));
            string? kitFolder = StoragePath.Resolve(folder, item.Folder);
            if (kitFolder is null)
            {
                issues.Add(new(BatchIssueLevel.Error, "history.location", "Недоступен безопасный путь комплекта — " + item.Title));
                continue;
            }
            int count = issues.Count;
            VerifyFile(kitFolder, AosrGenerationService.ManifestName, ready?.Hash);
            if (issues.Count != count) continue;
            var kit = Read<KitManifest>(kitFolder, AosrGenerationService.ManifestName)!;
            if (kit.ActId != item.ActId || kit.GenerationId != item.GenerationId || kit.InputVersionId != item.InputVersionId ||
                kit.BatchGenerationId != result.GenerationId || kit.BatchOrder != i + 1)
                issues.Add(new(BatchIssueLevel.Error, "history.identity", "Манифест принадлежит другому выпуску — " + item.Title));
            foreach (var file in kit.Outputs) VerifyFile(kitFolder, file.Name, file.Hash);
            foreach (var input in kit.InputHashes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var indexed = versions?.GetValueOrDefault(input.Link.VersionId);
                var stored = locations?.GetValueOrDefault(input.Link.VersionId);
                if (indexed is null || stored is null || indexed.Sha256 != input.Sha256 || !Matches(location.Folder, stored.RelativePath, input.Sha256))
                    issues.Add(new(BatchIssueLevel.Error, "history.input", "Недоступна закреплённая версия — " + (indexed?.OriginalName ?? input.Link.VersionId.ToString()), input.Link.DocumentId, input.Link.Context));
            }
        }
        if (result.CombinedPdf is { } pdf) VerifyFile(folder, pdf.Name, pdf.Hash);
        if (issues.Count == 0) issues.Add(new(BatchIssueLevel.Information, "history.verified", "Контрольные суммы зарегистрированных файлов совпали"));
        return issues;
    }

    private BatchResult Interrupted(string journal, Started start)
    {
        string destination = Destination(start);
        var results = new List<BatchActResult>();
        foreach (var selection in start.Plan.Acts)
        {
            int order = results.Count + 1;
            var outcome = Read<BatchActResult>(journal, At(order, "outcome"));
            var ready = Read<Prepared>(journal, At(order, "ready"));
            string? folder = ready?.Result.Folder;
            if (outcome is not null) results.Add(outcome);
            else if (ready is not null && folder is not null && Matches(destination,
                Path.Combine(folder, AosrGenerationService.ManifestName), ready.Hash)) results.Add(ready.Result);
            else results.Add(new(selection.ActId, null, selection.InputVersionId, selection.Title, null, BatchActStatus.Cancelled,
                [new(BatchIssueLevel.Warning, "history.interrupted", "Завершённая публикация акта отсутствует") ]));
        }
        var pdf = Read<BatchPdfOutput>(journal, PdfName);
        return new(start.Plan.GenerationId, destination, start.Plan.StartedAt, BatchStatus.Interrupted, results)
        { CombinedPdf = pdf is not null && Matches(destination, pdf.Name, pdf.Hash) ? pdf : null };
    }

    private string Destination(Started start) => Path.IsPathFullyQualified(start.Destination)
        ? start.Destination : StoragePath.Require(location.Folder, start.Destination);

    internal IReadOnlyList<BatchBackupPlan> BackupPlans(bool portableOnly)
    {
        if (!Directory.Exists(Root)) return [];
        using var lease = files.HoldDirectory(Root, create: false);
        return Directory.EnumerateDirectories(Root).Select(folder =>
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) return null;
            var start = Read<Started>(folder, StartName);
            if (start is null) return null;
            if (start.Plan.GenerationId != id || portableOnly && Path.IsPathFullyQualified(start.Destination))
                throw new InvalidDataException("Некорректная привязка журнала пакетного выпуска: " + id);
            var finish = Read<Completed>(folder, EndName);
            var result = finish?.Result ?? Interrupted(folder, start);
            string destination = Destination(start);
            var outputs = new List<BatchBackupFile>();
            var recordedStart = Read<BatchStart>(destination, BatchGenerationService.StartManifest);
            if (recordedStart is not null)
            {
                if (SnapshotJson.Write(recordedStart) != SnapshotJson.Write(start.Plan))
                    throw new InvalidDataException("Начальный манифест выпуска отличается от журнала: " + id);
                Add(BatchGenerationService.StartManifest, files.Hash(StoragePath.Require(destination, BatchGenerationService.StartManifest)));
            }
            if (finish is not null) Add(BatchGenerationService.ResultManifest, finish.Hash);
            for (int i = 0; i < result.Acts.Count; i++)
            {
                var act = result.Acts[i];
                if (act.Folder is not { } kitFolder) continue;
                string manifest = Path.Combine(kitFolder, AosrGenerationService.ManifestName);
                var ready = Read<Prepared>(folder, At(i + 1, "ready"));
                Add(manifest, ready?.Hash);
                var kit = Read<KitManifest>(StoragePath.Require(destination, kitFolder), AosrGenerationService.ManifestName)!;
                if (kit.ActId != act.ActId || kit.GenerationId != act.GenerationId || kit.InputVersionId != act.InputVersionId ||
                    kit.BatchGenerationId != id || kit.BatchOrder != i + 1)
                    throw new InvalidDataException("Манифест комплекта относится к другому выпуску: " + id);
                foreach (var output in kit.Outputs) Add(Path.Combine(kitFolder, output.Name), output.Hash);
            }
            if (result.CombinedPdf is { } pdf) Add(pdf.Name, pdf.Hash);
            string archive = Path.Combine("generated", "archived-batches", id.ToString("N"));
            return new BatchBackupPlan(id, result.Status, destination, archive,
                Path.GetRelativePath(location.Folder, Path.Combine(folder, StartName)),
                JsonSerializer.Serialize(start with { Destination = archive }), outputs);

            void Add(string relative, string? hash)
            {
                if (hash is null || !Matches(destination, relative, hash))
                    throw new InvalidDataException("Файл пакетного выпуска отсутствует или повреждён: " + relative);
                outputs.Add(new(relative, hash));
            }
        }).OfType<BatchBackupPlan>().ToArray();
    }

    private bool Matches(string folder, string name, string? expected)
    {
        if (expected is null) return false;
        try { return string.Equals(files.Hash(StoragePath.Require(folder, name)), expected, StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    private void Write<T>(Guid id, string name, T value)
    {
        using var mutation = (files as IStorageCleanup)?.HoldMutations(location.Folder);
        string folder = Folder(id);
        using var held = files.HoldDirectory(folder, true);
        BatchGenerationService.WriteJson(folder, name, value);
    }

    private static T? Read<T>(string folder, string name) where T : class
    {
        string path = StoragePath.Require(folder, name);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("Пустая запись журнала — " + name);
    }

    private static string At(int order, string state) => $"{order:D4}-{state}.json";

    private sealed record Started(BatchStart Plan, string Destination);
    private sealed record Prepared(BatchActResult Result, string Hash);
    private sealed record Completed(BatchResult Result, string Hash);
}
