using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace DocSet.Documents.Tests;

/// <summary>
/// Обязательные проверки Фазы 1B на выбранном акте (id 43, «КАН(секции 3)-2») и сравнение с эталоном legacy.
/// Ожидаемые значения берутся из эталонного DOCX и из книги — без персональных данных в коде тестов.
/// </summary>
[Collection(GoldenCollection.Name)]
public sealed class AosrGoldenTests(GoldenFixture golden)
{
    private const int Act = GoldenFixture.ChosenActId;

    [Fact]
    public void T1_Template_Opens_And_Has_Expected_Bookmarks()
    {
        using var stream = new FileStream(golden.Files.TemplatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var doc = WordprocessingDocument.Open(stream, false);
        var body = doc.MainDocumentPart!.Document!.Body!;
        var bookmarks = body.Descendants<W.BookmarkStart>().Select(b => b.Name!.Value!).ToList();

        Assert.Equal(41, bookmarks.Count);
        var map = AosrBookmarkMap.Build(golden.Data(Act));
        foreach (string key in map.Bookmarks.Keys)
        {
            Assert.Contains(bookmarks, b => string.Equals(b, key, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Empty(body.Descendants<W.SdtElement>());
        Assert.Empty(body.Descendants<W.SimpleField>());
    }

    [Fact]
    public void T2_Output_Is_Valid_Docx_Without_New_Schema_Errors()
    {
        string output = golden.Generate(Act);

        using (var stream = File.OpenRead(output))
        using (var doc = WordprocessingDocument.Open(stream, false))
        {
            Assert.NotNull(doc.MainDocumentPart?.Document?.Body);
            Assert.NotNull(doc.MainDocumentPart!.StyleDefinitionsPart);
            Assert.NotNull(doc.MainDocumentPart.NumberingDefinitionsPart);
            Assert.Equal(2, doc.MainDocumentPart.FooterParts.Count());
        }

        var template = DocxValidation.Validate(golden.Files.TemplatePath);
        var generated = DocxValidation.Validate(output);
        var newErrors = generated.Keys.Except(template.Keys).ToList();
        Assert.True(newErrors.Count == 0, "Новые ошибки схемы:\n" + string.Join("\n", newErrors));
    }

    [Fact]
    public void T3_Key_Fields_Match_Legacy()
    {
        var data = golden.Data(Act);
        var expected = DocxSnapshot.Load(golden.Files.ExpectedDocx(data.ActNumber));
        var actual = DocxSnapshot.Load(golden.Generate(Act));

        Assert.Empty(DocxComparer.CompareContent(expected, actual));

        // Ключевые значения действительно есть и в эталоне, и в результате (а не просто «пусто = пусто»).
        string[] keyValues =
        [
            data.ActNumber,
            data.DesignDocumentation,
            data.NormativeDocuments,
            data.CopiesCount,
            AosrBookmarkMap.MonthGenitive(data.ActDate!.Value.Month),
            data.ActDate!.Value.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
            .. data.Signatories.Values.Select(s => AosrBookmarkMap.SignatureName(s.FullName, data.ShortenSignatureNames)),
            .. data.Attachments.SelectMany(a => a.Split('\n', '\r')).Where(a => a.Length > 0),
        ];
        foreach (string value in keyValues.Where(v => v.Length > 0))
        {
            string probe = value.Split('\n')[0].TrimEnd(';');
            Assert.Contains(probe, expected.AllText, StringComparison.Ordinal);
            Assert.Contains(probe, actual.AllText, StringComparison.Ordinal);
        }

        Assert.True(data.Attachments.Count >= 2, "У выбранного акта несколько приложений");
    }

    [Fact]
    public void T4_Table_Structure_Matches_Legacy()
    {
        var data = golden.Data(Act);
        var expected = DocxSnapshot.Load(golden.Files.ExpectedDocx(data.ActNumber));
        var actual = DocxSnapshot.Load(golden.Generate(Act));

        Assert.Equal(15, expected.Tables.Count);
        var diff = DocxComparer.CompareStructure(expected, actual);
        Assert.True(diff.Count == 0, string.Join("\n", diff.Select(d => $"{d.What}: {d.Expected} ≠ {d.Actual}")));
    }

    [Fact]
    public void T5_Empty_Values_Leave_No_Template_Text()
    {
        var empty = new AosrDocumentData
        {
            ActNumber = string.Empty,
            ObjectName = string.Empty,
            ObjectAddress = string.Empty,
            Customer = new OrganizationInfo(string.Empty, string.Empty),
            GeneralContractor = new OrganizationInfo(string.Empty, string.Empty),
            Designer = new OrganizationInfo(string.Empty, string.Empty),
            WorkName = string.Empty,
        };
        string output = Path.Combine(golden.OutputDirectory, "empty.docx");
        var result = AosrDocxGenerator.Generate(golden.Files.TemplatePath, empty, output);

        Assert.Empty(result.Report.MissingBookmarks);
        Assert.Equal(new[] { "_Hlk80713493" }, result.Report.RemainingBookmarks);

        var template = DocxSnapshot.Load(golden.Files.TemplatePath);
        var actual = DocxSnapshot.Load(output);
        var words = actual.AllText.Split([' ', '\n', '\t', '\r', ':', '«', '»', '"', '.', ','], StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

        foreach (string name in template.Bookmarks.Where(b => b is not "_Hlk80713493" and not "приложения"))
        {
            Assert.False(words.Contains(name), $"Осталась заглушка «{name}»");
        }

        // «Приложения» в шаблоне — и заглушка закладки, и (возможно) подпись раздела: заглушки быть не должно.
        static int Count(DocxSnapshot s) => System.Text.RegularExpressions.Regex.Count(s.AllText, @"(?<!\w)Приложения(?!\w)");
        Assert.Equal(Count(template) - 1, Count(actual));
    }

    [Fact]
    public void T6_Repeated_Generation_Is_Semantically_Equal_And_Template_Unchanged()
    {
        var first = DocxSnapshot.Load(golden.Generate(Act, "repeat-1"));
        for (int i = 2; i <= 3; i++)
        {
            var next = DocxSnapshot.Load(golden.Generate(Act, "repeat-" + i));
            Assert.Empty(DocxComparer.CompareContent(first, next));
            Assert.Empty(DocxComparer.CompareStructure(first, next));
            Assert.Empty(DocxComparer.CompareNormalizedXml(first, next));
        }

        Assert.Equal(golden.TemplateHashBefore, GoldenFixture.Sha256(golden.Files.TemplatePath));
        using var exclusive = new FileStream(golden.Files.TemplatePath, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.CanRead);
    }

    /// <summary>Отрицательный контроль: сравнение замечает и другой акт, и одно изменённое поле, — «совпадает» не получается вхолостую.</summary>
    [Fact]
    public void Comparer_Detects_Other_Act_And_Single_Changed_Field()
    {
        var chosen = golden.Data(Act);
        var expected = DocxSnapshot.Load(golden.Files.ExpectedDocx(chosen.ActNumber));
        var otherAct = DocxSnapshot.Load(golden.Generate(45));
        Assert.NotEmpty(DocxComparer.CompareContent(expected, otherAct));
        Assert.NotEmpty(DocxComparer.CompareNormalizedXml(expected, otherAct));

        string changedPath = Path.Combine(golden.OutputDirectory, "changed-copies.docx");
        AosrDocxGenerator.Generate(golden.Files.TemplatePath, chosen with { CopiesCount = chosen.CopiesCount + "0" }, changedPath);
        var changed = DocxSnapshot.Load(changedPath);
        Assert.Single(DocxComparer.CompareContent(expected, changed), d => d.What.Contains("нет строки", StringComparison.Ordinal));
        Assert.Empty(DocxComparer.CompareStructure(expected, changed));
    }

    [Theory]
    [InlineData(35)]
    [InlineData(36)]
    [InlineData(43)]
    [InlineData(45)]
    public void Normalized_Xml_Is_Identical_To_Legacy(int actId)
    {
        var expected = DocxSnapshot.Load(golden.Files.ExpectedDocx(golden.Data(actId).ActNumber));
        var actual = DocxSnapshot.Load(golden.Generate(actId));

        var diff = DocxComparer.CompareNormalizedXml(expected, actual);
        Assert.True(diff.Count == 0, $"{diff.Count} отличий, первое: {diff.FirstOrDefault()}");
    }
}
