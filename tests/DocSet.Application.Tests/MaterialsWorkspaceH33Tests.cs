using System.Diagnostics;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using Xunit;

namespace DocSet.Application.Tests;

public sealed class MaterialsWorkspaceH33Tests
{
    [Fact]
    public void AllObjectDocuments_edits_live_documents_across_different_materials_with_undo_redo_and_snapshot_protection()
    {
        var catalog = EmptyCatalog("Тестовый объект");
        var history = new UndoRedoStack();
        var data = new ObjectData(catalog, () => [], history: history);

        // Материал 1: локальный, 2 объектных документа
        var localMat = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Кабель ВВГнг-LS 3х2,5" };
        var doc1 = new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object,
            Kind = "Сертификат соответствия",
            Number = "С-101",
            SheetCount = 2,
            Dates = new(new MaterialDate(new(2026, 3, 10), DocumentDateMeaning.Issue), null, new MaterialDate(new(2029, 3, 10), DocumentDateMeaning.Expiration)),
        };
        var doc2 = new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object,
            Kind = "Паспорт",
            Number = "П-102",
            SheetCount = 1,
        };
        localMat.Documents.Add(doc1);
        localMat.Documents.Add(doc2);
        data.ObjectMaterials.Add(localMat);

        // Материал 2: снимок из общей библиотеки + объектный документ
        var card = data.CreateCard("Труба ПНД ДУ32", "Трубный завод");
        var sharedDoc = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Декларация", Number = "ОБЩ-1", SheetCount = 3 };
        card.Documents.Add(sharedDoc);
        var linkedMat = data.AddToObject(card, "Труба ПНД 32 (по смете)");
        var doc3 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт партии", Number = "П-201", SheetCount = 4 };
        linkedMat.Documents.Add(doc3);
        data.InvalidateAllObjectDocuments();

        // Ленивая загрузка: до явного открытия сводный реестр не материализован
        Assert.False(data.IsAllObjectDocumentsLoaded);

        data.EnsureAllObjectDocumentsLoaded();
        Assert.True(data.IsAllObjectDocumentsLoaded);
        Assert.Equal(4, data.AllObjectDocuments.Rows.Count);

        // Проверка обязательных колонок (§4 ТЗ H.3.3)
        var colKeys = data.AllObjectDocuments.Columns.All.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string required in new[] { "MaterialName", "Kind", "Number", "Date", "ValidFrom", "ValidUntil", "Sheets", "FileState", "RecognitionState", "Scope", "Issues" })
        {
            Assert.Contains(required, colKeys);
        }

        // Строки ссылаются на живые доменные объекты (никаких копий!)
        var rowDoc1 = data.AllObjectDocuments.Rows.Single(r => r.Item.DocumentId == doc1.Id);
        var rowDoc3 = data.AllObjectDocuments.Rows.Single(r => r.Item.DocumentId == doc3.Id);
        var rowShared = data.AllObjectDocuments.Rows.Single(r => r.Item.Document.Scope == MaterialDocumentScope.Shared);
        Assert.Same(doc1, rowDoc1.Item.Document);
        Assert.Same(localMat, rowDoc1.Item.Material);
        Assert.Same(doc3, rowDoc3.Item.Document);
        Assert.Same(linkedMat, rowDoc3.Item.Material);

        // Массовое редактирование документов, принадлежащих РАЗНЫМ материалам, одной транзакцией
        var plan = data.AllObjectDocuments.PlanCells(
        [
            (rowDoc1, "Number", "С-101-ИЗМ"),
            (rowDoc3, "Number", "П-201-ИЗМ"),
            (rowDoc3, "ValidFrom", "01.04.2026"),
        ], "Массовая правка номеров");
        Assert.True(plan.Summary.CanApply);
        Assert.Equal(2, plan.Summary.ChangedRows);
        Assert.Equal(3, plan.Summary.ChangedCells);
        Assert.True(plan.Apply());

        // Изменения мгновенно отражены на живых объектах разных материалов
        Assert.Equal("С-101-ИЗМ", doc1.Number);
        Assert.Equal("П-201-ИЗМ", doc3.Number);
        Assert.Equal(new MaterialDateValue(2026, 4, 1), doc3.Dates.ValidFrom?.Value);

        // Undo откатывает правки обоих материалов атомарно
        Assert.True(data.AllObjectDocuments.Undo());
        Assert.Equal("С-101", doc1.Number);
        Assert.Equal("П-201", doc3.Number);
        Assert.Null(doc3.Dates.ValidFrom);

        // Redo возвращает правки обоих материалов
        Assert.True(data.AllObjectDocuments.Redo());
        Assert.Equal("С-101-ИЗМ", doc1.Number);
        Assert.Equal("П-201-ИЗМ", doc3.Number);

        // Снимок документа общей библиотеки защищён от изменения реквизитов, но допускает Attention и UsedOnObject
        var blocked = data.AllObjectDocuments.PlanCells([(rowShared, "Number", "НЕЛЬЗЯ")], "Правка снимка");
        Assert.False(blocked.Summary.CanApply);
        Assert.Equal(1, blocked.Summary.Protected);
        Assert.Equal("ОБЩ-1", rowShared.Item.Document.Number);

        var attentionPlan = data.AllObjectDocuments.PlanCells([(rowShared, "Attention", "! Требует внимания")], "Отметка снимка");
        Assert.True(attentionPlan.Summary.CanApply);
        Assert.True(attentionPlan.Apply());
        Assert.True(rowShared.Item.Document.HasAttentionMark);

        var excludePlan = data.AllObjectDocuments.PlanFlags([(rowShared, "UsedOnObject", false)], "Исключение снимка");
        Assert.True(excludePlan.Summary.CanApply);
        Assert.True(excludePlan.Apply());
        Assert.False(linkedMat.Uses(rowShared.Item.Document));

        // Undo возвращает применимость на объекте
        Assert.True(data.AllObjectDocuments.Undo());
        Assert.True(linkedMat.Uses(rowShared.Item.Document));
    }

    [Fact]
    public void AllObjectDocuments_quick_filters_match_missing_files_expired_needs_review_and_shared()
    {
        var catalog = EmptyCatalog("Фильтры документов");
        var data = new ObjectData(catalog, () => []);

        var card = data.CreateCard("Кирпич полнотелый", "Завод-1");
        card.Documents.Add(new MaterialDocument
        {
            Scope = MaterialDocumentScope.Shared,
            Kind = "Сертификат",
            Number = "С-EXP",
            Dates = new(null, null, new MaterialDate(new(2020, 1, 1), DocumentDateMeaning.Expiration)),
        });
        var om = data.AddToObject(card);
        om.Documents.Add(new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object,
            Kind = "Паспорт",
            Number = "П-REV",
            HasAttentionMark = true,
            AttentionNote = "Проверить номер партии",
            Dates = new(new MaterialDate(new(2026, 2, 1), DocumentDateMeaning.Issue), null, new MaterialDate(new(2030, 1, 1), DocumentDateMeaning.Expiration)),
        });
        data.EnsureAllObjectDocumentsLoaded(forceRebuild: true);

        var entries = data.AllObjectDocuments.Items.ToArray();
        Assert.Equal(2, entries.Length);

        // Оба без файла
        Assert.Equal(2, entries.Count(e => data.MatchesAllDocumentsQuickFilter(e, AllObjectDocumentsQuickFilter.MissingFiles)));
        // Один с истёкшим сроком (2020)
        Assert.Single(entries, e => data.MatchesAllDocumentsQuickFilter(e, AllObjectDocumentsQuickFilter.Expired));
        // Требуют сверки (в т.ч. HasAttentionMark / CompletenessWarning)
        Assert.Contains(entries, e => e.Document.Number == "П-REV" && data.MatchesAllDocumentsQuickFilter(e, AllObjectDocumentsQuickFilter.NeedsReview));
        // Из общей библиотеки — ровно один снимок
        Assert.Single(entries, e => data.MatchesAllDocumentsQuickFilter(e, AllObjectDocumentsQuickFilter.FromSharedLibrary));
    }

    [Fact]
    public void MaterialInspectorBuilder_computes_all_6_sections_for_object_material_and_library_card()
    {
        var catalog = EmptyCatalog("Объект инспектора");
        var acts = new List<Act>();
        var data = new ObjectData(catalog, () => acts);

        var card = data.CreateCard("Бетон В25", "Бетонный завод №1", "М350", "Бетоны");
        card.Documents.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Паспорт качества", Number = "Б-1" });
        var om = data.AddToObject(card, "Бетон В25 F150 W6");
        var localDoc = new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object,
            Kind = "Протокол испытаний",
            Number = "ПИ-7",
            HasAttentionMark = true,
            AttentionNote = "Приложить скан",
        };
        om.Documents.Add(localDoc);

        // Изменим общую карточку, чтобы возникло расхождение снимка
        card.Manufacturer = "Бетонный завод №1 (обновлён)";

        var act = new Act { NumberBase = 5, WorkName = "Бетонирование плиты перекрытия", Status = ActStatus.Ready };
        act.Materials.Add(new ActMaterial { ObjectMaterialId = om.Id, DocumentIds = [localDoc.Id] });
        acts.Add(act);

        var rec = new[]
        {
            new MaterialInspectorRecognitionItem(localDoc.Id, "Протокол испытаний № ПИ-7", "Распознан", "01.10.2026 12:00", "Уверенно", MaterialInspectorSeverity.Success),
        };

        var snap = MaterialInspectorBuilder.BuildForObjectMaterial(data, om, rec);
        Assert.Equal(6, snap.Sections.Count);
        Assert.Equal("Бетон В25 F150 W6", snap.HeaderTitle);
        Assert.False(snap.AreCatalogFieldsEditable); // снимок общей библиотеки защищён
        Assert.Equal(2, snap.Documents.Count);
        Assert.Single(snap.LinkedActs);
        Assert.Equal("5", snap.LinkedActs[0].ActNumber);
        Assert.True(snap.Origin.CanUpdateSnapshot);
        Assert.Equal(1, snap.Origin.SnapshotDiffCount);
        Assert.Single(snap.RecognitionItems);
        Assert.NotEmpty(snap.Issues); // нет файлов + внимание + доступно обновление снимка

        // Карточка общей библиотеки тоже строит все 6 секций
        var libSnap = MaterialInspectorBuilder.BuildForLibraryCard(data, card);
        Assert.Equal(6, libSnap.Sections.Count);
        Assert.True(libSnap.AreCatalogFieldsEditable);
        Assert.Single(libSnap.Documents);
        Assert.Single(libSnap.LinkedActs);
    }

    [Fact]
    public void AllObjectDocuments_and_ObjectMaterials_handle_10000_materials_with_30000_documents_within_budget()
    {
        const int materialCount = 10_000;
        const int docsPerMaterial = 3;
        var catalog = EmptyCatalog("Синтетический объект 10k");

        var swBuild = Stopwatch.StartNew();
        for (int i = 0; i < materialCount; i++)
        {
            var mat = new ObjectMaterial
            {
                ObjectId = catalog.Site.Id,
                LegacyId = i + 1,
                DisplayName = $"Материал синтетический № {i + 1:D5}",
                LocalBrand = $"М-{(i % 50) + 1}",
                LocalManufacturer = $"Завод {(i % 20) + 1}",
                IsReadyForAosr = i % 3 == 0,
                NeedsAttention = i % 25 == 0,
            };
            for (int d = 0; d < docsPerMaterial; d++)
            {
                mat.Documents.Add(new MaterialDocument
                {
                    Scope = MaterialDocumentScope.Object,
                    Kind = d switch { 0 => "Сертификат соответствия", 1 => "Паспорт качества", _ => "Декларация" },
                    Number = $"DOC-{i + 1:D5}-{d + 1}",
                    SheetCount = (d % 4) + 1,
                    HasAttentionMark = i % 40 == 0 && d == 0,
                });
            }
            catalog.AddObjectMaterial(mat);
        }
        swBuild.Stop();

        var swInit = Stopwatch.StartNew();
        var data = new ObjectData(catalog, () => [], history: new UndoRedoStack());
        swInit.Stop();

        // При старте 30 000 строк сводного реестра не материализуются (ленивая загрузка)
        Assert.Equal(materialCount, data.ObjectMaterials.Rows.Count);
        Assert.False(data.IsAllObjectDocumentsLoaded);
        Assert.Equal(materialCount * docsPerMaterial, data.CountAllObjectDocuments());

        // Загрузка сводного реестра 30 000 документов
        var swAllDocs = Stopwatch.StartNew();
        data.EnsureAllObjectDocumentsLoaded();
        swAllDocs.Stop();
        Assert.Equal(materialCount * docsPerMaterial, data.AllObjectDocuments.Rows.Count);

        // Массовое редактирование 100 документов из 100 разных материалов + Undo/Redo
        var swBulk = Stopwatch.StartNew();
        var targets = Enumerable.Range(0, 100)
            .Select(i => (data.AllObjectDocuments.Rows[i * docsPerMaterial], "Number", $"BULK-{i + 1:D3}"))
            .ToArray();
        var plan = data.AllObjectDocuments.PlanCells(targets, "Массовая правка 100 документов");
        Assert.True(plan.Summary.CanApply);
        Assert.True(plan.Apply());
        Assert.True(data.AllObjectDocuments.Undo());
        Assert.True(data.AllObjectDocuments.Redo());
        swBulk.Stop();

        Assert.Equal("BULK-001", catalog.ObjectMaterials[0].Documents[0].Number);
        Assert.Equal("BULK-100", catalog.ObjectMaterials[99].Documents[0].Number);

        // Бюджет времени на 10 000 материалов / 30 000 документов (с большим запасом на CI)
        Assert.True(swInit.ElapsedMilliseconds < 10_000, $"ObjectData init took {swInit.ElapsedMilliseconds} ms");
        Assert.True(swAllDocs.ElapsedMilliseconds < 15_000, $"AllObjectDocuments load (30k) took {swAllDocs.ElapsedMilliseconds} ms");
        Assert.True(swBulk.ElapsedMilliseconds < 5_000, $"Bulk edit 100 docs + undo/redo took {swBulk.ElapsedMilliseconds} ms");
    }

    private static ObjectCatalog EmptyCatalog(string name) =>
        new(new ObjectSite { Name = name }, [], [], [], [], [], [], [], []);
}
