using DocSet.Application.Acts;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Workspace;
using DocumentFormat.OpenXml.Packaging;

namespace DocSet.Integration.Tests;

/// <summary>
/// Раздел «Схемы»: библиотека исполнительных схем объекта (SupportingDocument, вид — схема) и связь «схема ↔ акт» (M:N).
/// Каждый тест работает на своей копии объекта case-001; «перезапуск» — новый экземпляр рабочей области и хранилища.
/// </summary>
[Collection(SliceCollection.Name)]
public sealed class SchemeTests(SliceFixture slice)
{
    [Fact]
    public void S1_Create_Scheme_Gets_Next_Legacy_Id_And_Belongs_To_Object()
    {
        using var o = Open("schemes-create");
        int maxBefore = o.Catalog.ExecutiveSchemes.Max(d => d.LegacyId ?? 0);
        var row = o.Library.Editor.AddRow();
        row.Number = "ИС-101";
        row.Title = "Схема тестового участка";
        row.DateText = "12.03.2025";
        row.SheetsText = "2";

        Assert.Equal(maxBefore + 1, row.LegacyId);
        Assert.Equal(SchemeColumns.DefaultType, row.TypeText);
        Assert.Equal(o.Catalog.Site.Id, row.Document.ObjectId);
        Assert.Equal(SupportingDocumentKind.ExecutiveScheme, row.Document.Kind);
        Assert.False(row.HasErrors);
        Assert.Same(row.Document, o.Catalog.SupportingDocument(row.DocumentId)); // сразу доступна редактору АОСР
        Assert.True(o.Library.HasChanges);

        Save(o);
        Assert.False(o.Library.HasChanges);
    }

    [Fact]
    public void S2_Edit_Scheme_Changes_Only_That_Scheme()
    {
        using var o = Open("schemes-edit");
        var row = o.Library.Rows[0];
        var others = o.Library.Rows.Skip(1).Select(r => (r.DocumentId, r.InAct)).ToList();
        Assert.True(row.TrySetCellText(SchemeColumnKeys.Title, "Исправленное название", out _));
        Assert.True(row.TrySetCellText(SchemeColumnKeys.Sheets, "0", out _)); // неверно — остаётся текстом с ошибкой
        Assert.True(row.HasErrors);
        Assert.True(row.TrySetCellText(SchemeColumnKeys.Sheets, "3", out _));
        Assert.False(row.HasErrors);
        Assert.False(row.TrySetCellText(SchemeColumnKeys.LinkedActs, "x", out string? rejection));
        Assert.NotNull(rejection);
        Save(o);

        using var reopened = Reopen(o);
        var saved = reopened.Catalog.SupportingDocument(row.DocumentId)!;
        Assert.Equal("Исправленное название", saved.Title);
        Assert.Equal(3, saved.SheetCount);
        foreach (var (id, text) in others)
        {
            Assert.Equal(text, AosrProjection.SupportingText(reopened.Catalog.SupportingDocument(id)!, false));
        }
    }

    [Fact]
    public void S3_Create_Save_Close_Restart_Scheme_Exists()
    {
        using var o = Open("schemes-restart");
        int countBefore = o.Library.Rows.Count;
        var row = o.Library.Editor.AddRow();
        row.Number = "ИС-7";
        row.Title = "После перезапуска";
        row.DateText = "01.02.2025";
        int? legacyId = row.LegacyId;
        Save(o);

        using var reopened = Reopen(o);
        var library = new SchemeLibrary(reopened.Catalog, () => reopened.Acts);
        Assert.Equal(countBefore + 1, library.Rows.Count);
        var saved = Assert.Single(library.Rows, r => r.DocumentId == row.DocumentId);
        Assert.Equal("ИС-7", saved.Number);
        Assert.Equal("После перезапуска", saved.Title);
        Assert.Equal(new DateOnly(2025, 2, 1), saved.Document.Date);
        Assert.Equal(legacyId, saved.LegacyId);
        Assert.False(library.HasChanges);
    }

    [Fact]
    public void S4_Delete_Scheme_Removes_It_And_Its_Links_But_Not_The_Acts()
    {
        using var o = Open("schemes-delete");
        var scheme = AddScheme(o, "ИС-DEL");
        var acts = o.Acts.Take(2).ToList();
        foreach (var act in acts)
        {
            act.SupportingDocumentIds.Add(scheme.DocumentId);
        }

        Save(o, acts);
        o.Library.RefreshLinks();
        Assert.Equal(2, o.Library.LinkCount(scheme.DocumentId));

        Assert.Equal(1, o.Library.Editor.DeleteRows([scheme]));
        Assert.Null(o.Catalog.SupportingDocument(scheme.DocumentId)); // больше не предлагается редактору АОСР
        Save(o);
        Assert.All(acts, a => Assert.DoesNotContain(scheme.DocumentId, a.SupportingDocumentIds));

        using var reopened = Reopen(o);
        Assert.Null(reopened.Catalog.SupportingDocument(scheme.DocumentId));
        Assert.All(acts, a =>
        {
            var saved = reopened.Acts.Single(x => x.Id == a.Id);
            Assert.DoesNotContain(scheme.DocumentId, saved.SupportingDocumentIds);
        });
        Assert.Equal(o.Acts.Count, reopened.Acts.Count);
    }

    [Fact]
    public void S5_Link_Scheme_To_One_Act_From_Aosr_Editor()
    {
        using var o = Open("schemes-link-one");
        var scheme = AddScheme(o, "ИС-ONE");
        var act = o.Acts[0];
        var editor = new ActEditorModel(o.Catalog);
        editor.Load(new ActRow(act, ActRowContext.For(o.Catalog)));
        int schemesBefore = editor.Schemes.Count;

        editor.SchemePicker.SearchText = "ИС-ONE";
        var pick = Assert.Single(editor.SchemePicker.Results);
        Assert.Equal(scheme.DocumentId, pick.Value);
        editor.SchemePicker.Selected = pick;
        editor.AddSchemeCommand.Execute(null);

        Assert.Equal(schemesBefore + 1, editor.Schemes.Count);
        Assert.Contains(editor.Schemes, s => s.Id == scheme.DocumentId && s.Text == scheme.InAct);
        Assert.Empty(editor.SchemePicker.Results); // уже в акте — второй раз не предлагается
        Save(o, [act]);

        using var reopened = Reopen(o);
        Assert.Contains(scheme.DocumentId, reopened.Acts.Single(a => a.Id == act.Id).SupportingDocumentIds);
        Assert.All(reopened.Acts.Where(a => a.Id != act.Id), a => Assert.DoesNotContain(scheme.DocumentId, a.SupportingDocumentIds));
        var library = new SchemeLibrary(reopened.Catalog, () => reopened.Acts);
        Assert.Equal(ActNumbering.FinalNumber(act, o.Catalog.Site.Settings.NumberMask), library.LinkedActs(scheme.DocumentId));
    }

    [Fact]
    public void S6_One_Scheme_In_Many_Acts_Is_Stored_Once()
    {
        using var o = Open("schemes-one-many");
        var scheme = AddScheme(o, "ИС-MANY");
        var acts = o.Acts.Where(a => a.SupportingDocumentIds.Count < 5).Take(3).ToList(); // с 6-й схемой п. 4 — уже ссылка на реестр
        Assert.Equal(3, acts.Count);
        foreach (var act in acts)
        {
            act.SupportingDocumentIds.Add(scheme.DocumentId);
        }

        Save(o, acts);

        using var reopened = Reopen(o);
        Assert.Single(reopened.Catalog.SupportingDocuments, d => d.Number == "ИС-MANY"); // одна схема, не копии
        Assert.All(acts, a => Assert.Contains(scheme.DocumentId, reopened.Acts.Single(x => x.Id == a.Id).SupportingDocumentIds));
        var library = new SchemeLibrary(reopened.Catalog, () => reopened.Acts);
        Assert.Equal(3, library.LinkCount(scheme.DocumentId));

        // Правка схемы видна во всех актах сразу.
        library.Rows.Single(r => r.DocumentId == scheme.DocumentId).Title = "Общее новое название";
        Assert.All(acts, a => Assert.Contains("Общее новое название",
            AosrProjection.Build(reopened.Acts.Single(x => x.Id == a.Id), reopened.Catalog).ExecutiveSchemes, StringComparison.Ordinal));
    }

    [Fact]
    public void S7_Many_Schemes_In_One_Act_Keep_Order()
    {
        using var o = Open("schemes-many-one");
        var schemes = new[] { AddScheme(o, "ИС-A"), AddScheme(o, "ИС-B"), AddScheme(o, "ИС-C") };
        var act = o.Acts[0];
        act.SupportingDocumentIds.RemoveAll(id => o.Catalog.SupportingDocument(id)?.Kind == SupportingDocumentKind.ExecutiveScheme);
        foreach (var s in schemes)
        {
            act.SupportingDocumentIds.Add(s.DocumentId);
        }

        Save(o, [act]);

        using var reopened = Reopen(o);
        var saved = reopened.Acts.Single(a => a.Id == act.Id);
        var savedSchemes = saved.SupportingDocumentIds
            .Where(id => reopened.Catalog.SupportingDocument(id)?.Kind == SupportingDocumentKind.ExecutiveScheme).ToList();
        Assert.Equal(schemes.Select(s => s.DocumentId), savedSchemes);
        Assert.Equal(string.Join("; ", schemes.Select(s => s.InAct)), AosrProjection.Build(saved, reopened.Catalog).ExecutiveSchemes);
    }

    [Fact]
    public void S8_Unlink_From_Act_Keeps_Scheme_In_Library_And_Other_Acts()
    {
        using var o = Open("schemes-unlink");
        var scheme = AddScheme(o, "ИС-UNLINK");
        var (first, second) = (o.Acts[0], o.Acts[1]);
        first.SupportingDocumentIds.Add(scheme.DocumentId);
        second.SupportingDocumentIds.Add(scheme.DocumentId);
        Save(o, [first, second]);

        var editor = new ActEditorModel(o.Catalog);
        editor.Load(new ActRow(first, ActRowContext.For(o.Catalog)));
        var item = editor.Schemes.Single(s => s.Id == scheme.DocumentId);
        editor.RemoveSupportingCommand.Execute(item);
        Assert.DoesNotContain(scheme.DocumentId, first.SupportingDocumentIds);
        Assert.NotNull(o.Catalog.SupportingDocument(scheme.DocumentId));
        editor.SchemePicker.SearchText = "ИС-UNLINK";
        Assert.Contains(editor.SchemePicker.Results, p => p.Value == scheme.DocumentId); // снова можно выбрать
        Save(o, [first]);

        using var reopened = Reopen(o);
        Assert.NotNull(reopened.Catalog.SupportingDocument(scheme.DocumentId));
        Assert.DoesNotContain(scheme.DocumentId, reopened.Acts.Single(a => a.Id == first.Id).SupportingDocumentIds);
        Assert.Contains(scheme.DocumentId, reopened.Acts.Single(a => a.Id == second.Id).SupportingDocumentIds);
    }

    [Fact]
    public void S9_Scheme_Goes_Into_Aosr_Document_Data_And_Docx()
    {
        using var o = Open("schemes-docx");
        var scheme = AddScheme(o, "ИС-DOCX");
        var act = new Act { ObjectId = o.Catalog.Site.Id, ActType = ActTypes.Aosr, WorkName = "Монтаж тестового участка", NumberBase = 900 };
        act.SupportingDocumentIds.Add(scheme.DocumentId);
        o.Acts.Add(act);
        Save(o, [act]);

        using var reopened = Reopen(o);
        var saved = reopened.Acts.Single(a => a.Id == act.Id);
        var data = AosrDocumentMapper.Map(saved, reopened.Catalog);
        Assert.Equal(scheme.InAct, data.ExecutiveSchemes);
        Assert.Contains(scheme.InAct, data.Attachments);

        var outcome = new AosrGenerationService(reopened.Repository, new AosrDocumentRenderer(), o.Location).GenerateDraft(act.Id);
        Assert.Empty(DocxValidation.Validate(outcome.FullPath).Errors);
        using var doc = WordprocessingDocument.Open(outcome.FullPath, false);
        string text = doc.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("ИС-DOCX", text, StringComparison.Ordinal);
    }

    [Fact]
    public void S10_Golden_Acts_Unchanged_After_Scheme_Library_Edits()
    {
        using var o = Open("schemes-golden");
        var goldenIds = new[] { 35, 36, 43, 45 };

        // Новая схема привязана к новому (не эталонному) акту, затем снята; ещё одна схема создана без связей.
        var linked = AddScheme(o, "ИС-G1");
        AddScheme(o, "ИС-G2");
        var act = new Act { ObjectId = o.Catalog.Site.Id, ActType = ActTypes.Aosr, WorkName = "Не эталонный акт", NumberBase = 901 };
        act.SupportingDocumentIds.Add(linked.DocumentId);
        o.Acts.Add(act);
        Save(o, [act]);
        act.SupportingDocumentIds.Remove(linked.DocumentId);
        Save(o, [act]);

        using var reopened = Reopen(o);
        Assert.NotNull(reopened.Catalog.SupportingDocument(linked.DocumentId));
        foreach (int legacyId in goldenIds)
        {
            var golden = reopened.Acts.Single(a => a.LegacyId == legacyId);
            var outcome = new AosrGenerationService(reopened.Repository, new AosrDocumentRenderer(), o.Location).Generate(golden.Id);
            string expectedPath = slice.Files.ExpectedDocx(AosrDocumentMapper.Map(golden, reopened.Catalog).ActNumber);
            var expected = DocxSnapshot.Load(expectedPath);
            var actual = DocxSnapshot.Load(outcome.FullPath);
            var diff = DocxComparer.CompareContent(expected, actual)
                .Concat(DocxComparer.CompareStructure(expected, actual))
                .Concat(DocxComparer.CompareNormalizedXml(expected, actual))
                .ToList();
            Assert.True(diff.Count == 0, $"акт {legacyId}: {diff.Count} отличий от legacy, первое: {diff.FirstOrDefault()}");
        }

        foreach (var (path, hash) in slice.ProtectedHashes)
        {
            Assert.Equal(hash, SliceFixture.Sha256(path));
        }
    }

    // ===== Помощники =====

    private sealed record OpenObject(ObjectLocation Location, IObjectRepository Repository, ObjectCatalog Catalog, List<Act> Acts) : IDisposable
    {
        public SchemeLibrary Library { get; init; } = null!;
        public void Dispose() => Repository.Dispose();
    }

    private OpenObject Open(string name)
    {
        var location = slice.SeedCopy(name);
        var repo = slice.Workspace.Open(location);
        var catalog = repo.LoadCatalog();
        var acts = repo.LoadActs().ToList();
        return new OpenObject(location, repo, catalog, acts) { Library = new SchemeLibrary(catalog, () => acts) };
    }

    /// <summary>«Перезапуск»: новая рабочая область и новое хранилище поверх того же объекта.</summary>
    private OpenObject Reopen(OpenObject original)
    {
        original.Dispose();
        var location = original.Location;
        var repo = new FileSystemObjectWorkspace(slice.Root).Open(location);
        var catalog = repo.LoadCatalog();
        var acts = repo.LoadActs().ToList();
        return new OpenObject(location, repo, catalog, acts) { Library = new SchemeLibrary(catalog, () => acts) };
    }

    private static SchemeRow AddScheme(OpenObject o, string number)
    {
        var row = o.Library.Editor.AddRow();
        row.Number = number;
        row.Title = "Схема " + number;
        row.DateText = "10.01.2025";
        return row;
    }

    /// <summary>Сохранение объекта, как в приложении: библиотека схем и акты — одной транзакцией.</summary>
    private static void Save(OpenObject o, IReadOnlyCollection<Act>? acts = null)
    {
        var (upserts, deletes) = o.Library.CollectChanges();
        _ = upserts;
        o.Repository.SaveChanges(new ObjectChanges(acts ?? [], [], o.Catalog));
        o.Library.AcceptChanges(deletes);
    }
}
