using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

public sealed partial class FileSystemDocumentFiles : IWorkingDraftStore
{
    internal const string DraftDirectory = ".drafts";
    private const int DraftFormat = 1;
    private sealed record DraftEnvelope(int Format, Guid Id, DateTimeOffset WrittenAt, string Payload, string PayloadHash);
    private sealed record DraftSave(string Stamp, Guid OperationId);

    IReadOnlyList<DraftEntry> IWorkingDraftStore.Read(string root)
    {
        string folder = StoragePath.Require(root, DraftDirectory);
        if (!Directory.Exists(folder)) return [];
        using var mutation = StorageMutation.Enter(root);
        using var lease = HoldDirectory(folder, create: false);
        return Directory.EnumerateFiles(folder, "*.json").Select(path =>
        {
            Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id);
            var entry = ReadDraft(path, id);
            string link = Path.ChangeExtension(path, ".save");
            try
            {
                using var input = StorageHandles.OpenRead(link);
                if (JsonSerializer.Deserialize<DraftSave>(input) is { } save && save.Stamp == entry.Stamp)
                    entry = entry with { ProposedSaveId = save.OperationId };
            }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException) { }
            return entry;
        }).OrderByDescending(entry => entry.WrittenAt).ThenBy(entry => entry.Id).ToArray();
    }

    DraftEntry IWorkingDraftStore.Write(string root, Guid id, WorkingDraft draft, DateTimeOffset time)
    {
        using var mutation = StorageMutation.Enter(root);
        string folder = StoragePath.Require(root, DraftDirectory);
        using var lease = HoldDirectory(folder, create: true);
        string name = id.ToString("N");
        string target = StoragePath.Require(folder, name + ".json");
        string payload = SnapshotJson.Write(draft);
        if (File.Exists(target) && ReadDraft(target, id) is { Draft: { } prior } entry &&
            SnapshotJson.Write(prior) == payload)
            return entry;

        var envelope = new DraftEnvelope(DraftFormat, id, time, payload, Digest(Encoding.UTF8.GetBytes(payload)));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(envelope);
        string temporary = StoragePath.Require(folder, name + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            checkpoint?.Invoke("draft:Flushed");
            File.Move(temporary, target, overwrite: true);
            return new(id, Digest(bytes), time, draft, null);
        }
        finally { File.Delete(temporary); }
    }

    bool IWorkingDraftStore.Remove(string root, DraftEntry entry)
    {
        using var mutation = StorageMutation.Enter(root);
        string folder = StoragePath.Require(root, DraftDirectory);
        if (!Directory.Exists(folder) || entry.Id == Guid.Empty || entry.Stamp.Length == 0) return false;
        using var lease = HoldDirectory(folder, create: false);
        string path = StoragePath.Require(folder, entry.Id.ToString("N") + ".json");
        if (!File.Exists(path) || ReadDraft(path, entry.Id).Stamp != entry.Stamp) return false;
        File.Delete(path);
        File.Delete(Path.ChangeExtension(path, ".save"));
        return true;
    }

    void IWorkingDraftStore.LinkSave(string root, DraftEntry entry, Guid operationId)
    {
        using var mutation = StorageMutation.Enter(root);
        string folder = StoragePath.Require(root, DraftDirectory);
        using var lease = HoldDirectory(folder, create: false);
        string path = StoragePath.Require(folder, entry.Id.ToString("N") + ".json");
        if (ReadDraft(path, entry.Id).Stamp != entry.Stamp) return;
        Workspace.ConstructionDirectory.Write(Path.ChangeExtension(path, ".save"), new DraftSave(entry.Stamp, operationId));
    }

    private static DraftEntry ReadDraft(string path, Guid id)
    {
        string stamp = "";
        try
        {
            using var input = StorageHandles.OpenRead(path);
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            stamp = Digest(bytes);
            var envelope = JsonSerializer.Deserialize<DraftEnvelope>(bytes);
            if (envelope is null || envelope.Format != DraftFormat)
                throw new InvalidDataException("Версия формата черновика не поддерживается.");
            if (id == Guid.Empty || id != envelope.Id || envelope.Payload is null ||
                Digest(Encoding.UTF8.GetBytes(envelope.Payload)) != envelope.PayloadHash)
                throw new InvalidDataException("Контрольная сумма или ID черновика не совпадает.");
            var draft = SnapshotJson.Read<WorkingDraft>(envelope.Payload);
            if (draft.Revision is null || draft.Content?.Catalog?.Site?.Id != draft.Revision.ObjectId ||
                draft.Content.Acts is null || draft.Content.Library is null || draft.Content.MaterialVersions is null ||
                draft.Content.Inputs is null || draft.Files is null)
                throw new InvalidDataException("Нарушен состав черновика.");
            return new(id, stamp, envelope.WrittenAt, draft, null);
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error) || error is InvalidDataException)
        {
            return new(id, stamp, DateTimeOffset.MinValue, null, Path.GetFileName(path) + " — " + error.Message);
        }
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
