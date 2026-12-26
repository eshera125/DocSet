namespace DocSet.Application.Objects;

public enum DocumentFileState
{
    NotAttached, Missing, Verified, HashMismatch, AccessDenied, UnsafePath, ReadError, Unverified, StoreUnavailable
}

public sealed record DocumentFileStatus(string Text, string? Path = null, string? Hash = null)
{
    public bool Available => Hash is not null;
    public DocumentFileState State { get; init; }
    public long? Length { get; init; }

    public static DocumentFileStatus Inspect(IDocumentFiles? files, string? root, string? relative, string? expected,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(relative)) return new("нет файла") { State = DocumentFileState.NotAttached };
        if (files is null || root is null) return new("хранилище недоступно") { State = DocumentFileState.StoreUnavailable };
        string? path = null;
        try
        {
            path = files.Resolve(root, relative);
            if (path is null) return new("небезопасный путь") { State = DocumentFileState.UnsafePath };
            string actual = files.Hash(path, cancellationToken);
            long length = new FileInfo(path).Length;
            if (string.IsNullOrEmpty(expected))
                return new("есть (без сохранённого SHA-256)", path, actual) { State = DocumentFileState.Unverified, Length = length };
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                ? new("есть", path, actual) { State = DocumentFileState.Verified, Length = length }
                : new("повреждён (SHA-256)", path) { State = DocumentFileState.HashMismatch, Length = length };
        }
        catch (FileNotFoundException) { return new("не найден", path) { State = DocumentFileState.Missing }; }
        catch (DirectoryNotFoundException) { return new("не найден", path) { State = DocumentFileState.Missing }; }
        catch (UnauthorizedAccessException) { return new("нет доступа", path) { State = DocumentFileState.AccessDenied }; }
        catch (IOException) { return new("ошибка чтения", path) { State = DocumentFileState.ReadError }; }
        catch (InvalidOperationException) { return new("небезопасный путь") { State = DocumentFileState.UnsafePath }; }
    }
}
