using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Integration.Tests;

/// <summary>
/// Число листов документа материала (PageCount = <see cref="MaterialDocument.SheetCount"/>) в разделе «Приложения»
/// сформированного DOCX АОСР: у каждого документа — своё, в том же оформлении, что у исполнительной схемы
/// («… на 2л.»), по той же настройке объекта «число листов в приложениях». п. 3 не меняется. Неизвестное — не печатается.
/// Реальный пример — АОСР 43 из Golden case-001 (копия объекта; Golden Case не меняется).
/// </summary>
[Collection(SliceCollection.Name)]
public sealed class AppendixSheetCountTests(SliceFixture slice)
{
    [Fact]
    public void Appendix_Prints_Sheet_Count_Of_Each_Material_Document_Like_Schemes()
    {
        var (location, actId, docs) = Prepare("appendix-sheets", registryThreshold: null);
        using var repo = slice.Workspace.Open(location);
        var outcome = new AosrGenerationService(repo, new AosrDocumentRenderer(), location).Generate(actId);
        var lines = DocxSnapshot.Load(outcome.FullPath).TextLines;
        var act = repo.LoadActs().Single(a => a.Id == actId);
        var texts = AosrProjection.Build(act, repo.LoadCatalog());

        // Схема — как и раньше, «на Nл.».
        Assert.Contains(lines, l => l.Contains("Исполнительная схема", StringComparison.Ordinal) && l.Contains("л.", StringComparison.Ordinal));

        // Два документа одного материала — две отдельные записи, у каждой своё число листов (4 и 2).
        string first = AosrProjection.MaterialDocumentText(docs[0]);
        string second = AosrProjection.MaterialDocumentText(docs[1]);
        Assert.Contains(lines, l => l.Contains(first + " на 4л.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(second + " на 2л.", StringComparison.Ordinal));
        Assert.Contains(texts.Attachments, a => a.EndsWith(first + " на 4л.", StringComparison.Ordinal));
        Assert.Contains(texts.Attachments, a => a.EndsWith(second + " на 2л.", StringComparison.Ordinal));

        // п. 3 — без числа листов (текст материала и реквизитов документов, как в форме).
        Assert.DoesNotContain("на 4л.", texts.Materials, StringComparison.Ordinal);
        Assert.DoesNotContain("на 2л.", texts.Materials, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_Sheet_Count_Is_Not_Invented()
    {
        var (location, actId, docs) = Prepare("appendix-sheets-unknown", registryThreshold: null, firstSheets: null);
        using var repo = slice.Workspace.Open(location);
        var outcome = new AosrGenerationService(repo, new AosrDocumentRenderer(), location).Generate(actId);
        var lines = DocxSnapshot.Load(outcome.FullPath).TextLines;

        string first = AosrProjection.MaterialDocumentText(docs[0]);
        Assert.Contains(lines, l => l.Contains(first, StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(first + " на", StringComparison.Ordinal)); // ни «на 1л.», ни другого числа
        Assert.Contains(lines, l => l.Contains(AosrProjection.MaterialDocumentText(docs[1]) + " на 2л.", StringComparison.Ordinal));
    }

    [Fact]
    public void With_Material_Registry_Appendix_References_Registry_And_Schemes_Keep_Sheets()
    {
        var (location, actId, docs) = Prepare("appendix-sheets-registry", registryThreshold: 1);
        using var repo = slice.Workspace.Open(location);
        var outcome = new AosrGenerationService(repo, new AosrDocumentRenderer(), location, registryRenderer: new RegistryRenderer()).Generate(actId);
        var lines = DocxSnapshot.Load(outcome.FullPath).TextLines;

        // Документы материалов — в реестре (там своя колонка «Кол. листов»); в «Приложениях» — ссылка на реестр.
        Assert.Contains(lines, l => l.Contains(AosrRegistries.MaterialsTitle, StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(AosrProjection.MaterialDocumentText(docs[0]) + " на 4л.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Исполнительная схема", StringComparison.Ordinal) && l.Contains("л.", StringComparison.Ordinal));
        Assert.Contains(outcome.Files, f => f.Kind == Domain.Acts.GeneratedArtifact.KindMaterialRegistry);

        var act = repo.LoadActs().Single(a => a.Id == actId);
        var rows = AosrRegistries.MaterialRows(act, repo.LoadCatalog());
        Assert.Contains(rows, r => r.Sheets == 4);
        Assert.Contains(rows, r => r.Sheets == 2);
    }

    /// <summary>
    /// Копия объекта case-001; АОСР 43 (есть схема и документы материала): включено «число листов в приложениях»,
    /// у двух выбранных документов материала — 4 и 2 листа (или неизвестно), к акту добавлена схема с 2 листами при её отсутствии.
    /// </summary>
    private (ObjectLocation Location, Guid ActId, IReadOnlyList<MaterialDocument> Docs) Prepare(string name, int? registryThreshold, int? firstSheets = 4)
    {
        var location = slice.SeedCopy(name);
        using var repo = slice.Workspace.Open(location);
        var catalog = repo.LoadCatalog();
        var acts = repo.LoadActs().ToList();
        var act = acts.Single(a => a.LegacyId == 43);
        catalog.Site.Settings = catalog.Site.Settings with
        {
            SheetCountInAppendix = true,
            RegistryThreshold = registryThreshold ?? catalog.Site.Settings.RegistryThreshold,
        };

        var resolved = act.Materials.Select(catalog.Resolve).OfType<(string Name, IReadOnlyList<MaterialDocument> Documents)>()
            .First(r => r.Documents.Count >= 2);
        var docs = resolved.Documents.Take(2).ToList();
        docs[0].SheetCount = firstSheets;
        docs[1].SheetCount = 2;

        if (!act.SupportingDocumentIds.Any(id => catalog.SupportingDocument(id)?.Kind == SupportingDocumentKind.ExecutiveScheme))
        {
            var scheme = catalog.SupportingDocuments.First(d => d.Kind == SupportingDocumentKind.ExecutiveScheme);
            act.SupportingDocumentIds.Add(scheme.Id);
        }

        foreach (var s in act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>())
        {
            s.SheetCount ??= 2;
        }

        repo.ReplaceObject(catalog, acts);
        return (location, act.Id, docs);
    }
}
