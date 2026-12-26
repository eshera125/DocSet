using DocSet.Application.Generation;
using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocSet.Documents.Templates;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace DocSet.Integration.Tests;

/// <summary>Интеграция генератора: проверка шаблона, GeneratedArtifact, метаданные DOCX, повторная генерация, отказ при реестре.</summary>
[Collection(SliceCollection.Name)]
public sealed class GenerationTests(SliceFixture slice)
{
    [Fact]
    public void T9_Original_Template_Is_Valid_And_Verified()
    {
        var check = AosrTemplateValidator.Validate(slice.Location.TemplatePath("АОСР"));
        Assert.True(check.IsValid, string.Join("\n", check.Errors));
        Assert.Empty(check.Warnings);
        Assert.True(AosrTemplateValidator.VerifiedVersions.ContainsKey(check.TemplateVersion));
        Assert.Equal(SliceFixture.Sha256(slice.Files.TemplatePath), check.TemplateVersion);
    }

    [Fact]
    public void T9_Broken_Templates_Are_Rejected_With_Clear_Messages()
    {
        string dir = Path.Combine(slice.Root, "broken-templates");
        Directory.CreateDirectory(dir);

        var missing = AosrTemplateValidator.Validate(Path.Combine(dir, "нет.docx"));
        Assert.Contains(missing.Errors, e => e.Contains("не найден", StringComparison.Ordinal));

        string notDocx = Path.Combine(dir, "текст.docx");
        File.WriteAllText(notDocx, "это не документ Word");
        Assert.Contains(AosrTemplateValidator.Validate(notDocx).Errors, e => e.Contains("не открывается", StringComparison.Ordinal));

        // Копия оригинального шаблона без закладки «экз» (оригинал в legacy не трогаем).
        string noBookmark = Path.Combine(dir, "без-закладки.docx");
        File.Copy(slice.Files.TemplatePath, noBookmark);
        using (var doc = WordprocessingDocument.Open(noBookmark, true))
        {
            var body = doc.MainDocumentPart!.Document!.Body!;
            var start = body.Descendants<W.BookmarkStart>().Single(b => b.Name!.Value == "экз");
            body.Descendants<W.BookmarkEnd>().Single(e => e.Id!.Value == start.Id!.Value).Remove();
            start.Remove();
        }

        var check = AosrTemplateValidator.Validate(noBookmark);
        Assert.False(check.IsValid);
        Assert.Contains("Нет закладки «экз»", check.Errors);
        Assert.Contains(check.Warnings, w => w.Contains("не сверялась", StringComparison.Ordinal));

        // Сценарий генерации не создаёт документ из такого шаблона.
        var location = slice.SeedCopy("broken-template-object");
        File.Copy(noBookmark, location.TemplatePath("АОСР"), overwrite: true);
        using var repo = slice.Workspace.Open(location);
        var act = repo.LoadActs().Single(a => a.LegacyId == 43);
        var service = new AosrGenerationService(repo, new AosrDocumentRenderer(), location);
        var ex = Assert.Throws<PreflightException>(() => service.Generate(act.Id));
        Assert.Contains("экз", ex.Message, StringComparison.Ordinal);
        Assert.Contains(ex.Preflight.Errors, e => e.Message.StartsWith("шаблон АОСР", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(location.GeneratedActsFolder));
        Assert.Empty(repo.LoadGeneratedArtifacts(act.Id));
    }

    [Fact]
    public void T11_Generated_Artifact_Records_Path_Template_And_Hashes()
    {
        var location = slice.SeedCopy("artifact-object");
        using var repo = slice.Workspace.Open(location);
        var act = repo.LoadActs().Single(a => a.LegacyId == 43);
        var renderer = new AosrDocumentRenderer();
        var at = new DateTimeOffset(2026, 11, 4, 12, 30, 0, TimeSpan.FromHours(3));
        var outcome = new AosrGenerationService(repo, renderer, location, clock: () => at).Generate(act.Id);

        var saved = Assert.Single(repo.LoadGeneratedArtifacts(act.Id));
        Assert.Equal(outcome.Artifact, saved);
        Assert.Equal(Path.Combine("generated", "acts", "АОСР КАН(секции 3)-2", "АОСР КАН(секции 3)-2_Монтаж сифонов для сбора конде.docx"), saved.OutputPath);
        Assert.Equal(GeneratedArtifact.StatusOk, saved.Status);
        Assert.True(File.Exists(Path.Combine(location.Folder, saved.OutputPath)));
        Assert.Equal(SliceFixture.Sha256(slice.Files.TemplatePath), saved.TemplateVersion);
        Assert.Equal("АОСР.docx", saved.TemplateName);
        Assert.Equal(renderer.ComputeInputHash(act, repo.LoadCatalog(), saved.TemplateVersion), saved.InputHash);
        Assert.Equal(SliceFixture.Sha256(outcome.FullPath), saved.OutputHash);
        Assert.Equal(at, saved.GeneratedAt);

        // Метаданные DOCX: автор и последний изменивший — DocSet, даты — момент генерации.
        using var doc = WordprocessingDocument.Open(outcome.FullPath, false);
        Assert.Equal("DocSet", doc.PackageProperties.Creator);
        Assert.Equal("DocSet", doc.PackageProperties.LastModifiedBy);
        Assert.Equal(at.UtcDateTime, doc.PackageProperties.Created!.Value.ToUniversalTime());
        Assert.Equal(at.UtcDateTime, doc.PackageProperties.Modified!.Value.ToUniversalTime());
    }

    [Fact]
    public void T12_Repeated_Generation_Is_Stable_And_Template_Unchanged()
    {
        var location = slice.SeedCopy("repeat-object");
        using var repo = slice.Workspace.Open(location);
        var act = repo.LoadActs().Single(a => a.LegacyId == 43);
        var service = new AosrGenerationService(repo, new AosrDocumentRenderer(), location);
        string templateBefore = SliceFixture.Sha256(location.TemplatePath("АОСР"));

        var outcomes = Enumerable.Range(0, 5).Select(_ => service.Generate(act.Id)).ToList();
        var first = DocxSnapshot.Load(outcomes[0].FullPath);
        foreach (var o in outcomes.Skip(1))
        {
            var next = DocxSnapshot.Load(o.FullPath);
            Assert.Empty(DocxComparer.CompareContent(first, next));
            Assert.Empty(DocxComparer.CompareStructure(first, next));
            Assert.Empty(DocxComparer.CompareNormalizedXml(first, next));
        }

        Assert.Single(outcomes.Select(o => o.Artifact.InputHash).Distinct());
        Assert.Equal(5, repo.LoadGeneratedArtifacts(act.Id).Count);
        Assert.Equal(templateBefore, SliceFixture.Sha256(location.TemplatePath("АОСР")));
        Assert.Equal(slice.ProtectedHashes[slice.Files.TemplatePath], SliceFixture.Sha256(slice.Files.TemplatePath));
        using var exclusive = new FileStream(location.TemplatePath("АОСР"), FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [Fact]
    public void File_Names_Follow_Legacy_And_Are_Safe()
    {
        Assert.Equal("АОСР КАН(секции 3)-2_Монтаж сифонов для сбора конде.docx",
            ActFileNames.Docx("АОСР", "КАН(секции 3)-2", "Монтаж сифонов для сбора конденсата системы канализации"));
        Assert.Equal("АОСР 1_в_о 1-2.docx", ActFileNames.Docx("АОСР", "1", "в/о 1-2"));
    }
}
