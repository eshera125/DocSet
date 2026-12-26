using DocSet.Domain.Library;

namespace DocSet.Application.Generation;

/// <summary>Поля исходного .docset-kit.json сохранены, дополнительные поля описывают пакетный выпуск.</summary>
public sealed record KitManifest(Guid GenerationId, Guid ActId, Guid? InputVersionId, string Status,
    IReadOnlyList<DocumentFileLink>? InputFiles, IReadOnlyDictionary<string, string>? Templates,
    IReadOnlyList<KitManifestOutput> Outputs, IReadOnlyList<string> Files,
    IReadOnlyList<KitManifestAttachment> Attachments, IReadOnlyList<KitManifestMissing> Missing)
{
    public Guid? BatchGenerationId { get; init; }
    public int? BatchOrder { get; init; }
    public DateTimeOffset? GeneratedAt { get; init; }
    public string? InputHash { get; init; }
    public IReadOnlyList<KitManifestInput> InputHashes { get; init; } = [];
    public IReadOnlyList<BatchIssue> Issues { get; init; } = [];
    public BatchPdfOutput? Pdf { get; init; }
    public string ReleaseKind { get; init; } = "Final";
    public int? RevisionNumber { get; init; }
}

public sealed record KitManifestInput(DocumentFileLink Link, string? Sha256);
public sealed record KitManifestOutput(string Name, string? Hash, string Kind);
public sealed record KitManifestAttachment(Guid? DocumentId, Guid? VersionId, string Description, string Name,
    string? Hash, string Context, KitSection Section);
public sealed record KitManifestMissing(Guid? DocumentId, string Description, string? Status);
