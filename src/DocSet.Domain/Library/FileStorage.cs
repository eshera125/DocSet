namespace DocSet.Domain.Library;

public sealed record FileRecord(Guid Id, string Context, Guid DocumentId);
public sealed record FileVersion(Guid Id, Guid FileRecordId, string Sha256, long Length, string OriginalName, DateTimeOffset CreatedAt);
public sealed record FileLocation(Guid StoreId, Guid VersionId, string RelativePath);
public sealed record DocumentFileLink(string Context, Guid DocumentId, Guid VersionId, string Role, int Order);
public sealed record FileInventory(Guid StoreId, IReadOnlyList<FileRecord> Records, IReadOnlyList<FileVersion> Versions,
    IReadOnlyList<FileLocation> Locations, IReadOnlyList<DocumentFileLink> Links);
