using DocSet.Application.Generation;
using DocSet.Application.Acts;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Infrastructure.Workspace;
using DocSet.Domain.People;
using DocSet.Domain.Objects;
using DocumentFormat.OpenXml.Packaging;

namespace DocSet.Integration.Tests;

/// <summary>
/// Приёмочный сценарий уточнения Фазы 1D: общая библиотека материалов → материалы двух объектов с разными названиями →
/// разные документы в АОСР → генерация (п. 3 и реестр с объектным названием) → «перезапуск» → все связи на месте.
/// Плюс РД в п. 2 / п. 6, 5 и 6 схем, комплект файлов. Данные и файлы вымышленные, рабочая область временная.
/// </summary>
public sealed class LibraryScenarioTests : IDisposable
{
    private const string Canonical = "Труба гофрированная ДУ20 DKC";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-1d-" + Guid.NewGuid().ToString("N"));
    private readonly GoldenCaseFiles _files = GoldenCaseFiles.Locate();

    [Fact]
    public void Material_exports_use_current_context_names_and_keep_versions_and_existing_files()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Экспорт", "", _files.TemplatesDirectory);
        string libraryOutput = Path.Combine(_root, "Выгрузка библиотеки");
        string objectOutput = Path.Combine(_root, "Выгрузка объекта");
        Guid cardId, otherId, materialId, localId, originalVersion;
        string original = SourceFile("scan.pdf", "version-one");
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var card = data.CreateCard("Насос: А");
            var other = data.CreateCard("Насос? А", "Другой производитель");
            (cardId, otherId) = (card.Id, other.Id);
            data.SelectCard(card);
            var passport = AddDocument(data, "Паспорт", "", original);
            var duplicateName = AddDocument(data, "Паспорт", "", SourceFile("second.pdf", "second"));
            var snapshot = data.AddToObject(card);
            materialId = snapshot.Id;
            data.SelectObjectMaterial(snapshot);
            data.ObjectMaterials.RowOf(snapshot)!["DisplayName"] = "Насос для объекта";
            Assert.True(data.SetUsedOnObject(snapshot, snapshot.CardSnapshot!.Documents.Single(d => d.Id == duplicateName.Id), false));
            originalVersion = data.CaptureRecognitionOriginal(passport)!.Version!.Value;
            data.CardDocuments.RowOf(passport)!["Number"] = "АБ/12";
            data.CardDocuments.RowOf(passport)!["Kind"] = "Сертификат соответствия";
            Assert.Equal("Насос А — Сертификат соответствия — АБ 12.pdf", data.FileName(passport));
            data.AttachFile(passport, SourceFile("version-two.pdf", "version-two"));
            _ = AddDocument(data, "Паспорт", "", SourceFile("third.pdf", "third"));
            data.SelectCard(other);
            _ = AddDocument(data, ObjectData.PendingDocumentKind, "", original);
            var local = Assert.Single(data.AddObjectMaterialsFromText("CON"));
            localId = local.Id;
            data.SelectObjectMaterial(local);
            _ = data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, SourceFile("local.pdf", "local"));
            data.CardDocuments.RowOf(other.Documents[0])!["Number"] = "";
            Save(session, data, []);
        }

        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var card = data.Catalog.Material(cardId)!;
            var passport = card.Documents.Single(d => d.Kind == "Сертификат соответствия");
            var libraryPlan = data.PlanMaterialExport(true, [cardId, otherId, cardId]);
            var objectPlan = data.PlanMaterialExport(false, [materialId, localId]);
            var files = (IVersionedDocumentFiles)session.Files!;
            var libraryBefore = files.Inventory(data.LibraryFolder!);
            var objectBefore = files.Inventory(data.ObjectFolder!);
            Assert.Equal("scan.pdf", libraryBefore.Versions.Single(v => v.Id == originalVersion).OriginalName);

            var first = data.ExportMaterials(libraryPlan, libraryOutput);
            Assert.Equal((2, 4), (first.Folders, first.Files));
            Assert.Empty(first.Issues);
            Assert.Equal("version-two", File.ReadAllText(Path.Combine(libraryOutput, "Насос А",
                "Насос А — Сертификат соответствия — АБ 12.pdf")));
            Assert.True(File.Exists(Path.Combine(libraryOutput, "Насос А", "Насос А — Паспорт (2).pdf")));
            Assert.True(File.Exists(Path.Combine(libraryOutput, "Насос А (2)", "Насос А — Документ.pdf")));
            var repeat = data.ExportMaterials(libraryPlan, libraryOutput);
            Assert.Equal((2, 4), (repeat.Folders, repeat.Files));
            Assert.Equal(4, Directory.GetDirectories(libraryOutput).Length);
            Assert.Equal("version-two", File.ReadAllText(Path.Combine(libraryOutput, "Насос А",
                "Насос А — Сертификат соответствия — АБ 12.pdf")));
            string longOutput = Path.Combine(_root, new string('x', 140 - _root.Length - 1));
            var longPlan = new[] { libraryPlan[0] with
            {
                Name = new string('М', 200),
                Documents = libraryPlan[0].Documents.Select(d => d with { Name = new string('Д', 155) + ".pdf" }).ToArray()
            } };
            var longExport = data.ExportMaterials(longPlan, longOutput);
            Assert.Equal((1, 3), (longExport.Folders, longExport.Files));
            Assert.All(Directory.EnumerateFiles(longOutput, "*.pdf", SearchOption.AllDirectories),
                path => Assert.True(path.Length <= 240, path));

            data.SelectCard(card);
            Assert.Equal("Насос А — Сертификат соответствия — АБ 12.pdf",
                data.CardDocuments.RowOf(passport)!["File"]);
            data.LibraryMaterials.RowOf(card)!["Name"] = "Насос Б";
            Assert.Equal("Насос Б — Сертификат соответствия — АБ 12.pdf", data.CardDocuments.RowOf(passport)!["File"]);
            var one = data.Export(passport, Path.Combine(_root, "Один документ"));
            Assert.Equal("Насос Б — Сертификат соответствия — АБ 12.pdf", Path.GetFileName(one));
            Assert.Throws<InvalidOperationException>(() => data.ExportMaterials(objectPlan, location.Folder));

            var exported = data.ExportMaterials(objectPlan, objectOutput);
            Assert.Equal((2, 2), (exported.Folders, exported.Files));
            Assert.Empty(exported.Issues);
            Assert.Equal(libraryBefore.Versions, files.Inventory(data.LibraryFolder!).Versions);
            Assert.Equal(libraryBefore.Links, files.Inventory(data.LibraryFolder!).Links);
            Assert.Equal(objectBefore.Versions, files.Inventory(data.ObjectFolder!).Versions);
            Assert.Equal(objectBefore.Links, files.Inventory(data.ObjectFolder!).Links);

            string source = data.FullPath(data.Catalog.ObjectMaterial(localId)!.Documents[0])!;
            File.WriteAllText(source, "changed");
            var partial = data.ExportMaterials(objectPlan, objectOutput);
            Assert.Equal((2, 1), (partial.Folders, partial.Files));
            Assert.Contains("SHA-256", Assert.Single(partial.Issues).Reason);
        }

        Assert.Equal("version-one", File.ReadAllText(Path.Combine(objectOutput, "Насос для объекта",
            "Насос для объекта — Паспорт.pdf")));
        Assert.Equal("local", File.ReadAllText(Path.Combine(objectOutput, "_CON", "CON — Паспорт.pdf")));
        Assert.Single(Directory.GetFiles(Path.Combine(objectOutput, "Насос для объекта")));
    }

    [Fact]
    public void Structured_material_dates_survive_reopening_and_keep_their_meanings_in_docx_and_xlsx()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "", _files.TemplatesDirectory);
        Guid actId;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var material = Assert.Single(data.AddObjectMaterialsFromText("Учебный материал"));
            data.SelectObjectMaterial(material);
            var certificate = new MaterialDocument
            {
                Kind = "Сертификат соответствия", Number = "С-001", Scope = MaterialDocumentScope.Object, SheetCount = 1,
                Dates = new(ValidFrom: new(new(2023, 8, 9), DocumentDateMeaning.ValidFrom),
                    ValidUntil: new(new(2026, 8, 8), DocumentDateMeaning.Expiration))
            };
            var passport = new MaterialDocument
            {
                Kind = "Паспорт", Number = "ТЕСТ.123456.010 ПС", Scope = MaterialDocumentScope.Object, SheetCount = 12,
                Dates = new(new(new(2026, 5, 27), DocumentDateMeaning.Acceptance))
            };
            data.ObjectDocuments.Add(certificate);
            data.ObjectDocuments.Add(passport);
            data.AttachFile(certificate, SourceFile("cert-001.pdf", "cert"));
            data.AttachFile(passport, SourceFile("pass-010.pdf", "pass"));
            var act = NewAct(session, "Монтаж");
            act.AddMaterial(material.Id, [certificate.Id, passport.Id]);
            actId = act.Id;
            Save(session, data, [act]);
        }
        using (var reopened = Open(workspace, location))
        {
            var act = Assert.Single(reopened.InitialActs);
            var material = Assert.Single(reopened.Catalog.ObjectMaterials);
            var certificate = material.Documents.Single(document => document.Kind == "Сертификат соответствия");
            Assert.Null(certificate.Dates.DocumentDate);
            Assert.Null(certificate.CompletenessWarning);
            Assert.Equal(MaterialDateSlot.From, certificate.Dates.PrimarySlot);
            const string period = "с 09.08.2023 по 08.08.2026";
            const string acceptance = "дата приёмки 27.05.2026";
            var docx = DocxText(reopened.Generation.Generate(actId).FullPath);
            Assert.Contains("№ С-001 " + period, docx);
            Assert.Contains("№ ТЕСТ.123456.010 ПС " + acceptance, docx);
            Assert.DoesNotContain("от 09.08.2023", docx);

            reopened.Catalog.Site.Settings = reopened.Catalog.Site.Settings with { RegistryThreshold = 1 };
            act = reopened.Repository.LoadAct(actId)!;
            reopened.Save(LibraryChanges.Upsert(LibrarySnapshot.Empty), new([act], [], reopened.Catalog));
            reopened.Generation.UpdateActVersions(actId);
            var kit = reopened.Generation.Generate(actId);
            var xlsx = XlsxProbe.Load(Assert.Single(kit.Files, file => file.Kind == GeneratedArtifact.KindMaterialRegistry).FullPath);
            Assert.Equal(period, xlsx.Value("D7"));
            Assert.Equal(acceptance, xlsx.Value("D8"));
            Assert.Equal("12", xlsx.Value("E8"));
        }
    }

    [Fact]
    public void Batch_Allows_Preparing_Materials_And_Schemes_For_Acts_In_Their_Own_Order()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "", _files.TemplatesDirectory);
        Guid firstId, secondId;
        Guid[] expectedMaterials, firstSchemes, secondSchemes;
        using (var session = Open(workspace, location))
        {
            var grid = new ActGridEditor();
            var first = new ActRow(NewAct(session, "Первая работа"), ActRowContext.For(session.Catalog));
            var second = new ActRow(NewAct(session, "Вторая работа"), ActRowContext.For(session.Catalog));
            second.Act.NumberBase = 2;
            grid.Load([first, second]);
            var data = new ObjectData(session.Catalog, () => grid.Rows.Select(row => row.Act), session.Files, location.Folder, session.Library.Folder);
            var materials = data.AddObjectMaterialsFromText("Первый материал\nВторой материал");
            data.SelectObjectMaterial(materials[1]);
            data.AddMaterialDocument(MaterialDocumentScope.Object, "Паспорт", null, SourceFile("passport.pdf", "synthetic"));
            var editor = new ActEditorModel(data.Catalog) { History = grid.History };
            editor.Load(first);
            expectedMaterials = [materials[1].Id, materials[0].Id];
            Assert.Equal(2, editor.AddMaterials([.. expectedMaterials, materials[1].Id]));
            Assert.Single(first.Act.Materials[0].DocumentIds);
            Assert.Empty(first.Act.Materials[1].DocumentIds);
            Assert.True(grid.Undo());
            Assert.Empty(first.Act.Materials);
            Assert.True(grid.Redo());
            editor.Load(second);
            Assert.Equal(1, editor.AddMaterials([materials[1].Id], includeDocuments: false));
            Assert.Empty(second.Act.Materials[0].DocumentIds);

            var left = data.Schemes.Editor.AddRow().Document;
            var right = data.Schemes.Editor.AddRow().Document;
            left.Title = "Первая схема"; right.Title = "Вторая схема";
            data.AttachFile(left, SourceFile("left-scheme.pdf", "left"));
            data.AttachFile(right, SourceFile("right-scheme.pdf", "right"));
            first.Act.SupportingDocumentIds.Add(left.Id);
            second.Act.SupportingDocumentIds.Add(right.Id);
            Assert.Equal(2, grid.AddSupportingDocuments([first, second], [left.Id, right.Id]));
            Assert.True(grid.Undo());
            Assert.Equal(left.Id, Assert.Single(first.Act.SupportingDocumentIds));
            Assert.Equal(right.Id, Assert.Single(second.Act.SupportingDocumentIds));
            Assert.True(grid.Redo());
            firstSchemes = [left.Id, right.Id]; secondSchemes = [right.Id, left.Id];
            Assert.Equal(2, grid.ApplyParameters([first, second], "3", null, "Окраска"));
            Assert.True(grid.Undo());
            Assert.Equal("", second.Act.NextWorks);
            Assert.True(grid.Redo());
            firstId = first.Act.Id; secondId = second.Act.Id;
            Save(session, data, [first.Act, second.Act]);
            Assert.True(File.Exists(session.Generation.GenerateDraft(firstId).FullPath));
        }
        using var reopened = Open(workspace, location);
        var savedFirst = Assert.Single(reopened.InitialActs, act => act.Id == firstId);
        var savedSecond = Assert.Single(reopened.InitialActs, act => act.Id == secondId);
        Assert.Equal(firstSchemes, savedFirst.SupportingDocumentIds);
        Assert.Equal(secondSchemes, savedSecond.SupportingDocumentIds);
        Assert.Equal(expectedMaterials, savedFirst.Materials.Select(m => m.ObjectMaterialId));
        Assert.Equal("3", savedSecond.Copies);
        Assert.Equal("Окраска", savedSecond.NextWorks);
    }

    [Fact]
    public void Bulk_Object_Materials_Can_Be_Prepared_And_Used_In_An_Act()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        string source = SourceFile("certificate.pdf", "фиктивный сертификат");
        Guid actId;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var materials = data.AddObjectMaterialsFromText(string.Join("\r\n", Enumerable.Range(1, 25).Select(i => $"Материал {i}")));
            Assert.Equal(25, materials.Count);
            var first = materials[0];
            data.SelectObjectMaterial(first);
            var document = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Сертификат", Number = "1", SheetCount = 3 };
            data.ObjectDocuments.Add(document);
            data.AttachFile(document, source);
            data.ObjectMaterials.RowOf(first)!["Ready"] = "да";
            Assert.Equal("Готов", data.MaterialStatus(first));
            var act = NewAct(session, "Монтаж");
            act.AddMaterial(first.Id, [document.Id]);
            actId = act.Id;
            Save(session, data, [act]);
            Assert.True(File.Exists(session.Generation.Generate(act.Id).FullPath));
        }
        using var reopened = Open(workspace, location);
        Assert.Equal(Enumerable.Range(1, 25).Select(i => $"Материал {i}"), reopened.Catalog.ObjectMaterials.Select(m => m.DisplayName));
        Assert.True(reopened.Catalog.ObjectMaterials[0].IsReadyForAosr);
        Assert.Equal(3, Assert.Single(reopened.Catalog.ObjectMaterials[0].Documents).SheetCount);
        Assert.NotNull(reopened.Repository.LoadAct(actId));
        Assert.Empty(reopened.Library.Load().Materials);
    }

    [Fact]
    public void Object_Only_Material_Generates_Act_And_Registry()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        using var session = Open(workspace, location);
        var data = Data(session);
        var material = Assert.Single(data.AddObjectMaterialsFromText("Локальный материал"));
        data.SelectObjectMaterial(material);
        for (int i = 1; i <= 6; i++)
        {
            var doc = new DocSet.Domain.Library.MaterialDocument { Scope = DocSet.Domain.Library.MaterialDocumentScope.Object, Kind = "Паспорт", Number = i.ToString(), SheetCount = i };
            data.ObjectDocuments.Add(doc);
            data.AttachFile(doc, SourceFile($"obj-doc-{i}.pdf", $"doc {i}"));
        }
        var act = NewAct(session, "Монтаж");
        act.AddMaterial(material.Id, material.Documents.Select(d => d.Id));
        Save(session, data, [act]);
        var result = session.Generation.Generate(act.Id);
        Assert.Equal(AosrRegistries.MaterialsTitle, result.Preflight.Texts.Materials);
        var registry = XlsxProbe.Load(Assert.Single(result.Files, f => f.Kind == GeneratedArtifact.KindMaterialRegistry).FullPath);
        Assert.All(Enumerable.Range(7, 6), row => Assert.Equal("Локальный материал", registry.Value($"B{row}")));
        Assert.Empty(session.Library.Load().Materials);
    }

    [Fact]
    public void Object_Only_Person_And_Organization_Do_Not_Enter_Shared_Library_On_Reopen()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        Guid personId, organizationId;
        using (var s = Open(workspace, location))
        {
            var org = new Organization { Name = "Локальная организация", IsObjectOnly = true };
            var person = new Person { FullName = "Локальный специалист", IsObjectOnly = true };
            s.Catalog.AddOrganization(org); s.Catalog.AddPerson(person);
            s.Catalog.AddAssignment(new PersonAssignment { ObjectId = s.Catalog.Site.Id, OrganizationId = org.Id, PersonId = person.Id });
            (personId, organizationId) = (person.Id, org.Id);
            Save(s, Data(s), []);
        }
        using (var s = Open(workspace, location))
        {
            Assert.True(s.Catalog.Person(personId)!.IsObjectOnly);
            Assert.True(s.Catalog.Organization(organizationId)!.IsObjectOnly);
            var data = Data(s);
            data.Persons.RowOf(s.Catalog.Person(personId)!)!["FullName"] = "Изменённый локальный специалист";
            data.Organizations.RowOf(s.Catalog.Organization(organizationId)!)!["Name"] = "Изменённая локальная организация";
            Assert.DoesNotContain(data.CollectLibraryChanges().Persons, p => p.Id == personId);
            Assert.DoesNotContain(data.CollectLibraryChanges().Organizations, o => o.Id == organizationId);
            Save(s, data, []);
        }
        using var library = workspace.OpenLibrary();
        Assert.DoesNotContain(library.Load().Persons, p => p.Id == personId);
        Assert.DoesNotContain(library.Load().Organizations, o => o.Id == organizationId);
        using (var s = Open(workspace, location))
        {
            foreach (var assignment in s.Catalog.Assignments.Where(a => a.PersonId == personId).ToList()) s.Catalog.RemoveAssignment(assignment.Id);
            s.Catalog.RemovePerson(personId);
            s.Catalog.RemoveOrganization(organizationId);
            Save(s, Data(s), []);
        }
        using var again = Open(workspace, location);
        Assert.Null(again.Catalog.Person(personId));
        Assert.Null(again.Catalog.Organization(organizationId));
    }

    [Fact]
    public void Failed_Publication_Does_Not_Create_A_Shared_Card()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        using var s = Open(workspace, location);
        var data = Data(s);
        var material = Assert.Single(data.AddObjectMaterialsFromText("Материал"));
        data.SelectObjectMaterial(material);
        var document = new MaterialDocument { Scope = MaterialDocumentScope.Object, FilePath = "missing.pdf" };
        data.ObjectDocuments.Add(document);
        Assert.Throws<FileNotFoundException>(() => data.PublishObjectMaterial(material, null, [document.Id]));
        Assert.Equal(Guid.Empty, material.MaterialId);
        Assert.DoesNotContain(data.Catalog.Materials, m => m.Name == "Материал");
    }

    [Fact]
    public void Published_Material_Retains_Object_Documents_And_Act_Selections()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        var source = SourceFile("документ.pdf", "данные");
        Guid objectId, documentId, cardId, actId;
        using (var s = Open(workspace, location))
        {
            var data = Data(s);
            var material = Assert.Single(data.AddObjectMaterialsFromText("Локальное название"));
            data.SelectObjectMaterial(material);
            var document = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт" };
            data.ObjectDocuments.Add(document);
            data.AttachFile(document, source);
            var act = NewAct(s, "Монтаж");
            act.AddMaterial(material.Id, [document.Id]);
            var card = data.CreateCard("Общая карточка");
            data.PublishObjectMaterial(material, card, [document.Id]);
            (objectId, documentId, cardId, actId) = (material.Id, document.Id, card.Id, act.Id);
            Assert.Single(card.Documents);
            Assert.Equal(document.FileHash, card.Documents[0].FileHash);
            Assert.Single(data.Catalog.DocumentsOf(material));
            Save(s, data, [act]);
        }
        using (var s = Open(workspace, location))
        {
            var material = Assert.Single(s.Catalog.ObjectMaterials);
            Assert.Equal((objectId, cardId, "Локальное название"), (material.Id, material.MaterialId, material.DisplayName));
            Assert.Equal(documentId, Assert.Single(material.Documents).Id);
            Assert.Contains(documentId, Assert.Single(Assert.Single(s.InitialActs, a => a.Id == actId).Materials).DocumentIds);
            Assert.Single(s.Catalog.DocumentsOf(material));
        }
        using var library = workspace.OpenLibrary();
        var saved = Assert.Single(library.Load().Materials, m => m.Id == cardId);
        Assert.NotNull(Assert.Single(saved.Documents).FileHash);
    }

    [Fact]
    public void Publication_Can_Be_Undone_After_Save_And_Repeated_Without_Duplicates()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Публикация", "", null);
        var source = SourceFile("паспорт.pdf", "синтетический файл");
        Guid materialId, cardId, documentId;
        using (var session = Open(workspace, location))
        {
            var acts = new List<Act>();
            var data = new ObjectData(session.Catalog, () => acts, session.Files, location.Folder, session.Library.Folder);
            var material = Assert.Single(data.AddObjectMaterialsFromText("Тестовая труба"));
            data.SelectObjectMaterial(material);
            var document = data.AddMaterialDocument(MaterialDocumentScope.Object, "Особый паспорт", new() { Number = "13", Issuer = "Завод" }, source);
            var act = NewAct(session, "Монтаж");
            act.AddMaterial(material.Id, [document.Id]);
            acts.Add(act);
            var card = data.PublishObjectMaterial(material, null, [document.Id]);
            Assert.Throws<InvalidOperationException>(() => data.CreateCard(" тестовая  ТРУБА "));
            Assert.Same(card, data.PublishObjectMaterial(material, card, [document.Id]));
            var published = Assert.Single(card.Documents);
            Assert.Equal("Завод", published.Issuer);
            var versions = (IVersionedDocumentFiles)session.Files;
            Guid version = data.CaptureRecognitionOriginal(published)!.Version!.Value;
            Assert.Empty(versions.Inventory(session.Library.Folder).Links);
            Assert.Contains(document.Kind, data.DocumentKinds);
            Assert.Contains(data.DocumentRequisites, d => d.Kind == document.Kind && d.Number == "13");
            Save(session, data, acts);
            Assert.Equal(version, Assert.Single(versions.Inventory(session.Library.Folder).Links).VersionId);
            Assert.True(data.ObjectMaterials.Undo());
            Assert.Equal(Guid.Empty, material.MaterialId);
            Assert.Empty(data.Catalog.Materials);
            Assert.Equal(version, Assert.Single(versions.Inventory(session.Library.Folder).Links).VersionId);
            Assert.Contains(document.Id, Assert.Single(act.Materials).DocumentIds);
            Save(session, data, acts);
            Assert.Empty(versions.Inventory(session.Library.Folder).Links);
            Assert.True(data.ObjectMaterials.Redo());
            Assert.Equal(version, data.CaptureRecognitionOriginal(published)!.Version!.Value);
            Assert.Equal(published.Id, Assert.Single(card.Documents).Id);
            Save(session, data, acts);
            Assert.Equal(version, Assert.Single(versions.Inventory(session.Library.Folder).Links).VersionId);
            (materialId, cardId, documentId) = (material.Id, card.Id, document.Id);
        }
        using var reopened = Open(workspace, location);
        Assert.Equal(cardId, reopened.Catalog.ObjectMaterial(materialId)!.MaterialId);
        Assert.Equal(documentId, Assert.Single(Assert.Single(reopened.InitialActs).Materials).DocumentIds.Single());
        Assert.Single(Assert.Single(reopened.Library.Load().Materials).Documents);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void Refresh_Snapshot_Preserves_Released_Input_Other_Objects_And_Undoable_Working_Selections()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Первый", "", _files.TemplatesDirectory);
        var other = ObjectSetup.Create(workspace, "Второй", "", _files.TemplatesDirectory);
        var original = SourceFile("original.pdf", "исходный паспорт");
        var replacement = SourceFile("replacement.pdf", "новый паспорт");
        Guid materialId, actId, retainedId, removedId;
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var card = data.CreateCard("Тестовый материал");
            data.SelectCard(card);
            var retained = AddDocument(data, "Паспорт", "1", original);
            var removed = AddDocument(data, "Сертификат", "2", original);
            var material = data.AddToObject(card);
            var act = NewAct(session, "Монтаж");
            act.AddMaterial(material.Id, [retained.Id, removed.Id]);
            Save(session, data, [act]);
            (materialId, actId, retainedId, removedId) = (material.Id, act.Id, retained.Id, removed.Id);
            session.Generation.Generate(actId);
        }
        using (var second = Open(workspace, other))
        {
            var data = Data(second);
            data.AddToObject(Assert.Single(data.Catalog.Materials));
            Save(second, data, []);
        }
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var card = Assert.Single(data.Catalog.Materials);
            data.SelectCard(card);
            var retained = Assert.Single(card.Documents, d => d.Id == retainedId);
            data.AttachFile(retained, replacement);
            data.CardDocuments.DeleteRows([data.CardDocuments.RowOf(Assert.Single(card.Documents, d => d.Id == removedId))!]);
            var material = data.Catalog.ObjectMaterial(materialId)!;
            var act = Assert.Single(session.InitialActs);
            Assert.Equal(2, data.CompareMaterialSnapshot(material).Count);
            var originalInput = ((IActInputVersions)session.Repository).LoadActInput(actId)!.Id;
            Assert.True(data.UpdateMaterialSnapshot(material));
            Assert.Equal(retainedId, Assert.Single(Assert.Single(act.Materials).DocumentIds));
            Assert.Empty(data.CompareMaterialSnapshot(material));
            Save(session, data, [act]);
            Assert.True(data.ObjectMaterials.Undo());
            Assert.Contains(removedId, Assert.Single(act.Materials).DocumentIds);
            Assert.Equal("исходный паспорт", File.ReadAllText(data.FullPath(Assert.Single(material.CardSnapshot!.Documents, d => d.Id == retainedId))!));
            Save(session, data, [act]);
            Assert.True(data.ObjectMaterials.Redo());
            Assert.Equal("новый паспорт", File.ReadAllText(data.FullPath(Assert.Single(material.CardSnapshot!.Documents))!));
            Save(session, data, [act]);
            Assert.Equal(originalInput, ((IActInputVersions)session.Repository).LoadActInput(actId)!.Id);
            // Foundation D (D.8): историческая закреплённая редакция воспроизводится явно с исходными байтами,
            // а новый обычный выпуск использует актуальную рабочую редакцию.
            Assert.All(session.Generation.ReproduceHistoricalRevision(actId, originalInput).Preflight.Attachments,
                f => Assert.Equal("исходный паспорт", File.ReadAllText(f.SourcePath)));
            Assert.All(session.Generation.Generate(actId).Preflight.Attachments,
                f => Assert.Equal("новый паспорт", File.ReadAllText(f.SourcePath)));
        }
        using (var reopened = Open(workspace, location))
            Assert.Equal(retainedId, Assert.Single(Assert.Single(Assert.Single(reopened.InitialActs).Materials).DocumentIds));
        using (var second = Open(workspace, other))
            Assert.Equal(2, Assert.Single(second.Catalog.ObjectMaterials).CardSnapshot!.Documents.Count);
    }

    [Fact]
    public void Pasted_Object_Materials_Keep_Order_And_Duplicates_Without_Changing_Library()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        string[] names = ["Первый", "  Пробелы  ", "Первый", "Четвёртый"];
        using (var s = Open(workspace, location))
        {
            var data = Data(s);
            var added = data.AddObjectMaterialsFromText("Первый\tпрочее\r\n\r\n  Пробелы  \nПервый\nЧетвёртый");
            Assert.Equal(names, added.Select(m => m.DisplayName));
            Assert.All(added, m => Assert.Equal(Guid.Empty, m.MaterialId));
            Save(s, data, []);
        }
        using (var s = Open(workspace, location))
            Assert.Equal(names, s.Catalog.ObjectMaterials.Select(m => m.DisplayName));
        using var library = workspace.OpenLibrary();
        Assert.DoesNotContain(library.Load().Materials, m => names.Contains(m.Name));
    }

    [Fact]
    public void Object_Only_Material_And_Act_Document_Survive_Reopening_Without_Shared_Card()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        Guid materialId, documentId, actId;
        using (var s = Open(workspace, location))
        {
            var data = Data(s);
            var material = new ObjectMaterial { ObjectId = s.Catalog.Site.Id, DisplayName = "Материал объекта" };
            data.ObjectMaterials.Add(material);
            data.SelectObjectMaterial(material);
            var document = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "1" };
            data.ObjectDocuments.Add(document);
            var act = NewAct(s, "Монтаж");
            act.AddMaterial(material.Id, [document.Id]);
            (materialId, documentId, actId) = (material.Id, document.Id, act.Id);
            Save(s, data, [act]);
        }

        using (var s = Open(workspace, location))
        {
            var material = Assert.Single(s.Catalog.ObjectMaterials);
            Assert.Equal(materialId, material.Id);
            Assert.Equal(Guid.Empty, material.MaterialId);
            Assert.Equal(documentId, Assert.Single(material.Documents).Id);
            var act = Assert.Single(s.InitialActs, a => a.Id == actId);
            Assert.Contains(documentId, Assert.Single(act.Materials).DocumentIds);
            Assert.Contains("Материал объекта", AosrProjection.Build(act, s.Catalog).Materials);
        }
        using var library = workspace.OpenLibrary();
        Assert.DoesNotContain(library.Load().Materials, m => m.Name == "Материал объекта");
    }

    [Fact]
    public void Material_Status_Preserves_Readiness_When_Attention_Is_Cleared()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var obj = ObjectSetup.Create(workspace, "Объект", "Адрес", _files.TemplatesDirectory);
        using var session = Open(workspace, obj);
        var data = Data(session);
        var material = data.AddToObject(data.CreateCard("Материал"));
        Assert.Equal("Пусто", data.MaterialStatus(material));
        material.Documents.Add(new MaterialDocument { Scope = MaterialDocumentScope.Object });
        Assert.Equal("В работе", data.MaterialStatus(material));
        material.IsReadyForAosr = true;
        Assert.Equal("Готов", data.MaterialStatus(material));
        material.Documents[0].NeedsAttention = true;
        Assert.Equal("Требует внимания", data.MaterialStatus(material));
        material.Documents[0].NeedsAttention = false;
        Assert.Equal("Готов", data.MaterialStatus(material));
        material.NeedsAttention = true;
        Assert.Equal("Требует внимания", data.MaterialStatus(material));
    }

    [Fact]
    public void Library_Edit_And_Delete_Preserve_Snapshots_And_Act_Files_In_Closed_Objects()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "А", "", _files.TemplatesDirectory);
        var b = ObjectSetup.Create(workspace, "Б", "", _files.TemplatesDirectory);
        var file = SourceFile("document.pdf", "certificate bytes");
        Guid cardId, documentId, actA, actB;
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            var card = data.CreateCard("Исходный материал");
            data.SelectCard(card);
            var doc = AddDocument(data, "Паспорт", "П-1", file);
            cardId = card.Id; documentId = doc.Id;
            var om = data.AddToObject(card);
            var act = NewAct(s, "Работа А");
            act.AddMaterial(om.Id, [documentId]); actA = act.Id;
            Save(s, data, [act]);
        }
        using (var s = Open(workspace, b))
        {
            var data = Data(s);
            var card = s.Catalog.Material(cardId)!;
            var om = data.AddToObject(card);
            var act = NewAct(s, "Работа Б");
            act.AddMaterial(om.Id, [documentId]); actB = act.Id;
            Save(s, data, [act]);
        }
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            var card = s.Catalog.Material(cardId)!;
            data.LibraryMaterials.RowOf(card)!["Name"] = "Изменённый материал";
            data.SelectCard(card);
            data.CardDocuments.Rows[0]["Number"] = "П-2";
            Assert.Equal("П-1", s.Catalog.DocumentsOf(Assert.Single(s.Catalog.ObjectMaterials))[0].Number);
            Save(s, data, s.InitialActs);
            var row = data.LibraryMaterials.RowOf(card)!;
            data.LibraryMaterials.DeleteRows([row]);
            Assert.Contains(cardId, data.CollectLibraryChanges().MaterialDeletes!);
            Assert.True(data.LibraryMaterials.Undo());
            Assert.DoesNotContain(cardId, data.CollectLibraryChanges().MaterialDeletes!);
            data.LibraryMaterials.DeleteRows([data.LibraryMaterials.RowOf(card)!]);
            Save(s, data, s.InitialActs);
        }
        using (var library = workspace.OpenLibrary())
            Assert.DoesNotContain(library.Load().Materials, m => m.Id == cardId);
        foreach (var (location, actId) in new[] { (a, actA), (b, actB) })
        using (var s = Open(workspace, location))
        {
            Assert.Null(s.Catalog.Material(cardId));
            var om = Assert.Single(s.Catalog.ObjectMaterials);
            Assert.Equal("Исходный материал", s.Catalog.ObjectNameOf(om));
            var doc = Assert.Single(s.Catalog.DocumentsOf(om));
            Assert.Equal(documentId, doc.Id);
            Assert.Equal("П-1", doc.Number);
            Assert.Contains(documentId, Assert.Single(s.InitialActs.Single(x => x.Id == actId).Materials).DocumentIds);
            var result = s.Generation.Generate(actId);
            Assert.Contains(result.Files, f => f.Kind == "Приложение");
        }
        using var again = workspace.OpenLibrary();
        Assert.DoesNotContain(again.Load().Materials, m => m.Id == cardId);
    }

    [Fact]
    public void Shared_Material_Used_By_Two_Objects_With_Own_Names_And_Documents()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "Объект A", "г. Альфа", _files.TemplatesDirectory);
        var b = ObjectSetup.Create(workspace, "Объект Б (кириллица)", "г. Бета", _files.TemplatesDirectory);
        string passportFile = SourceFile("Паспорт DKC.pdf", "passport");
        string certFile = SourceFile("Сертификат DKC.pdf", "certificate");
        string declFile = SourceFile("Декларация DKC.pdf", "declaration");
        Guid cardId, actA, actB, passport, cert, decl;

        // 1–3. Объект A: карточка в общей библиотеке, 3 общих документа с файлами, материал на объекте.
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            Assert.Empty(data.SimilarCards(Canonical));
            var card = data.CreateCard(Canonical, "DKC");
            cardId = card.Id;
            data.SelectCard(card);
            passport = AddDocument(data, "Паспорт", "б/н", passportFile).Id;
            cert = AddDocument(data, "Сертификат соответствия", "RU C-RU.1", certFile).Id;
            decl = AddDocument(data, "Декларация о соответствии", "ЕАЭС N RU Д-1", declFile).Id;
            var om = data.AddToObject(card);
            data.ObjectMaterials.RowOf(om)!["DisplayName"] = "Труба гофр. д20"; // 7. название на объекте A

            // 11. АОСР объекта A: паспорт + сертификат.
            var act = NewAct(s, "Прокладка трубы");
            act.AddMaterial(om.Id, [passport, cert]);
            actA = act.Id;
            Save(s, data, [act]);
        }

        // 4. Объект Б: тот же материал из общей библиотеки (поиск «DKC 20»), своё название, другой документ.
        using (var s = Open(workspace, b))
        {
            var data = Data(s);
            var found = Assert.Single(data.SearchLibrary("DKC 20"));
            Assert.Equal(cardId, found.Id);
            Assert.Contains(found, data.SimilarCards("труба гофрированная ду20", "dkc")); // защита от дублей: похожая карточка видна
            var om = data.AddToObject(found);
            Assert.Same(om, data.AddToObject(found)); // повторное добавление не дублирует материал объекта
            data.ObjectMaterials.RowOf(om)!["DisplayName"] = "Труба гибкая гофрированная Ø20 DKC"; // 8.
            data.AttachFile(found.Documents.Single(d => d.Id == decl), declFile); // тот же файл ещё раз — без копии

            var act = NewAct(s, "Прокладка гофры");
            act.AddMaterial(om.Id, [decl]); // 12. декларация
            actB = act.Id;
            Save(s, data, [act]);
        }

        // 5–6. Каноническая карточка одна, общие файлы — один раз (по содержимому).
        using (var library = workspace.OpenLibrary())
        {
            var cards = library.Load().Materials.Where(m => m.Name == Canonical).ToList();
            Assert.Single(cards);
            Assert.Equal(3, cards[0].Documents.Count);
            Assert.All(cards[0].Documents, d => Assert.NotNull(d.FileHash));
            Assert.Equal(3, Directory.GetFiles(Path.Combine(library.Folder, "files"), "*", SearchOption.AllDirectories).Length);
        }

        Assert.Equal(3, Directory.GetFiles(Path.Combine(a.Folder, "files"), "*", SearchOption.AllDirectories).Length); // автономные копии Shared
        Assert.Equal(3, Directory.GetFiles(Path.Combine(b.Folder, "files"), "*", SearchOption.AllDirectories).Length);

        // 19–21. «Перезапуск»: новая рабочая область, оба объекта, все названия и выборы на месте; 9–10, 13.
        var restarted = new FileSystemObjectWorkspace(_root);
        using (var s = Open(restarted, a))
        {
            var om = Assert.Single(s.Catalog.ObjectMaterials);
            Assert.Equal(cardId, om.MaterialId);
            Assert.Equal("Труба гофр. д20", om.DisplayName);
            Assert.Equal(Canonical, s.Catalog.Material(cardId)!.Name); // 9.
            var act = s.InitialActs.Single(x => x.Id == actA);
            Assert.Equal(new[] { passport, cert }.Order(), act.Materials[0].DocumentIds.Order());

            // 14–16. Генерация: п. 3 — объектное название, документы — из общей карточки; файлы — в комплект.
            var outcome = s.Generation.Generate(actA);
            Assert.Equal("Труба гофр. д20 — Паспорт № б/н от 01.01.2026, Сертификат соответствия № RU C-RU.1 от 01.01.2026", outcome.Preflight.Texts.Materials);
            Assert.Contains("Труба гофр. д20 — Паспорт № б/н", DocxText(outcome.FullPath), StringComparison.Ordinal);
            Assert.DoesNotContain(Canonical, DocxText(outcome.FullPath), StringComparison.Ordinal);
            var copies = outcome.Files.Where(f => f.Kind == "Приложение").Select(f => Path.GetFileName(f.FullPath)).ToList();
            Assert.Equal(["1_1_Паспорт DKC.pdf", "1_2_Сертификат DKC.pdf"], copies); // формат legacy «id_k_имя»
            Assert.Equal("passport", File.ReadAllText(outcome.Files.First(f => f.Kind == "Приложение").FullPath));
        }

        using (var s = Open(restarted, b))
        {
            var om = Assert.Single(s.Catalog.ObjectMaterials);
            Assert.Equal("Труба гибкая гофрированная Ø20 DKC", om.DisplayName); // 10. объект A не изменил объект Б
            var act = s.InitialActs.Single(x => x.Id == actB);
            Assert.Equal([decl], act.Materials[0].DocumentIds); // 13. выборы независимы
            Assert.Equal("Труба гибкая гофрированная Ø20 DKC — Декларация о соответствии № ЕАЭС N RU Д-1 от 01.01.2026", AosrProjection.Build(act, s.Catalog).Materials);
        }

        // 17–18. Граница реестра: объектные/партийные документы на объекте A → 6 документов → XLSX с объектным названием.
        using (var s = Open(restarted, a))
        {
            var data = Data(s);
            var om = s.Catalog.ObjectMaterials[0];
            data.SelectObjectMaterial(om);
            for (int i = 1; i <= 4; i++)
            {
                var partyDoc = new DocSet.Domain.Library.MaterialDocument { Scope = DocSet.Domain.Library.MaterialDocumentScope.Object, Kind = "Паспорт партии", Number = "П-" + i, DateText = "01.10.2026" };
                data.ObjectDocuments.Add(partyDoc);
                data.AttachFile(partyDoc, SourceFile($"party-{i}.pdf", $"party {i}"));
            }

            var act = s.InitialActs.Single(x => x.Id == actA);
            foreach (var d in om.Documents)
            {
                act.SetMaterialDocumentIncluded(om.Id, d.Id, true);
            }

            Save(s, data, [act]);
            s.Generation.UpdateActVersions(actA);
            var outcome = s.Generation.Generate(actA);
            Assert.Equal(AosrRegistries.MaterialsTitle, outcome.Preflight.Texts.Materials);
            var xlsx = XlsxProbe.Load(Assert.Single(outcome.Files, f => f.Kind == GeneratedArtifact.KindMaterialRegistry).FullPath);
            Assert.Equal("A6:E12", xlsx.TableRef);
            Assert.All(Enumerable.Range(7, 6), r => Assert.Equal("Труба гофр. д20", xlsx.Value($"B{r}")));
            Assert.Equal("Паспорт партии №П-4", xlsx.Value("C12"));

            // Повторная генерация сохраняет каждый байт предыдущего комплекта.
            var previous = Directory.GetFiles(outcome.KitFolder).ToDictionary(p => p, File.ReadAllBytes);
            var again = s.Generation.Generate(actA);
            Assert.NotEqual(outcome.KitFolder, again.KitFolder);
            Assert.All(previous, entry => Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key)));
            Assert.Equal(again.Files.Count, Directory.GetFiles(again.KitFolder).Count(f => !f.EndsWith(AosrGenerationService.ManifestName, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void Removing_Material_From_Act_Keeps_Document_And_Other_Acts()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "Объект", "г. Тест", _files.TemplatesDirectory);
        Guid act1, act2, doc;
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            var card = data.CreateCard("Кабель ВВГнг-LS 3х2,5");
            data.SelectCard(card);
            doc = AddDocument(data, "Сертификат соответствия", "RU.7", null).Id;
            var om = data.AddToObject(card);
            var x = NewAct(s, "Прокладка кабеля 1");
            var y = NewAct(s, "Прокладка кабеля 2");
            y.NumberBase = 2;
            x.AddMaterial(om.Id, [doc]);
            y.AddMaterial(om.Id, [doc]); // один документ — в нескольких актах
            act1 = x.Id;
            act2 = y.Id;
            Save(s, data, [x, y]);
        }

        using (var s = Open(workspace, a))
        {
            var x = s.InitialActs.Single(t => t.Id == act1);
            x.Materials.Clear(); // снять связь с актом
            Save(s, Data(s), [x]);
        }

        using (var s = Open(new FileSystemObjectWorkspace(_root), a))
        {
            Assert.Empty(s.InitialActs.Single(t => t.Id == act1).Materials);
            Assert.Equal([doc], s.InitialActs.Single(t => t.Id == act2).Materials[0].DocumentIds);
            Assert.Contains(s.Catalog.Materials, m => m.Documents.Any(d => d.Id == doc));
        }
    }

    [Fact]
    public void Design_Purposes_And_Point6_Survive_Restart_And_Go_Into_Docx()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "Объект РД", "г. Тест", _files.TemplatesDirectory);
        Guid actId;
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            var only2 = data.Design.Add(new DesignDocument { ObjectId = s.Catalog.Site.Id, Section = "1234-АР", Sheets = "1" }).Item;
            var only6 = data.Design.Add(new DesignDocument { ObjectId = s.Catalog.Site.Id, Section = "1234-КР", Sheets = "2" }).Item;
            var both = data.Design.Add(new DesignDocument { ObjectId = s.Catalog.Site.Id, Section = "1234-ЭОМ", Sheets = "3" }).Item;
            var ntd = s.Catalog.NormativeDocuments.First(n => n.Designation.StartsWith("СП 76", StringComparison.Ordinal)); // общий справочник legacy
            var act = NewAct(s, "Монтаж");
            act.AddDesign(only2.Id, true, false);
            act.AddDesign(only6.Id, false, true);
            act.AddDesign(both.Id);
            act.NormativeRefs.Add(new ActNormativeRef(ntd.Id, ntd.DisplayText));
            actId = act.Id;
            Save(s, data, [act]);
        }

        using var r = Open(new FileSystemObjectWorkspace(_root), a);
        var saved = r.InitialActs.Single(x => x.Id == actId);
        Assert.Equal([(true, false), (false, true), (true, true)], saved.DesignRefs.Select(d => (d.InPoint2, d.InPoint6)));
        var data2 = AosrDocumentMapper.Map(saved, r.Catalog);
        Assert.Equal("1234-АР, л.1; 1234-ЭОМ, л.3", data2.DesignDocumentation);
        string point6 = AosrBookmarkMap.Build(data2).Bookmarks["выполнено_с"];
        Assert.StartsWith("СП 76.13330.2016", point6, StringComparison.Ordinal);
        Assert.EndsWith(";1234-КР, л.2; 1234-ЭОМ, л.3", point6, StringComparison.Ordinal);
        var outcome = r.Generation.Generate(actId);
        Assert.Contains("1234-КР, л.2; 1234-ЭОМ, л.3", DocxText(outcome.FullPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(25, true)]
    public void Schemes_With_Files_Five_In_Act_Six_Into_Registry(int count, bool registry)
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "Объект схем " + count, "г. Тест", _files.TemplatesDirectory);
        Guid actId;
        using (var s = Open(workspace, a))
        {
            var data = Data(s);
            var act = NewAct(s, "Монтаж");
            for (int i = 1; i <= count; i++)
            {
                var row = data.Schemes.Editor.AddRow();
                row.Number = "ИС-" + i;
                row.Title = "Схема " + i;
                row.DateText = "01.10.2026";
                data.AttachFile(row.Document, SourceFile($"Схема {i}.pdf", "scheme " + i));
                act.SupportingDocumentIds.Add(row.DocumentId);
            }

            actId = act.Id;
            Save(s, data, [act]);
        }

        using var r = Open(new FileSystemObjectWorkspace(_root), a);
        var outcome = r.Generation.Generate(actId);
        Assert.Equal(registry, outcome.Files.Any(f => f.Kind == GeneratedArtifact.KindSupportingRegistry));
        Assert.Equal(count, outcome.Files.Count(f => f.Kind == "Приложение")); // файлы схем — в комплект в любом случае
        string text = DocxText(outcome.FullPath);
        Assert.Equal(registry, text.Contains(AosrRegistries.SupportingTitle, StringComparison.Ordinal));
        Assert.Equal(!registry, text.Contains("Исполнительная схема №ИС-5", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_Separates_Errors_From_Warnings_And_Missing_Files_Do_Not_Crash()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "Объект проверки", "г. Тест", _files.TemplatesDirectory);
        using var s = Open(workspace, a);
        var data = Data(s);
        var card = data.CreateCard("Плитка");
        data.SelectCard(card);
        var docs = Enumerable.Range(1, 6).Select(i => AddDocument(data, "Сертификат", "C-" + i, i == 1 ? SourceFile("c1.pdf", "x") : null)).ToList();
        var om = data.AddToObject(card);
        var act = NewAct(s, "Укладка плитки");
        act.AddMaterial(om.Id, docs.Select(d => d.Id));
        Save(s, data, [act]);

        // Foundation D (D.6): уровень 2 (черновик) допускает отсутствие файла как предупреждение; уровень 3 (окончательный выпуск) блокирует.
        File.Delete(data.FullPath(om.CardSnapshot!.Documents[0])!);
        var draftCheck = s.Generation.Check(act.Id, Application.Commands.ValidationLevel.DraftGeneration);
        Assert.True(draftCheck.CanGenerate);
        Assert.Contains(draftCheck.Warnings, w => w.Message.Contains("нет файла приложения", StringComparison.Ordinal));
        var finalCheck = s.Generation.Check(act.Id, Application.Commands.ValidationLevel.FinalRelease);
        Assert.False(finalCheck.CanGenerate);

        var draft = s.Generation.GenerateDraft(act.Id);
        Assert.Equal(GeneratedArtifact.StatusDraftPreview, draft.Artifact.Status);
        Assert.Throws<PreflightException>(() => s.Generation.Generate(act.Id));
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(draft.KitFolder, AosrGenerationService.ManifestName)));
        Assert.Equal(6, report.RootElement.GetProperty("Missing").GetArrayLength());

        // Нет XLSX-шаблона реестра — ошибка понятным текстом, ничего не формируется.
        File.Delete(s.Location.TemplateFile(AosrRegistries.MaterialsTemplate));
        var ex = Assert.Throws<PreflightException>(() => s.Generation.UpdateActVersions(act.Id));
        Assert.Contains("шаблон реестра", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(s.Location.GeneratedActsFolder, "АОСР 1")));

        // Нет номера и наименования — ошибки для окончательного выпуска (уровень 3).
        act.NumberBase = null;
        act.WorkName = string.Empty;
        var errors = AosrChecks.Check(act, s.Catalog, strictFinal: true).Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message).ToList();
        Assert.Contains("нет номера акта", errors);
        Assert.Contains("нет наименования работ (п. 1)", errors);
    }

    [Fact]
    public void SameAttachmentNamesAndActNumbersProduceDistinctVerifiedFiles()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Синтетический объект", "", _files.TemplatesDirectory);
        using var s = Open(workspace, location);
        var data = Data(s);
        var a = NewAct(s, "Монтаж");
        var b = NewAct(s, "Осмотр");
        b.NumberBase = 2;
        foreach (string content in new[] { "one", "two" })
        {
            var scheme = data.Schemes.Editor.AddRow().Document;
            scheme.LegacyId = 7;
            scheme.Number = content;
            data.AttachFile(scheme, SourceFile("Файл.pdf", content));
            a.SupportingDocumentIds.Add(scheme.Id);
        }
        Save(s, data, [a, b]);
        var kit = s.Generation.Generate(a.Id);
        var copies = kit.Files.Where(f => f.Kind == "Приложение").ToList();
        Assert.Equal(2, copies.Count);
        Assert.Equal(2, copies.Select(f => f.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(new[] { "one", "two" }, copies.Select(f => File.ReadAllText(f.FullPath)));
        string first = s.Files.Hash(kit.FullPath);
        var other = s.Generation.Generate(b.Id);
        Assert.NotEqual(kit.KitFolder, other.KitFolder);
        Assert.Equal(first, s.Files.Hash(kit.FullPath));
        File.WriteAllText(data.FullPath(data.Schemes.Rows[0].Document.FilePath)!, "changed");
        Assert.Throws<PreflightException>(() => s.Generation.Generate(a.Id));
        var draft = s.Generation.GenerateDraft(a.Id);
        Assert.Equal(GeneratedArtifact.StatusDraftPreview, draft.Artifact.Status);
        Assert.Contains(draft.Preflight.Attachments, f => !f.Exists && f.Status!.Contains("SHA-256"));
        Assert.Equal("one", File.ReadAllText(copies[0].FullPath));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static ObjectSession Open(FileSystemObjectWorkspace workspace, ObjectLocation location)
        => ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());

    private static ObjectData Data(ObjectSession s) => new(s.Catalog, () => s.InitialActs, s.Files, s.Location.Folder, s.Library.Folder);

    private static Act NewAct(ObjectSession s, string work)
    {
        var site = s.Catalog.Site;
        var org = s.Catalog.Organizations.FirstOrDefault() ?? new Organization { Name = "ООО «Синтетический подрядчик»", IsObjectOnly = true };
        if (s.Catalog.Organization(org.Id) is null) s.Catalog.AddOrganization(org);
        site.CustomerId ??= org.Id;
        site.GeneralContractorId ??= org.Id;
        var person = s.Catalog.Persons.FirstOrDefault() ?? new Person { FullName = "Примеров И. П.", IsObjectOnly = true };
        if (s.Catalog.Person(person.Id) is null) s.Catalog.AddPerson(person);
        var assignment = s.Catalog.Assignments.FirstOrDefault() ?? new PersonAssignment
        {
            ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер",
        };
        if (s.Catalog.Assignment(assignment.Id) is null) s.Catalog.AddAssignment(assignment);
        DesignDocument? syntheticDesign = s.Catalog.DesignDocuments.FirstOrDefault(d => d.Section == "РД-ТЕСТ");
        if (syntheticDesign is null && s.Catalog.DesignDocuments.Count == 0)
        {
            syntheticDesign = new DocSet.Domain.Library.DesignDocument { ObjectId = site.Id, Section = "РД-ТЕСТ", Sheets = "1" };
            s.Catalog.AddDesignDocument(syntheticDesign);
        }

        var act = new Act
        {
            ObjectId = site.Id,
            NumberBase = 1,
            WorkName = work,
            StartDate = new DateOnly(2026, 10, 1),
            EndDate = new DateOnly(2026, 10, 5),
            ActDate = new DateOnly(2026, 10, 6),
        };
        act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        if (syntheticDesign is not null)
            act.AddDesign(syntheticDesign.Id);
        return act;
    }

    private static void Save(ObjectSession s, ObjectData data, IReadOnlyCollection<Act> acts)
    {
        data.PrepareSave();
        s.Save(data.CollectLibraryChanges(), new ObjectChanges(acts, [], s.Catalog));
        data.AcceptChanges();
    }

    private static MaterialDocument AddDocument(ObjectData data, string kind, string number, string? file)
    {
        var d = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = kind, Number = number, DateText = "01.01.2026" };
        data.CardDocuments.Add(d);
        if (file is not null)
        {
            data.AttachFile(d, file);
        }

        return d;
    }

    private string SourceFile(string name, string content)
    {
        string dir = Path.Combine(_root, "Исходные файлы пользователя");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string DocxText(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart!.Document!.Body!.InnerText;
    }
}
