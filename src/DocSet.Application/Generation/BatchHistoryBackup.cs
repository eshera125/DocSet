using DocSet.Application.Objects;

namespace DocSet.Application.Generation;

public sealed record BatchBackupFile(string RelativePath, string Sha256);
public sealed record BatchBackupPlan(Guid Id, BatchStatus Status, string SourceFolder, string ArchiveFolder,
    string JournalPath, string PortableJournal, IReadOnlyList<BatchBackupFile> Files);

public static class BatchHistoryBackup
{
    public static IReadOnlyList<BatchBackupPlan> Read(string objectFolder, IDocumentFiles files, bool portableOnly = false) =>
        new BatchJournal(new ObjectLocation(Path.GetFileName(objectFolder), objectFolder), files).BackupPlans(portableOnly);
}
