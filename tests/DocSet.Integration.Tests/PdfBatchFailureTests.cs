using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Domain.Library;

namespace DocSet.Integration.Tests;

public sealed class PdfBatchFailureTests
{
    [Fact]
    public void UnsupportedAndInvalidAttachmentsAreExplicitAndConversionFailurePreservesEditables()
    {
        using var test = new BatchTestObject();
        using var session = test.Open();
        var act = test.NewAct(session, 1);
        foreach (string name in new[] { "Схема.dwg", "Протокол.pdf", "Фото.png" })
        {
            var stored = test.Import(session, name, "это повреждённый или неподдерживаемый файл");
            var attachment = new SupportingDocument
            {
                ObjectId = act.ObjectId, Title = name, Number = "1", FilePath = stored.RelativePath, FileHash = stored.Hash,
            };
            ((IVersionedDocumentFiles)session.Files).Register(test.Location.Folder, "document", attachment.Id, stored, name);
            session.Catalog.AddSupportingDocument(attachment);
            act.SupportingDocumentIds.Add(attachment.Id);
        }
        session.Save(BatchTestObject.NoLibraryChanges, new([act], [], session.Catalog));
        var service = new BatchGenerationService(session.Generation, session.Files, test.Location, new FailingEngine());
        var options = new BatchOutputOptions(Pdf: true, CombinedPdf: true);
        var plan = service.Prepare(session.Generation.PlanBatch([act.Id]), options);
        Assert.Single(plan.Acts[0].Issues, i => i.Code == "pdf.unsupported");
        Assert.Equal(2, plan.Acts[0].Issues.Count(i => i.Code == "pdf.invalid"));

        var result = service.Generate(plan, options, test.Output, BatchReleaseMode.DraftsAllowed);
        var item = Assert.Single(result.Acts);
        Assert.Equal(BatchStatus.Partial, result.Status);
        Assert.Equal(BatchActStatus.EditableOnly, item.Status);
        Assert.Null(result.CombinedPdf);
        var kit = BatchGenerationTests.ReadKit(result, item);
        Assert.Contains(kit.Issues, i => i.Code == "pdf.conversion");
        Assert.Null(kit.Pdf);
        Assert.Contains(kit.Outputs, o => o.Kind == "АОСР" && o.Name.EndsWith(".docx"));
        Assert.DoesNotContain(kit.Outputs, o => o.Kind == "PDF-комплект");
    }

    private sealed class FailingEngine : IPdfBatchEngine
    {
        public string CheckAvailability(CancellationToken token) => "Проверка отказа";
        public int Inspect(string path, CancellationToken token) => throw new IOException("Некорректный PDF");
        public void ValidateImage(string path, CancellationToken token) => throw new IOException("Некорректное изображение");
        public int ConvertOffice(string input, string output, CancellationToken token) => throw new IOException("Конвертация прервана");
        public int ConvertImage(string input, string output, CancellationToken token) => throw new InvalidOperationException();
        public int Merge(IReadOnlyList<PdfSource> sources, IReadOnlyList<PdfBookmark> bookmarks, string output, string workingFolder,
            CancellationToken token) => throw new InvalidOperationException();
    }
}
