namespace DocSet.Application.Generation;

public sealed record PdfSource(string Path, int Pages);
public sealed record PdfBookmark(string Title, int Page, IReadOnlyList<PdfBookmark> Children);

public interface IPdfBatchEngine
{
    string CheckAvailability(CancellationToken cancellationToken);
    int Inspect(string path, CancellationToken cancellationToken);
    void ValidateImage(string path, CancellationToken cancellationToken);
    int ConvertOffice(string input, string output, CancellationToken cancellationToken);
    int ConvertImage(string input, string output, CancellationToken cancellationToken);
    int Merge(IReadOnlyList<PdfSource> sources, IReadOnlyList<PdfBookmark> bookmarks, string output, string workingFolder, CancellationToken cancellationToken);
}
