using System.Text.Json;
using System.Text.Json.Serialization;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Objects;

/// <summary>Portable value snapshot. No store paths or repository implementation details.</summary>
public sealed record CatalogState(ObjectSite Site, List<Organization> Organizations, List<Person> Persons,
    List<PersonAssignment> Assignments, List<Material> Materials, List<ObjectMaterial> ObjectMaterials,
    List<SupportingDocument> SupportingDocuments, List<DesignDocument> DesignDocuments, List<NormativeDocument> NormativeDocuments)
{
    public static CatalogState From(ObjectCatalog c) => new(c.Site, [.. c.Organizations], [.. c.Persons], [.. c.Assignments],
        [.. c.Materials], [.. c.ObjectMaterials], [.. c.SupportingDocuments], [.. c.DesignDocuments], [.. c.NormativeDocuments]);
    public ObjectCatalog ToCatalog() => new(Site, Organizations, Persons, Assignments, Materials, ObjectMaterials, SupportingDocuments, DesignDocuments, NormativeDocuments);
    public static T DeepCopy<T>(T value) => SnapshotJson.Read<T>(SnapshotJson.Write(value));
}

public static class SnapshotJson
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new RoleSetConverter() } };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static void Write<T>(Stream stream, T value) => JsonSerializer.Serialize(stream, value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("Пустой снимок");
    private sealed class RoleSetConverter : JsonConverter<IReadOnlySet<SignatoryRole>>
    {
        public override IReadOnlySet<SignatoryRole> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<HashSet<SignatoryRole>>(ref reader, options)!;
        public override void Write(Utf8JsonWriter writer, IReadOnlySet<SignatoryRole> value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}

public sealed record ActInputVersion(Guid Id, Act Act, CatalogState Catalog, Dictionary<string, string> Templates,
    List<DocumentFileLink> Files, DateTimeOffset CreatedAt);

public sealed record ActReleaseRevision(Guid ActId, long ObjectRevision, Guid? PinnedInputId);

public interface IActInputVersions
{
    ActInputVersion? LoadActInput(Guid actId);
    ActInputVersion? LoadActInputById(Guid versionId) => LoadActInputHistory().SingleOrDefault(v => v.Id == versionId);
    IReadOnlyList<ActInputVersion> LoadActInputHistory();
    IReadOnlyList<ActInputVersion> LoadActInputHistory(Guid actId) => LoadActInputHistory().Where(v => v.Act.Id == actId).ToArray();
    ActReleaseRevision RequireRelease(Guid actId);
    void SaveActInput(ActReleaseRevision expected, ActInputVersion input);
    void PublishRelease(ActReleaseRevision expected, Action publish);
    void CommitGeneration(Guid operationId, ActReleaseRevision expected, ActInputVersion? input,
        IReadOnlyCollection<GeneratedArtifact> artifacts, Action publish);
    void CommitGeneration(Guid operationId, ActReleaseRevision expected, ActInputVersion? input,
        IReadOnlyCollection<GeneratedArtifact> artifacts, Action publish, ActLifecycleState? updatedLifecycle)
        => CommitGeneration(operationId, expected, input, artifacts, publish);
    bool HasRecordedGeneration(IReadOnlyCollection<GeneratedArtifact> artifacts);
}
