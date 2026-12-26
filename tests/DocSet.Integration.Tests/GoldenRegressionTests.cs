using DocSet.Application.Generation;
using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

/// <summary>
/// Первый regression-тест DocSet целиком: seed case-001 → SQLite → новый экземпляр хранилища (как после перезапуска)
/// → mapping → генерация сценарием приложения → semantic diff Фазы 1B с эталоном legacy. Golden Case не меняется.
/// </summary>
[Collection(SliceCollection.Name)]
public sealed class GoldenRegressionTests(SliceFixture slice)
{
    [Theory]
    [InlineData(35)]
    [InlineData(36)]
    [InlineData(43)]
    [InlineData(45)]
    public void T10_Unchanged_Case_001_Matches_Legacy(int legacyId)
    {
        // Отдельная рабочая область и «перезапуск»: хранилище, в которое писал seed, закрыто; читаем новым.
        string root = Path.Combine(slice.Root, "regression-" + legacyId);
        var workspace = new FileSystemObjectWorkspace(root);
        var (location, _) = GoldenCaseSeeder.Seed(workspace, slice.Files);

        using var repo = new FileSystemObjectWorkspace(root).Open(location);
        var act = repo.LoadActs().Single(a => a.LegacyId == legacyId);
        var outcome = new AosrGenerationService(repo, new AosrDocumentRenderer(), location).Generate(act.Id);

        string expectedPath = slice.Files.ExpectedDocx(AosrDocumentMapper.Map(act, repo.LoadCatalog()).ActNumber);
        var expected = DocxSnapshot.Load(expectedPath);
        var actual = DocxSnapshot.Load(outcome.FullPath);
        var diff = DocxComparer.CompareContent(expected, actual)
            .Concat(DocxComparer.CompareStructure(expected, actual))
            .Concat(DocxComparer.CompareNormalizedXml(expected, actual))
            .ToList();
        Assert.True(diff.Count == 0, $"{diff.Count} отличий от legacy, первое: {diff.FirstOrDefault()}");
        Assert.Empty(DocxValidation.Validate(outcome.FullPath).Errors);

        // Golden Case и оригинальный шаблон не изменились.
        foreach (var (path, hash) in slice.ProtectedHashes)
        {
            Assert.Equal(hash, SliceFixture.Sha256(path));
        }
    }

    [Fact]
    public void User_Edits_Change_Only_Expected_Places()
    {
        var location = slice.SeedCopy("edited-object");
        Guid actId;
        Guid excludedDocument;
        using (var repo = slice.Workspace.Open(location))
        {
            var act = repo.LoadActs().Single(a => a.LegacyId == 43);
            actId = act.Id;
            var catalog = repo.LoadCatalog();
            var om = catalog.ObjectMaterial(act.Materials[0].ObjectMaterialId)!;
            excludedDocument = catalog.DocumentsOf(om)[1].Id; // «Паспорт № б/н б/д»
            act.Copies = "7";
            act.SetMaterialDocumentIncluded(om.Id, excludedDocument, false);
            repo.SaveActs([act], []);
        }

        using var reopened = slice.Workspace.Open(location);
        var outcome = new AosrGenerationService(reopened, new AosrDocumentRenderer(), location).Generate(actId);
        var expected = DocxSnapshot.Load(slice.Files.ExpectedDocx("КАН(секции 3)-2"));
        var actual = DocxSnapshot.Load(outcome.FullPath);

        // Структура: таблицы, секции, колонтитулы те же; на одно приложение меньше — один нумерованный абзац.
        var structure = DocxComparer.CompareStructure(expected, actual).Select(d => $"{d.What}: {d.Expected}→{d.Actual}").ToList();
        Assert.Equal(["абзацев: 162→161", "нумерованных абзацев: 3→2"], structure);
        var changes = DocxComparer.CompareContent(expected, actual);
        var removed = changes.Where(c => c.Expected.Length > 0).Select(c => c.Expected).ToList();
        var added = changes.Where(c => c.Actual.Length > 0).Select(c => c.Actual).ToList();

        // п. 3: из перечня ушёл паспорт; приложения: ушла строка паспорта; экземпляров: 5 → 7.
        Assert.All(removed, r => Assert.True(r.Contains("Паспорт", StringComparison.Ordinal) || r.Contains('5'), r));
        Assert.Contains(added, a => a.Contains('7') && !a.Contains("Паспорт", StringComparison.Ordinal));
        Assert.Contains(added, a => a.Contains("Сертификат соответствия", StringComparison.Ordinal) && !a.Contains("Паспорт", StringComparison.Ordinal));
        Assert.DoesNotContain(added, a => a.Contains("Паспорт № б/н", StringComparison.Ordinal));
        Assert.True(changes.Count <= 8, $"Слишком много отличий: {changes.Count}");
    }
}
