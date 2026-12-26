using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Sqlite;
using DocSet.Documents.Aosr;

namespace DocSet.Integration.Tests;

/// <summary>Хранение объекта в SQLite: акт со всеми связями, люди и назначения, материалы и документы, РД, НТД, перезапуск.</summary>
public sealed class PersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "docset-1c-db-" + Guid.NewGuid().ToString("N"));
    private readonly string _db;

    public PersistenceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "object.docset");
    }

    [Fact]
    public void Empty_Database_Is_Created_With_Current_Schema_And_Reopened()
    {
        using (var repo = new SqliteObjectRepository(_db))
        {
            Assert.Equal(SqliteSchema.CurrentVersion, repo.SchemaVersion);
            Assert.Empty(repo.LoadActs());
        }

        using var again = new SqliteObjectRepository(_db);
        Assert.Equal(SqliteSchema.CurrentVersion, again.SchemaVersion);
    }

    [Fact]
    public void Imported_Signatory_Snapshots_Survive_Reopening_And_Card_Changes()
    {
        var (catalog, act) = Sample();
        var assignment = catalog.Assignment(act.Signatories[SignatoryRole.GeneralContractorSupervisor])!;
        assignment.PersonNameSnapshot = "Историческое имя";
        assignment.PersonNrsSnapshot = "Исторический НРС";
        assignment.OrganizationNameSnapshot = "Историческая организация";
        catalog.Site.CustomerSnapshot = new OrganizationSnapshot("Исторический заказчик", "Исторические реквизиты");
        using (var repo = new SqliteObjectRepository(_db)) repo.ReplaceObject(catalog, [act]);
        using var reopened = new SqliteObjectRepository(_db);
        var loaded = reopened.LoadCatalog();
        var loadedAct = Assert.Single(reopened.LoadActs());
        var saved = loaded.Assignment(loadedAct.Signatories[SignatoryRole.GeneralContractorSupervisor])!;
        loaded.Person(saved.PersonId)!.FullName = "Новое имя";
        loaded.Organization(saved.OrganizationId)!.Name = "Новая организация";
        loaded.Organization(loaded.Site.CustomerId)!.Name = "Новый заказчик";
        loaded.Organization(loaded.Site.CustomerId)!.Requisites = "Новые реквизиты";
        var data = AosrDocumentMapper.Map(loadedAct, loaded);
        var signature = data.Signatories[SignatoryRole.GeneralContractorSupervisor];
        Assert.Equal("Историческое имя", signature.FullName);
        Assert.Equal("Историческая организация", signature.Organization);
        Assert.Equal("Исторический НРС", signature.RegistryNumber);
        Assert.Equal("Исторический заказчик", data.Customer.Name);
        Assert.Equal("Исторические реквизиты", data.Customer.Requisites);
    }

    [Fact]
    public void Material_Readiness_And_Attention_Survive_Reopening()
    {
        var (catalog, act) = Sample();
        var material = catalog.ObjectMaterials[0];
        material.IsReadyForAosr = true;
        material.NeedsAttention = true;
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var saved = Assert.Single(reopened.LoadCatalog().ObjectMaterials);
        Assert.True(saved.IsReadyForAosr);
        Assert.True(saved.NeedsAttention);
    }

    [Fact]
    public void T1_Act_Is_Saved_And_Loaded_With_All_Fields()
    {
        var (catalog, act) = Sample();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var loaded = Assert.Single(reopened.LoadActs());
        Assert.Equal(act.Id, loaded.Id);
        Assert.Equal((act.NumberBase, act.NumberSuffix, act.WorkName, act.Level1, act.Elevation, act.Axes), (loaded.NumberBase, loaded.NumberSuffix, loaded.WorkName, loaded.Level1, loaded.Elevation, loaded.Axes));
        Assert.Equal((act.Quantity, act.Unit, act.StartDate, act.EndDate, act.ActDate), (loaded.Quantity, loaded.Unit, loaded.StartDate, loaded.EndDate, loaded.ActDate));
        Assert.Equal((act.Status, act.Note, act.Copies, act.NextWorks, act.MarkedForGeneration), (loaded.Status, loaded.Note, loaded.Copies, loaded.NextWorks, loaded.MarkedForGeneration));
        Assert.Equal(act.Signatories.OrderBy(kv => kv.Key), loaded.Signatories.OrderBy(kv => kv.Key));
    }

    [Fact]
    public void T2_Person_With_Two_Assignments_Keeps_Roles_Out_Of_Person()
    {
        var (catalog, act) = Sample();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var loaded = reopened.LoadCatalog();
        var person = Assert.Single(loaded.Persons);
        var assignments = loaded.Assignments.Where(a => a.PersonId == person.Id).OrderBy(a => a.Position).ToList();
        Assert.Equal(2, assignments.Count);
        Assert.Equal(["Директор", "Инженер"], assignments.Select(a => a.Position));
        Assert.Equal(new DateOnly(2026, 1, 1), assignments[1].ValidFrom);
        Assert.Contains(SignatoryRole.GeneralContractorSupervisor, assignments[1].RoleHints);
        Assert.True(assignments[0].IncludeOrganizationRequisites);
        Assert.Equal("ОГРН 1", assignments[0].OrganizationRequisitesOverride);
        Assert.NotEqual(assignments[0].OrganizationId, assignments[1].OrganizationId);
    }

    [Fact]
    public void T3_Material_With_Several_Documents_Keeps_Order()
    {
        var (catalog, act) = Sample();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var material = Assert.Single(reopened.LoadCatalog().Materials); // снимок карточки в БД объекта
        Assert.Equal(["Паспорт", "Сертификат соответствия", "Письмо"], material.Documents.Select(d => d.Kind));
        Assert.Equal("19.09.2023 по 18.09.2026", material.Documents[1].DateText);
        Assert.Equal(3, material.Documents[0].SheetCount);
    }

    [Fact]
    public void T4_Act_Excludes_Specific_Material_Documents_Without_Touching_Library()
    {
        var (catalog, act) = Sample();
        var material = catalog.Materials[0];
        var om = catalog.ObjectMaterials[0];
        act.SetMaterialDocumentIncluded(om.Id, material.Documents[2].Id, false);
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
            var loaded = repo.LoadAct(act.Id)!;
            loaded.SetMaterialDocumentIncluded(om.Id, material.Documents[0].Id, false);
            loaded.SetMaterialDocumentIncluded(om.Id, material.Documents[2].Id, true);
            repo.SaveActs([loaded], []);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var saved = reopened.LoadAct(act.Id)!;
        var item = Assert.Single(saved.Materials);
        Assert.Equal(new[] { material.Documents[1].Id, material.Documents[2].Id }.Order(), item.DocumentIds.Order());
        Assert.Equal(3, reopened.LoadCatalog().Materials[0].Documents.Count);
    }

    [Fact]
    public void T5_Design_Documents_Keep_Act_Order()
    {
        var (catalog, act) = Sample();
        act.DesignRefs.Reverse();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        Assert.Equal(act.DesignRefs, reopened.LoadAct(act.Id)!.DesignRefs); // порядок и назначение п. 2 / п. 6
        Assert.Equal(2, reopened.LoadCatalog().DesignDocuments.Count);
    }

    [Fact]
    public void T6_Normative_Refs_Keep_Library_Link_And_Free_Text()
    {
        var (catalog, act) = Sample();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var refs = reopened.LoadAct(act.Id)!.NormativeRefs;
        Assert.Equal(act.NormativeRefs, refs);
        Assert.Equal(catalog.NormativeDocuments[0].Id, refs[0].NormativeDocumentId); // ссылка на общий справочник + текст-снимок
        Assert.Null(refs[1].NormativeDocumentId);
    }

    [Fact]
    public void T7_Edits_Survive_Restart_And_Deletes_Cascade_Links()
    {
        var (catalog, act) = Sample();
        var second = act.Duplicate();
        second.WorkName = "Второй акт";
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act, second]);
        }

        using (var repo = new SqliteObjectRepository(_db))
        {
            var loaded = repo.LoadAct(act.Id)!;
            loaded.WorkName = "Изменено после перезапуска";
            loaded.Status = ActStatus.Signed;
            loaded.SetSignatory(SignatoryRole.Other1, null);
            loaded.NormativeRefs.Add(new ActNormativeRef(null, "ППР"));
            repo.SaveActs([loaded], [second.Id]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        var acts = reopened.LoadActs();
        var saved = Assert.Single(acts);
        Assert.Equal("Изменено после перезапуска", saved.WorkName);
        Assert.Equal(ActStatus.Signed, saved.Status);
        Assert.False(saved.Signatories.ContainsKey(SignatoryRole.Other1));
        Assert.Equal("ППР", saved.NormativeRefs[^1].Text);
    }

    [Fact]
    public void Settings_Roundtrip_Through_Json()
    {
        var (catalog, act) = Sample();
        using (var repo = new SqliteObjectRepository(_db))
        {
            repo.ReplaceObject(catalog, [act]);
        }

        using var reopened = new SqliteObjectRepository(_db);
        Assert.Equal(catalog.Site.Settings, reopened.LoadCatalog().Site.Settings);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Вымышленный объект: один человек в двух организациях, материал из трёх документов, 2 РД, НТД из справочника и текстом.</summary>
    private static (ObjectCatalog Catalog, Act Act) Sample()
    {
        var site = new ObjectSite
        {
            Name = "Тестовый объект",
            Address = "г. Тест",
            Settings = ObjectSettings.Default with
            {
                NumberMask = ["", ActNumberFields.Suffix, "-", ActNumberFields.Number],
                RemoveEmptyRoleBlocks = new HashSet<SignatoryRole> { SignatoryRole.Designer },
                SheetCountInAppendix = true,
            },
        };
        var org1 = new Organization { Name = "ООО «Альфа»", Requisites = "ОГРН 1" };
        var org2 = new Organization { Name = "АО «Бета»", Requisites = "ОГРН 2" };
        site.CustomerId = org2.Id;
        site.GeneralContractorId = org1.Id;
        var person = new Person { FullName = "Петров Пётр Петрович", NrsNumber = "С-00-000001" };
        var a1 = new PersonAssignment
        {
            PersonId = person.Id, OrganizationId = org1.Id, ObjectId = site.Id, Position = "Инженер", AuthorityDocument = "Приказ №1",
            ValidFrom = new DateOnly(2026, 1, 1), RoleHints = { SignatoryRole.GeneralContractorSupervisor },
        };
        var a2 = new PersonAssignment
        {
            PersonId = person.Id, OrganizationId = org2.Id, Position = "Директор", AuthorityDocument = "Приказ №2",
            IncludeOrganizationRequisites = true, OrganizationRequisitesOverride = "ОГРН 1", RoleHints = { SignatoryRole.Other1 },
        };
        var material = new Material
        {
            Name = "Сифон",
            Category = "Канализация",
            Documents =
            {
                new MaterialDocument { Kind = "Паспорт", Number = "б/н", DateText = "б/д", SheetCount = 3 },
                new MaterialDocument { Kind = "Сертификат соответствия", Number = "RU.1", DateText = "19.09.2023 по 18.09.2026" },
                new MaterialDocument { Kind = "Письмо", Number = "5", DateText = "01.02.2024" },
            },
        };
        var rd1 = new DesignDocument { ObjectId = site.Id, Section = "Р1", Sheets = "1-2", OrganizationText = "ООО «П»" };
        var rd2 = new DesignDocument { ObjectId = site.Id, Section = "Р2", Sheets = "3", OrganizationText = "ООО «П»" };
        var norm = new NormativeDocument { Designation = "СП 1.1", Title = "Правила" };
        var scheme = new SupportingDocument { ObjectId = site.Id, Kind = SupportingDocumentKind.ExecutiveScheme, TypeText = "Исполнительная схема", Number = "1", Date = new DateOnly(2026, 7, 20), Title = "Схема" };
        var act = new Act
        {
            ObjectId = site.Id,
            SortOrder = 1,
            NumberBase = 7,
            NumberSuffix = "К",
            WorkName = "Монтаж",
            Level1 = "секция 1",
            Elevation = "на 2 эт.",
            Axes = "в/о 1-2",
            Quantity = 12.345m,
            Unit = "шт",
            StartDate = new DateOnly(2026, 7, 1),
            EndDate = new DateOnly(2026, 7, 20),
            ActDate = new DateOnly(2026, 7, 21),
            Copies = "5",
            NextWorks = "Сдача",
            Note = "примечание",
            Status = ActStatus.Ready,
            MarkedForGeneration = true,
            DesignRefs = { new ActDesignRef(rd1.Id), new ActDesignRef(rd2.Id, InPoint2: true, InPoint6: false) },
            SupportingDocumentIds = { scheme.Id },
            NormativeRefs = { new ActNormativeRef(norm.Id, norm.DisplayText), new ActNormativeRef(null, "Проект ППР") },
        };
        act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, a1.Id);
        act.SetSignatory(SignatoryRole.Other1, a2.Id);
        var om = new ObjectMaterial { ObjectId = site.Id, MaterialId = material.Id, LegacyId = 1, DisplayName = "Сифон на объекте" };
        act.AddMaterial(om.Id, material.Documents.Select(d => d.Id));
        var catalog = new ObjectCatalog(site, [org1, org2], [person], [a1, a2], [material], [om], [scheme], [rd1, rd2], [norm]);
        return (catalog, act);
    }
}
