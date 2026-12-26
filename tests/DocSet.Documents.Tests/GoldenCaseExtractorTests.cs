using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;

namespace DocSet.Documents.Tests;

[Collection(GoldenCollection.Name)]
public sealed class GoldenCaseExtractorTests(GoldenFixture golden)
{
    [Fact]
    public void Chosen_Act_Is_Extracted_From_Workbook()
    {
        var d = golden.Data(GoldenFixture.ChosenActId);

        Assert.Equal("КАН(секции 3)-2", d.ActNumber);
        Assert.Equal(new DateOnly(2026, 7, 2), d.StartDate);
        Assert.Equal(new DateOnly(2026, 7, 20), d.EndDate);
        Assert.Equal(new DateOnly(2026, 7, 20), d.ActDate);
        Assert.Equal("5", d.CopiesCount);
        Assert.Equal(
            new[] { SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor, SignatoryRole.Other1 },
            d.Signatories.Keys.Order().ToArray());
        Assert.Equal(new[] { SignatoryRole.Other1 }, d.OmitBlocksWhenEmpty.ToArray()); // в case-001 «удалять» включено только для «Иное лицо»
        Assert.True(d.ShortenSignatureNames);
        Assert.All(d.Attachments, a => Assert.False(a.EndsWith(';')));
        Assert.Equal(3, d.DesignDocumentReferences.Split("; ").Length);
    }

    [Fact]
    public void Expected_Docx_Exists_For_All_Golden_Acts()
    {
        foreach (int id in new[] { 35, 36, 43, 45 })
        {
            Assert.True(File.Exists(golden.Files.ExpectedDocx(golden.Data(id).ActNumber)));
        }
    }

    [Theory]
    [InlineData("[12] Иванов", "12")]
    [InlineData("[7]", "7")]
    [InlineData("", "")]
    [InlineData("без номера", "")]
    public void ExtractId_Reads_Text_In_Brackets(string value, string expected)
        => Assert.Equal(expected, GoldenCaseAosrExtractor.ExtractId(value));

    [Fact]
    public void Attachments_Are_Split_On_Legacy_Separators()
        => Assert.Equal(new[] { "А", "Б", "В" }, GoldenCaseAosrExtractor.SplitAttachments("А; Б;\r\nВ"));

    [Theory]
    [InlineData("a_x000D__x000A_b", "a\r\nb")]
    [InlineData("без экранирования", "без экранирования")]
    public void Excel_Escapes_Are_Decoded(string raw, string expected)
        => Assert.Equal(expected, XlsxWorkbookReader.Unescape(raw));
}
