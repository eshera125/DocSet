using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

internal static class FileOperationJournal
{
    public static void Write(string root, StorageOperation operation)
    {
        string folder = StoragePath.Require(root, ".operations");
        using var directory = StorageHandles.HoldDirectory(folder, true);
        string path = StoragePath.Require(folder, operation.Id.ToString("N") + ".json");
        string temporary = StoragePath.Require(folder, operation.Id.ToString("N") + ".new");
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(SnapshotJson.Write(operation));
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
        File.Move(temporary, path, true);
    }

    public static IReadOnlyList<StorageOperation> Read(string root)
    {
        string folder = StoragePath.Require(root, ".operations");
        if (!Directory.Exists(folder)) return [];
        using var directory = StorageHandles.HoldDirectory(folder, false);
        return Directory.EnumerateFiles(folder, "*.json").Select(p =>
        {
            string name = Path.GetFileName(p);
            bool hasId = Guid.TryParseExact(Path.GetFileNameWithoutExtension(p), "N", out var id);
            try
            {
                using var stream = StorageHandles.OpenRead(StoragePath.Require(folder, name));
                using var reader = new StreamReader(stream);
                var operation = SnapshotJson.Read<StorageOperation>(reader.ReadToEnd());
                if (!hasId || operation.Id != id || string.IsNullOrWhiteSpace(operation.Kind) ||
                    string.IsNullOrWhiteSpace(operation.State) || operation.Payload is null)
                    throw new InvalidDataException("Некорректная запись операции.");
                return operation;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or System.Text.Json.JsonException)
            {
                return new StorageOperation(id, "journal", "NeedsReview", "", DateTimeOffset.MinValue)
                {
                    Diagnostic = $"Журнал {Path.Combine(folder, name)} сохранён для проверки. {error.Message}",
                };
            }
        }).OrderBy(o => o.CreatedAt).ToList();
    }
}
