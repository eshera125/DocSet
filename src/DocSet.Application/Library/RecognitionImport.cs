using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed partial class ObjectData
{
    public MaterialDocument ApplyRecognition(ObjectMaterial material, MaterialDocument? existing,
        MaterialDocument requisites, string pdf, string expectedHash, IReadOnlyList<RecognitionInputPage> pages,
        IReadOnlyList<RecognizedField> confirmed, IRecognitionStore history)
    {
        if (!Catalog.ObjectMaterials.Contains(material) || existing is not null && !material.Documents.Contains(existing))
            throw new InvalidOperationException("Выберите действующий материал и документ этого объекта.");
        if (Files is not IVersionedDocumentFiles versions || ObjectFolder is null)
            throw new InvalidOperationException("Импорт требует хранилища версий объекта.");
        if (pages.Count is < 1 or > RecognitionLimits.MaxPagesPerFile || string.IsNullOrWhiteSpace(requisites.Kind))
            throw new ArgumentException("Укажите тип документа и страницы.");
        if (pages.Any(item => item.Page < 1 || item.Page > item.Result.Pages.Count) ||
            confirmed.Any(field => field.Verification != Verification.Confirmed))
            throw new InvalidOperationException("Проверьте выбранные страницы и подтвердите реквизиты.");

        bool cloud = pages.Any(item => item.Result.Cloud is not null);
        if (cloud && (pages.Any(item => item.Result.Id != pages[0].Result.Id) ||
            !pages.Select(item => item.Page).SequenceEqual(Enumerable.Range(1, pages[0].Result.Pages.Count)) ||
            !string.Equals(expectedHash, pages[0].Result.Source.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Облачный результат сохраняется вместе с полным исходным файлом.");
        var document = existing ?? requisites.CopyAs(MaterialDocumentScope.Object);
        var requisitesBefore = document.Snapshot();
        string root = ObjectFolder;
        var bindings = new List<VersionBinding>();
        string context = MaterialFileContext(material.Id);
        var staged = new MaterialDocument { Id = document.Id, FileHash = expectedHash };
        StageFile(staged, pdf, root, context, bindings);

        var originals = new Dictionary<Guid, Guid?>();
        foreach (var item in pages.DistinctBy(item => item.Result.Id))
        {
            var source = item.Result.Source;
            if (string.Equals(source.Sha256, staged.FileHash, StringComparison.OrdinalIgnoreCase))
            {
                originals[item.Result.Id] = bindings.FirstOrDefault(binding => binding.Context == context)?.After ??
                    CurrentVersion(versions, root, context, document.Id);
                continue;
            }
            var original = new MaterialDocument
            {
                Id = StableGuid.From($"ocr-source/{document.Id:N}/{source.Sha256}/{source.OriginalName}"),
                FileHash = source.Sha256
            };
            string originalContext = "ocr-source:" + document.Id;
            // Связь хранит исходник вместе с историей версии, включая отменённый импорт.
            var sourceBindings = new List<VersionBinding>();
            StageFile(original, source.Path, root, originalContext, sourceBindings);
            BindVersions(sourceBindings, true);
            originals[item.Result.Id] = CurrentVersion(versions, root, originalContext, original.Id);
        }

        var sources = pages.Select((item, index) => new ImportPage(item.Result.Id, item.Result.Source.OriginalName,
            item.Result.Source.Sha256, item.Page, index + 1, originals[item.Result.Id])).ToArray();
        var previous = (document.FilePath, document.FileHash);
        var next = (staged.FilePath, staged.FileHash);

        void Change(bool forward)
        {
            BindVersions(bindings, forward);
            (document.FilePath, document.FileHash) = forward ? next : previous;
            if (existing is null)
            {
                if (forward) material.Documents.Add(document);
                else material.Documents.Remove(document);
                RefreshMaterialWorkflow(material);
            }
            else
            {
                if (cloud)
                {
                    var values = forward ? requisites : requisitesBefore;
                    document.Kind = values.Kind;
                    document.Number = forward && values.Number.Length == 0 ? requisitesBefore.Number : values.Number;
                    document.Dates = forward ? MergeDates(requisitesBefore.Dates, values.Dates) : requisitesBefore.Dates;
                    document.Issuer = forward && values.Issuer.Length == 0 ? requisitesBefore.Issuer : values.Issuer;
                    document.SheetCount = values.SheetCount;
                    document.Note = forward && values.Note.Length > 0
                        ? string.Join("\n", requisitesBefore.Note.Split('\n').Concat(values.Note.Split('\n'))
                            .Where(line => line.Length > 0).Distinct(StringComparer.Ordinal)) : requisitesBefore.Note;
                }
                OnFileChanged(document);
            }
        }

        static MaterialDocumentDates MergeDates(MaterialDocumentDates before, MaterialDocumentDates after)
        {
            foreach (var slot in Enum.GetValues<MaterialDateSlot>())
                if (after.Get(slot) is { } date)
                    before = before.WithDate(slot, date);
            return before;
        }

        void Apply(bool forward)
        {
            Change(forward);
            try { history.RecordImport(new(document.Id, material.Id, expectedHash, sources, DateTimeOffset.UtcNow, confirmed, forward,
                cloud ? pages[0].Result.Cloud?.Id : null)); }
            catch { Change(!forward); throw; }
        }

        var previousMaterial = _currentObjectMaterial;
        if (previousMaterial != material) SelectObjectMaterial(material);
        try
        {
            Apply(true);
            ObjectDocuments.History.Push(new DelegateAction("Импорт распознанного документа", () => Apply(false), () => Apply(true)));
        }
        finally
        {
            if (previousMaterial != material) SelectObjectMaterial(previousMaterial);
        }
        return document;
    }
}
