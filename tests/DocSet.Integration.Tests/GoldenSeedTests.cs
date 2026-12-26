using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;

namespace DocSet.Integration.Tests;

/// <summary>
/// Seed Golden Case → SQLite и mapping «доменный акт → данные документа».
/// Эталон mapping — значения, которые legacy вычислил сам (кэш Power Query qВсеДанныеВАкт в книге case-001,
/// путь извлечения Фазы 1B). Сравниваются значения всех закладок и удаляемые блоки — для каждого АОСР объекта.
/// </summary>
[Collection(SliceCollection.Name)]
public sealed class GoldenSeedTests(SliceFixture slice)
{
    [Fact]
    public void Seed_Imports_All_Aosr_With_Links_And_Reports_Skipped_Rows()
    {
        using var repo = slice.Workspace.Open(slice.Location);
        using var library = slice.Workspace.OpenLibrary();
        var acts = repo.LoadActs();
        var catalog = repo.LoadCatalog(library);

        Assert.Equal(56, acts.Count);
        Assert.All(acts, a => Assert.Equal(ActTypes.Aosr, a.ActType));
        Assert.Equal(60, catalog.ObjectMaterials.Count);
        Assert.True(catalog.Materials.Count >= 60); // общая библиотека — карточки всех объектов рабочей области
        Assert.Equal(120, catalog.ObjectMaterials.Sum(m => catalog.DocumentsOf(m).Count));
        Assert.Equal(280, catalog.NormativeDocuments.Count); // общий справочник НТД: legacy База_НТД — 285 строк, из них 5 точных дублей
        Assert.True(catalog.Assignments.Count >= 20);
        Assert.Contains(slice.Import.Report, r => r.Contains("не АОСР", StringComparison.Ordinal));
        // Битых ссылок «[id]» нет; свободный текст в ячейках схем отбрасывается так же, как в legacy, и попадает в отчёт.
        Assert.DoesNotContain(slice.Import.Report, r => r.Contains(": нет ", StringComparison.Ordinal) || r.Contains("отсутствующего", StringComparison.Ordinal));

        var act43 = acts.Single(a => a.LegacyId == 43);
        Assert.Equal(4, act43.Signatories.Count);
        Assert.Single(act43.Materials);
        Assert.Equal(3, act43.DesignDocumentIds.Count());
        Assert.All(act43.DesignRefs, r => Assert.True(r.InPoint2 && r.InPoint6));
        Assert.Equal(3, act43.NormativeRefs.Count);
        Assert.All(act43.NormativeRefs, r => Assert.NotNull(r.NormativeDocumentId));
        Assert.Single(act43.SupportingDocumentIds);
    }

    [Fact]
    public void T8_Mapping_From_Sqlite_Equals_Legacy_Power_Query_For_Every_Aosr()
    {
        using var repo = slice.Workspace.Open(slice.Location);
        var catalog = repo.LoadCatalog();
        int compared = 0;
        int registries = 0;
        var mismatches = new List<string>();
        foreach (var act in repo.LoadActs())
        {
            // Правило «нужен реестр» DocSet должно совпадать с legacy (CountIf > 5 и флаги СоздатьРеестр*).
            bool docsetNeedsRegistry = AosrRegistries.Plan(act, catalog).Count > 0;
            AosrDocumentData legacy;
            try
            {
                legacy = GoldenCaseAosrExtractor.Extract(slice.Files.WorkbookPath, act.LegacyId!.Value);
            }
            catch (NotSupportedException)
            {
                registries++;
                if (!docsetNeedsRegistry)
                {
                    mismatches.Add($"id {act.LegacyId}: legacy строит реестр, DocSet — нет");
                }

                continue; // реестр > 5 документов — вне среза
            }

            if (docsetNeedsRegistry)
            {
                mismatches.Add($"id {act.LegacyId}: DocSet требует реестр, legacy — нет");
            }

            var mapped = AosrDocumentMapper.Map(act, catalog);
            var expected = AosrBookmarkMap.Build(legacy);
            var actual = AosrBookmarkMap.Build(mapped);
            foreach (var (key, value) in expected.Bookmarks)
            {
                string got = actual.Bookmarks.GetValueOrDefault(key) ?? "<нет>";
                if (!string.Equals(Normalize(value), Normalize(got), StringComparison.Ordinal))
                {
                    mismatches.Add($"id {act.LegacyId} «{key}»: legacy=[{value}] docset=[{got}]");
                }
            }

            if (!expected.RemoveTablesContainingBookmarks.Order().SequenceEqual(actual.RemoveTablesContainingBookmarks.Order()))
            {
                mismatches.Add($"id {act.LegacyId}: удаляемые блоки различаются");
            }

            compared++;
        }

        Assert.True(compared >= 25 && compared + registries == 56, $"Сравнено актов: {compared}, с реестром: {registries}");
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} расхождений:\n" + string.Join("\n", mismatches.Take(20)));
    }

    /// <summary>Excel хранит перевод строки внутри ячейки как «\n» или «\r\n» — сравниваем без «\r».</summary>
    private static string Normalize(string s) => s.Replace("\r", string.Empty, StringComparison.Ordinal);
}
