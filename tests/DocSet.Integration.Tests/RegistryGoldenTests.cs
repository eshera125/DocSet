using System.Globalization;
using DocSet.Application.Generation;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Objects;
using DocumentFormat.OpenXml.Packaging;

namespace DocSet.Integration.Tests;

/// <summary>
/// Реестры (XLSX-приложения) против legacy:
/// <list type="bullet">
/// <item>эталон строк — кэш Power Query <c>qПриложенияМатериалы</c> в книге case-001 (что legacy вставил бы в реестр) —
/// для каждого АОСР case-001, которому нужен реестр;</item>
/// <item>эталон оформления — обезличенный реестр legacy <c>legacy/samples/001_АОСР ДС4-СКУД-1_Приложение №1.xlsx</c>
/// (тот же шаблон, 6 документов): таблица, сдвиг подписей, именованные ячейки, область печати, высоты строк.</item>
/// </list>
/// Сравнение семантическое (значения, строки, структура), не бинарное.
/// </summary>
[Collection(SliceCollection.Name)]
public sealed class RegistryGoldenTests(SliceFixture slice)
{
    [Fact]
    public void G1_Material_Registry_Rows_Equal_Legacy_Power_Query_For_Every_Aosr_With_Registry()
    {
        using var repo = slice.Workspace.Open(slice.Location);
        var catalog = repo.LoadCatalog();
        var legacy = LegacyMaterialRows();
        int compared = 0;
        var mismatches = new List<string>();
        foreach (var act in repo.LoadActs())
        {
            var rows = AosrRegistries.MaterialRows(act, catalog);
            var expected = legacy.GetValueOrDefault(act.LegacyId!.Value) ?? [];
            if (rows.Count <= 5 && expected.Count <= 5)
            {
                continue;
            }

            compared++;
            var actual = rows.Select(r => $"{r.Index}|{r.Column2}|{r.Column3}|{r.Date}|{r.Sheets}").ToList();
            if (!actual.SequenceEqual(expected))
            {
                mismatches.Add($"id {act.LegacyId}: legacy {expected.Count} строк, DocSet {actual.Count}; первая разница: " +
                               $"{expected.Zip(actual).FirstOrDefault(p => p.First != p.Second)}");
            }
        }

        Assert.Equal(26, compared);
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
    }

    [Fact]
    public void G2_Kit_For_Every_Act_Needing_Registry_Has_Docx_Reference_And_Legacy_Xlsx()
    {
        var location = slice.SeedCopy("registry-kits");
        using var repo = slice.Workspace.Open(location);
        var catalog = repo.LoadCatalog();
        var legacy = LegacyMaterialRows();
        var service = new AosrGenerationService(repo, new AosrDocumentRenderer(), location, registryRenderer: new RegistryRenderer());
        var registryActs = repo.LoadActs().Where(a => AosrRegistries.Plan(a, catalog).Count > 0).ToList();
        Assert.Equal(26, registryActs.Count);

        foreach (var act in registryActs)
        {
            var outcome = service.Generate(act.Id);
            var xlsx = Assert.Single(outcome.Files, f => f.Kind == GeneratedArtifact.KindMaterialRegistry);
            string number = AosrProjection.Build(act, catalog).ActNumber;
            Assert.Equal(ActFileNames.Safe($"АОСР {number}_Приложение №1") + ".xlsx", Path.GetFileName(xlsx.FullPath));

            // п. 3 и приложения в DOCX — ссылка на реестр (текст legacy mod_03).
            string text = DocxText(outcome.FullPath);
            Assert.Contains(AosrRegistries.MaterialsTitle, text, StringComparison.Ordinal);
            var data = AosrDocumentMapper.Map(act, catalog);
            Assert.Equal(AosrRegistries.MaterialsTitle, data.Materials);
            Assert.Contains(AosrRegistries.MaterialsTitle, data.Attachments);

            // XLSX: строки = кэш legacy, подписи под таблицей.
            var probe = XlsxProbe.Load(xlsx.FullPath);
            var expected = legacy[act.LegacyId!.Value];
            Assert.Equal($"A6:E{6 + expected.Count}", probe.TableRef);
            for (int i = 0; i < expected.Count; i++)
            {
                int r = 7 + i;
                Assert.Equal(expected[i], string.Join("|", "ABCDE".Select(c => probe.Value($"{c}{r}"))));
            }

            int signature = int.Parse(probe.NamedCell("Должность_ТНЗ")[1..], CultureInfo.InvariantCulture);
            Assert.Equal(6 + expected.Count + 2, signature); // как в шаблоне: строка-отступ, затем подписи
            Assert.Equal($"Приложение к АОСР {number} от {act.ActDate:dd.MM.yyyy}г.", probe.Value(probe.NamedCell("Название_реестра")));

            var artifacts = repo.LoadGeneratedArtifacts(act.Id);
            Assert.Contains(artifacts, a => a.DocumentKind == GeneratedArtifact.KindMaterialRegistry && a.TemplateName == AosrRegistries.MaterialsTemplate);
        }

        foreach (var (path, hash) in slice.ProtectedHashes)
        {
            Assert.Equal(hash, SliceFixture.Sha256(path));
        }
    }

    [Fact]
    public void G3_Xlsx_Layout_Matches_Real_Legacy_Registry_Sample()
    {
        string samplePath = Path.Combine(slice.Files.RepositoryRoot, "legacy", "samples", "001_АОСР ДС4-СКУД-1_Приложение №1.xlsx");
        string sampleHash = SliceFixture.Sha256(samplePath);
        var sample = XlsxProbe.Load(samplePath);

        // Те же 6 документов двух материалов, что в образце legacy (названия изделий и номера документов — не персональные данные).
        var data = new RegistryDocumentData
        {
            Kind = AosrRegistryKind.Materials,
            ObjectText = "Тестовый объект капитального строительства по адресу: г. Тест, ул. Проверочная, д. 1 — длинное наименование, " +
                         "которое в бланке занимает несколько строк, как в реальных объектах культурного наследия и жилых комплексах " +
                         "с несколькими корпусами, секциями и очередями строительства, указанными в проектной документации",
            Caption = "Приложение к АОСР ДС4-СКУД-1 от 27.10.2026г.",
            Rows =
            [
                new(1, "Встроенный картосборник", "Сертификат соответствия №ЕАЭС N RU Д-CN.РА01.В.89940/24", "13.02.2024 по 11.02.2029", 1),
                new(2, "Встроенный картосборник", "Технические условия №б/н", "б/д", 11),
                new(3, "Встроенный картосборник", "Паспорт №б/н", "б/д", 16),
                new(4, "Портативный металлодетектор ZKTeco MDS100 (с напольным / настенным креплением)", "Паспорт №б/н", "б/д", 2),
                new(5, "Портативный металлодетектор ZKTeco MDS100 (с напольным / настенным креплением)", "Декларация о соответствии №ЕАЭС N RU Д-CN.РА01.В.52951/21", "13.09.2021 по 12.09.2026", 3),
                new(6, "Портативный металлодетектор ZKTeco MDS100 (с напольным / настенным креплением)", "Руководство по эксплуатации №б/н", "03.2022", 8),
            ],
            Signers = RegistryDocumentMapper.SignerCells.ToDictionary(s => s.Suffix, s => new RegistrySigner("Должность " + s.Suffix + " ООО «Тест»", "Тестов Т.Т.")),
        };
        string templatePath = Path.Combine(slice.Files.TemplatesDirectory, AosrRegistries.MaterialsTemplate);
        string templateHash = SliceFixture.Sha256(templatePath);
        string output = Path.Combine(slice.Root, "g3-registry.xlsx");
        File.WriteAllBytes(output, XlsxRegistryWriter.Write(File.ReadAllBytes(templatePath), data));
        var actual = XlsxProbe.Load(output);
        var template = XlsxProbe.Load(templatePath);

        Assert.Equal(sample.SheetName, actual.SheetName);
        Assert.Equal(sample.TableRef, actual.TableRef);                 // A6:E12
        Assert.Equal(sample.AutoFilterRef, actual.AutoFilterRef);
        Assert.Equal(sample.TableColumns, actual.TableColumns);
        Assert.Equal(sample.Merges, actual.Merges);
        Assert.Equal(sample.ColumnWidths, actual.ColumnWidths);
        Assert.Equal(sample.PageSetup, actual.PageSetup);
        Assert.Equal(0, actual.FormulaCount);
        Assert.Equal(sample.Names.Keys.Order(), actual.Names.Keys.Order());
        foreach (var (name, reference) in sample.Names)
        {
            Assert.True(reference == actual.Names[name], $"{name}: legacy {reference}, DocSet {actual.Names[name]}"); // подписи и область печати сдвинуты так же
        }

        for (int r = 6; r <= 12; r++)
        {
            foreach (char c in "ABCDE")
            {
                Assert.Equal(sample.Value($"{c}{r}"), actual.Value($"{c}{r}"));
            }

            Assert.True(sample.RowHeights.GetValueOrDefault(r) == actual.RowHeights.GetValueOrDefault(r), $"высота строки {r}: legacy {sample.RowHeights.GetValueOrDefault(r)}, DocSet {actual.RowHeights.GetValueOrDefault(r)}");
        }

        // Статичный текст бланка и оформление строк данных шаблона сохранены.
        Assert.Equal(sample.Value("A4"), actual.Value("A4"));
        Assert.Equal(sample.Value("A29"), actual.Value("A29")); // «Составил:»
        Assert.Equal("подпись", actual.Value("C15"));
        Assert.Equal(data.Caption, actual.Value("E1"));
        Assert.True(actual.RowHeights[3] > 15);
        for (int r = 7; r <= 12; r++)
        {
            Assert.Equal(template.Styles["A7"], actual.Styles[$"A{r}"]);
            Assert.Equal(template.Styles["B7"], actual.Styles[$"B{r}"]);
            Assert.Equal(template.Styles["D7"], actual.Styles[$"D{r}"]);
        }

        Assert.Equal(sampleHash, SliceFixture.Sha256(samplePath));
        Assert.Equal(templateHash, SliceFixture.Sha256(templatePath));
    }

    [Fact]
    public void G4_Supporting_Registry_Uses_Its_Own_Template_And_Numbering()
    {
        var location = slice.SeedCopy("schemes-registry");
        using var repo = slice.Workspace.Open(location);
        var catalog = repo.LoadCatalog();
        var act = repo.LoadActs().First(a => AosrRegistries.Plan(a, catalog).Count == 0);
        act.SupportingDocumentIds.Clear();
        foreach (var s in catalog.ExecutiveSchemes.Take(6))
        {
            act.SupportingDocumentIds.Add(s.Id);
        }

        repo.SaveActs([act], []);
        var outcome = new AosrGenerationService(repo, new AosrDocumentRenderer(), location, registryRenderer: new RegistryRenderer()).Generate(act.Id);

        var xlsx = Assert.Single(outcome.Files, f => f.Kind == GeneratedArtifact.KindSupportingRegistry);
        Assert.EndsWith("_Приложение №1.xlsx", xlsx.FullPath, StringComparison.Ordinal); // реестра материалов нет — № 1
        var probe = XlsxProbe.Load(xlsx.FullPath);
        Assert.Equal(["№ п/п", "Тип документа", "Наименование документа", "Дата ", "Кол. листов"], probe.TableColumns);
        Assert.Equal("A6:E12", probe.TableRef);
        Assert.StartsWith("Исполнительная схема №", probe.Value("B7"), StringComparison.Ordinal);
        Assert.Equal(AosrRegistries.SupportingTitle, AosrDocumentMapper.Map(act, catalog).ExecutiveSchemes);
        Assert.Contains(AosrRegistries.SupportingTitle, DocxText(outcome.FullPath), StringComparison.Ordinal);
    }

    /// <summary>Строки кэша legacy qПриложенияМатериалы по id акта: «Индекс|Название|Документ|Дата|Листов».</summary>
    private Dictionary<int, List<string>> LegacyMaterialRows()
    {
        using var book = XlsxWorkbookReader.Open(slice.Files.WorkbookPath);
        var result = new Dictionary<int, List<string>>();
        foreach (var row in book.Table("qПриложенияМатериалы"))
        {
            int id = (int)(row["id"].Number ?? 0);
            if (!result.TryGetValue(id, out var list))
            {
                result[id] = list = [];
            }

            string Num(string key) => row[key].Number is { } n ? ((int)n).ToString(CultureInfo.InvariantCulture) : row[key].Text;
            list.Add($"{Num("Индекс")}|{row["Название материала"].Text}|{row["Документ"].Text}|{row["Дата документа"].Text.Replace(" 0:00:00", string.Empty, StringComparison.Ordinal)}|{Num("Число листов")}");
        }

        return result;
    }

    private static string DocxText(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart!.Document!.Body!.InnerText;
    }
}
