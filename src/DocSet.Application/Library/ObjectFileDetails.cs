using System.Security.Cryptography;
using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record ObjectFileVersion(FileVersion Version, string? RelativePath, bool IsCurrent, DocumentFileStatus Status);
public sealed record ObjectFileUsage(string ActNumber, string WorkName, DateTimeOffset? InputDate, bool Published);

public sealed partial class ObjectData
{
    private static string MaterialFileContext(Guid materialId) => "material:" + materialId;

    public IReadOnlyList<ObjectFileVersion> FileVersions(ObjectDocumentFile document, IReadOnlyList<ObjectDocumentFile> documents)
    {
        if (Files is not IVersionedDocumentFiles files || ObjectFolder is null) return [];
        var inventory = files.Inventory(ObjectFolder);
        var locations = inventory.Locations.ToDictionary(location => location.VersionId, location => location.RelativePath);
        var records = inventory.Records.Where(record => record.DocumentId == document.DocumentId).ToList();
        var context = records.SingleOrDefault(record => record.Context == document.Context);
        var legacy = records.SingleOrDefault(record => record.Context == "document");
        bool uniqueOwner = documents.Count(row => row.DocumentId == document.DocumentId) == 1
            && records.All(record => record.Context == document.Context || record.Context == "document");

        bool MatchesCurrent(FileVersion version) => document.HasFile
            && SamePath(locations.GetValueOrDefault(version.Id), document.RelativePath)
            && string.Equals(version.Sha256, document.ExpectedHash, StringComparison.OrdinalIgnoreCase);
        var matching = inventory.Versions.Where(v => (v.FileRecordId == context?.Id ||
            v.FileRecordId == legacy?.Id && uniqueOwner) && MatchesCurrent(v)).ToList();
        var bound = inventory.Links.FirstOrDefault(link => link.Context == document.Context && link.DocumentId == document.DocumentId)
            ?? (uniqueOwner ? inventory.Links.FirstOrDefault(link => link.Context == "document" && link.DocumentId == document.DocumentId) : null);
        var current = matching.FirstOrDefault(v => v.Id == bound?.VersionId)
            ?? matching.LastOrDefault(v => v.FileRecordId == context?.Id)
            ?? matching.LastOrDefault();
        return inventory.Versions
            .Where(v => v.FileRecordId == context?.Id || uniqueOwner && v.FileRecordId == legacy?.Id)
            .OrderByDescending(v => v.Id == current?.Id).ThenByDescending(v => v.CreatedAt)
            .Select(v => new ObjectFileVersion(v, locations.GetValueOrDefault(v.Id), v.Id == current?.Id,
                locations.TryGetValue(v.Id, out var path)
                    ? DocumentFileStatus.Inspect(files, ObjectFolder, path, v.Sha256)
                    : new("размещение отсутствует") { State = DocumentFileState.Missing })).ToList();
    }

    public IReadOnlyList<ObjectFileUsage> FileUsage(ObjectDocumentFile document, IObjectRepository? repository)
    {
        bool UsedBy(Act act) => document.MaterialId is { } materialId
            ? act.Materials.Any(m => m.ObjectMaterialId == materialId && m.Includes(document.DocumentId)
                && Catalog.ObjectMaterial(materialId) is { } material && Catalog.DocumentsOf(material).Any(d => d.Id == document.DocumentId))
            : document.Context == "design"
                ? act.DesignRefs.Any(reference => reference.DesignDocumentId == document.DocumentId)
                : act.SupportingDocumentIds.Contains(document.DocumentId);
        var usage = Acts.Where(UsedBy).Select(act =>
            new ObjectFileUsage(ActNumbering.FinalNumber(act, Catalog.Site.Settings.NumberMask), act.WorkName, null, false)).ToList();
        if (repository is IActInputVersions versions)
        {
            var published = (Files is IStorageOperations operations && ObjectFolder is { } root
                ? operations.ReadOperations(root).Where(o => o.Kind == "kit" && o.State == "Completed")
                    .Select(o => PublishedInput(root, SnapshotJson.Read<PendingKit>(o.Payload))).ToHashSet()
                : []);
            usage.AddRange(versions.LoadActInputHistory().Where(input =>
                    input.Files.Any(link => link.Context == document.Context && link.DocumentId == document.DocumentId))
                .Select(input => new ObjectFileUsage(ActNumbering.FinalNumber(input.Act, input.Catalog.Site.Settings.NumberMask),
                    input.Act.WorkName, input.CreatedAt, published.Contains(input.Id))));
        }
        return usage;
    }

    private Guid? PublishedInput(string root, PendingKit kit)
    {
        if (kit.InputVersionId is { } id) return id;
        if (kit.Input is { } input) return input.Id;
        if (!kit.Hashes.TryGetValue(AosrGenerationService.ManifestName, out var expected)) return null;
        try
        {
            string? path = Files?.Resolve(root, Path.Combine(kit.Final, AosrGenerationService.ManifestName));
            if (path is null) return null;
            byte[] manifest = File.ReadAllBytes(path);
            if (!Convert.ToHexString(SHA256.HashData(manifest)).Equals(expected, StringComparison.OrdinalIgnoreCase)) return null;
            return JsonSerializer.Deserialize<KitManifest>(manifest)?.InputVersionId;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            return null;
        }
    }

    private static bool SamePath(string? left, string? right) =>
        string.Equals(left?.Replace('\\', '/'), right?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
