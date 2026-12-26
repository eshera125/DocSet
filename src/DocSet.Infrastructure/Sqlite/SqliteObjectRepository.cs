using System.Text.Json;
using System.Text.Json.Serialization;
using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Library;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Sqlite;

/// <summary>
/// Хранилище объекта в SQLite (Microsoft.Data.Sqlite, SQL вручную, без ORM). Один файл на объект.
/// Здесь — данные объекта (карточка, назначения, материалы объекта и объектные документы, схемы, РД, акты, результаты)
/// и <b>снимок</b> используемых записей общей библиотеки (карточки материалов с общими документами, организации, люди):
/// снимок не источник истины, а страховка переносимости — объект открывается и без своей библиотеки.
/// Одно соединение на открытый объект; каждая операция записи — одна транзакция.
/// </summary>
public sealed class SqliteObjectRepository : IObjectRepository, IActInputVersions, IObjectTrash
{
    private readonly SqliteConnection _connection;
    private readonly FileStream _editingLease;
    private readonly IConstructionNumberRegistry? _constructionNumbers;
    private readonly ObjectLocation? _location;

    public SqliteObjectRepository(
        string databasePath,
        IConstructionNumberRegistry? constructionNumbers = null,
        ObjectLocation? location = null)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        _constructionNumbers = constructionNumbers;
        _location = location;
        string folder = Path.GetDirectoryName(DatabasePath)!;
        using var opening = StorageMutation.Enter(folder, create: true);
        SqliteSchema.CheckDatabasePaths(DatabasePath);
        if (File.Exists(DatabasePath))
        {
            _editingLease = ObjectEditingLease.Acquire(DatabasePath);
            try { _connection = SqliteSchema.OpenCompatible(DatabasePath, SqliteSchema.Steps, "объекта", out _); }
            catch { _editingLease.Dispose(); throw; }
        }
        else
        {
            _connection = SqliteSchema.OpenCompatible(DatabasePath, SqliteSchema.Steps, "объекта", out _);
            try { _editingLease = ObjectEditingLease.Acquire(DatabasePath); }
            catch { _connection.Dispose(); throw; }
        }
    }

    public string DatabasePath { get; }
    public Guid? ObjectId => _connection.Query("SELECT id FROM object_site", row => (Guid?)G(row, 0)).SingleOrDefault();

    public int SchemaVersion => SqliteSchema.GetVersion(_connection);
    private IDisposable HoldMutations() => StorageMutation.Enter(Path.GetDirectoryName(Path.GetFullPath(DatabasePath))!);

    public IReadOnlyList<DeletedItems> LoadTrash() => _connection.Query("SELECT json FROM deleted_item WHERE restored=0 ORDER BY rowid",
        r => SnapshotJson.Read<DeletedItems>(r.GetString(0)));

    public IReadOnlyList<TrashHistoryEntry<DeletedItems>> LoadTrashHistory() => _connection.Query("SELECT json, restored FROM deleted_item ORDER BY rowid",
        r => new TrashHistoryEntry<DeletedItems>(SnapshotJson.Read<DeletedItems>(r.GetString(0)), r.GetBoolean(1)));

    public void RestoreDeleted(Guid id)
    {
        var effectiveLocation = (_location ?? new ObjectLocation(
            Path.GetFileName(Path.GetDirectoryName(DatabasePath)!),
            Path.GetDirectoryName(DatabasePath)!)) with { ObjectId = ObjectId };

        void RestoreCore(ConstructionNumberSnapshot? snapshot)
        {
            using var mutation = HoldMutations();
            using var tx = _connection.BeginTransaction();
            var item = LoadTrash().SingleOrDefault(t => t.Id == id) ?? throw new InvalidOperationException("Запись корзины не найдена");
            var currentCatalog = this.LoadCatalog();
            var currentActs = LoadActs();
            var changes = TrashRestoration.Restore(item, CatalogState.From(currentCatalog), [.. currentActs]);
            var restoredActIds = TrashRestoration.RemovedEntries(item).Where(entry => entry.Kind == TrashEntryKind.Act).Select(entry => entry.Id).ToHashSet();

            if (restoredActIds.Count > 0)
            {
                var targetCatalog = changes.Catalog ?? currentCatalog;
                var deleteSet = changes.ActDeletes.ToHashSet();
                var resultingById = currentActs.Where(a => !deleteSet.Contains(a.Id)).ToDictionary(a => a.Id);
                foreach (var up in changes.ActUpserts)
                    resultingById[up.Id] = up;
                var resultingActs = resultingById.Values.ToArray();
                var historical = LoadActInputHistory();

                foreach (var restoredAct in changes.ActUpserts.Where(a => restoredActIds.Contains(a.Id)))
                {
                    var issues = ActNumberPolicy.CheckAct(restoredAct, targetCatalog, resultingActs, historical, snapshot, strictVerification: false);
                    var conflict = issues.FirstOrDefault(i => i.Severity == DiagnosticSeverity.Error && i.Code != ActNumberPolicy.VerificationIncompleteCode);
                    if (conflict is not null)
                        throw new SaveConflictException("Восстановление акта из корзины остановлено из-за конфликта номера: " + conflict.Message);
                }
            }

            SaveChanges(tx, changes);
            foreach (var artifact in item.Artifacts ?? [])
                if (artifact.ActId is { } actId && restoredActIds.Contains(actId))
                    _connection.Exec(tx, "UPDATE generated_artifact SET act_id=$act WHERE id=$id AND act_id IS NULL", ("$act", S(actId)), ("$id", S(artifact.Id)));
            _connection.Exec(tx, "UPDATE deleted_item SET restored=1 WHERE id=$id", ("$id", S(id)));
            if (changes.Catalog is { } catalog)
                MaterialFolderReceipts.Record(_connection, tx, MaterialStore(catalog.Site.Id), () => MaterialFolderSource.FromObject(catalog), restoring: true);
            SaveReceipts.Advance(_connection, tx);
            tx.Commit();
            if (changes.Catalog is { } restored) new FileSystemDocumentFiles().MaterialFolders.Synchronize(MaterialStore(restored.Site.Id));
        }

        if (_constructionNumbers is not null)
        {
            _constructionNumbers.ExecuteLocked(effectiveLocation, snapshot =>
            {
                RestoreCore(snapshot);
                return 0;
            });
            _constructionNumbers.Refresh(effectiveLocation);
        }
        else
        {
            RestoreCore(null);
        }
    }

    private MaterialFolderStore MaterialStore(Guid id) => new(Path.GetDirectoryName(DatabasePath)!, id, MaterialFolderScope.Object);

    public ActInputVersion? LoadActInput(Guid actId) => _connection.Query(
        "SELECT v.json FROM act_input_version v JOIN act_input_current c ON c.version_id=v.id WHERE c.act_id=$id",
        r => SnapshotJson.Read<ActInputVersion>(r.GetString(0)), ("$id", S(actId))).SingleOrDefault();

    public ActInputVersion? LoadActInputById(Guid versionId) => _connection.Query(
        "SELECT json FROM act_input_version WHERE id=$id",
        r => SnapshotJson.Read<ActInputVersion>(r.GetString(0)), ("$id", S(versionId))).SingleOrDefault();

    public IReadOnlyList<ActInputVersion> LoadActInputHistory() => _connection.Query("SELECT json FROM act_input_version ORDER BY rowid",
        r => SnapshotJson.Read<ActInputVersion>(r.GetString(0)));

    public IReadOnlyList<ActInputVersion> LoadActInputHistory(Guid actId) => _connection.Query(
        "SELECT json FROM act_input_version WHERE act_id=$id ORDER BY rowid",
        r => SnapshotJson.Read<ActInputVersion>(r.GetString(0)), ("$id", S(actId)));

    public ActReleaseRevision RequireRelease(Guid actId)
    {
        using var mutation = HoldMutations();
        return ReadRelease(actId);
    }

    private ActReleaseRevision ReadRelease(Guid actId)
    {
        var state = _connection.Query("""
            SELECT a.status, r.value, i.version_id
            FROM act a CROSS JOIN save_revision r LEFT JOIN act_input_current i ON i.act_id=a.id
            WHERE a.id=$id
            """, row => (Status: (ActStatus)row.GetInt32(0), Revision: row.GetInt64(1), Pin: NG(row, 2)), ("$id", S(actId)));
        if (state.Count == 0) throw new SaveConflictException("Акт отсутствует в сохранённом объекте.");
        var (status, revision, pin) = state.Single();
        if (status == ActStatus.Cancelled) throw new SaveConflictException("Новый выпуск отменённого акта запрещён.");
        return new(actId, revision, pin);
    }

    private void CheckRelease(ActReleaseRevision expected)
    {
        if (ReadRelease(expected.ActId) != expected)
            throw new SaveConflictException("Редакция акта или закреплённый вход изменились. Повторите проверку выпуска.");
    }

    public void SaveActInput(ActReleaseRevision expected, ActInputVersion input)
    {
        if (input.Act.Id != expected.ActId) throw new ArgumentException("Вход относится к другому акту.", nameof(input));
        using var mutation = HoldMutations();
        using var tx = _connection.BeginTransaction();
        CheckRelease(expected);
        SaveActInput(tx, input);
        tx.Commit();
    }

    private void SaveActInput(SqliteTransaction tx, ActInputVersion input)
    {
        _connection.Exec(tx, "INSERT OR IGNORE INTO act_input_version VALUES ($id,$act,$json)", ("$id", S(input.Id)), ("$act", S(input.Act.Id)), ("$json", SnapshotJson.Write(input)));
        _connection.Exec(tx, "INSERT OR REPLACE INTO act_input_current VALUES ($act,$id)", ("$act", S(input.Act.Id)), ("$id", S(input.Id)));
    }

    public void PublishRelease(ActReleaseRevision expected, Action publish)
    {
        using var mutation = HoldMutations();
        using var tx = _connection.BeginTransaction();
        CheckRelease(expected);
        publish();
        tx.Commit();
    }

    public void CommitGeneration(Guid operationId, ActReleaseRevision expected, ActInputVersion? input,
        IReadOnlyCollection<GeneratedArtifact> artifacts, Action publish)
        => CommitGeneration(operationId, expected, input, artifacts, publish, null);

    public void CommitGeneration(Guid operationId, ActReleaseRevision expected, ActInputVersion? input,
        IReadOnlyCollection<GeneratedArtifact> artifacts, Action publish, ActLifecycleState? updatedLifecycle)
    {
        if (artifacts.Count == 0 || artifacts.Any(artifact => artifact.ActId != expected.ActId) ||
            input is not null && input.Act.Id != expected.ActId)
            throw new ArgumentException("Комплект относится к другому акту.", nameof(artifacts));
        using var mutation = HoldMutations();
        using var tx = _connection.BeginTransaction();
        if (SaveReceipts.AppliedAt(_connection, operationId) is not null) return;
        CheckRelease(expected);
        publish();
        if (input is not null) SaveActInput(tx, input);
        AddGeneratedArtifacts(tx, artifacts);
        if (updatedLifecycle is not null)
        {
            _connection.Exec(tx,
                "UPDATE act SET lifecycle_json=$lifecycle, status = CASE WHEN status = $draft THEN $ready ELSE status END WHERE id=$id",
                ("$lifecycle", SnapshotJson.Write(updatedLifecycle)),
                ("$draft", (int)ActStatus.Draft),
                ("$ready", (int)ActStatus.Ready),
                ("$id", S(expected.ActId)));
        }
        SaveReceipts.Record(_connection, tx, operationId);
        tx.Commit();
    }

    public bool HasRecordedGeneration(IReadOnlyCollection<GeneratedArtifact> artifacts)
    {
        using var mutation = HoldMutations();
        return artifacts.Count != 0 && artifacts.All(artifact => _connection.Query(
            "SELECT 1 FROM generated_artifact WHERE id=$id AND output_path=$path AND output_hash=$hash",
            row => row.GetInt32(0), ("$id", S(artifact.Id)), ("$path", artifact.OutputPath), ("$hash", artifact.OutputHash)).Count == 1);
    }

    public ObjectCatalogLoad LoadCatalog(LibrarySnapshot library)
    {
        var site = _connection.Query("SELECT id, name, address, customer_id, general_contractor_id, designer_id, settings_json, created_at, customer_snapshot, general_contractor_snapshot, designer_snapshot FROM object_site", r => new ObjectSite
        {
            Id = G(r, 0),
            Name = r.GetString(1),
            Address = r.GetString(2),
            CustomerId = NG(r, 3),
            GeneralContractorId = NG(r, 4),
            DesignerId = NG(r, 5),
            Settings = SettingsJson.Read(r.GetString(6)),
            CreatedAt = DateTimeOffset.Parse(r.GetString(7), Inv),
            CustomerSnapshot = r.IsDBNull(8) ? null : JsonSerializer.Deserialize<OrganizationSnapshot>(r.GetString(8)),
            GeneralContractorSnapshot = r.IsDBNull(9) ? null : JsonSerializer.Deserialize<OrganizationSnapshot>(r.GetString(9)),
            DesignerSnapshot = r.IsDBNull(10) ? null : JsonSerializer.Deserialize<OrganizationSnapshot>(r.GetString(10)),
        }).FirstOrDefault() ?? throw new InvalidOperationException("В БД нет объекта");

        var snapOrganizations = _connection.Query("SELECT id, name, requisites, object_only FROM organization", r => new Organization
        {
            Id = G(r, 0),
            Name = r.GetString(1),
            Requisites = r.GetString(2),
            IsObjectOnly = r.GetInt64(3) != 0,
        });
        var snapPersons = _connection.Query("SELECT id, full_name, nrs_number, current_organization_id, current_position, object_only FROM person", r => new Person
        {
            Id = G(r, 0),
            FullName = r.GetString(1),
            NrsNumber = r.GetString(2),
            CurrentOrganizationId = NG(r, 3),
            CurrentPosition = r.GetString(4),
            IsObjectOnly = r.GetInt64(5) != 0,
        });
        var assignments = _connection.Query(
            "SELECT id, person_id, organization_id, object_id, position, authority_document, valid_from, valid_to, role_hints, include_org_requisites, org_requisites_override, person_name_snapshot, person_nrs_snapshot, organization_name_snapshot FROM person_assignment ORDER BY rowid",
            r => new PersonAssignment
            {
                Id = G(r, 0),
                PersonId = G(r, 1),
                OrganizationId = G(r, 2),
                ObjectId = NG(r, 3),
                Position = r.GetString(4),
                AuthorityDocument = r.GetString(5),
                ValidFrom = ND(r, 6),
                ValidTo = ND(r, 7),
                RoleHints = [.. r.GetString(8).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<SignatoryRole>)],
                IncludeOrganizationRequisites = r.GetInt64(9) != 0,
                OrganizationRequisitesOverride = r.IsDBNull(10) ? null : r.GetString(10),
                PersonNameSnapshot = NS(r, 11),
                PersonNrsSnapshot = NS(r, 12),
                OrganizationNameSnapshot = NS(r, 13),
            });

        var snapMaterials = _connection.Query("SELECT id, category, name, brand, manufacturer, unit, note, is_archived FROM material", r => new Material
        {
            Id = G(r, 0),
            Category = r.GetString(1),
            Name = r.GetString(2),
            Brand = r.GetString(3),
            Manufacturer = r.GetString(4),
            Unit = r.GetString(5),
            Note = r.GetString(6),
            IsArchived = r.GetInt64(7) != 0,
        });
        var objectMaterials = _connection.Query("SELECT id, material_id, legacy_id, display_name, note, excluded_documents, ready_for_aosr, needs_attention, local_category, local_brand, local_manufacturer, local_unit, legacy_metadata_json FROM object_material ORDER BY sort_order, legacy_id", r => new ObjectMaterial
        {
            Id = G(r, 0),
            ObjectId = site.Id,
            MaterialId = G(r, 1),
            LegacyId = NI(r, 2),
            DisplayName = r.GetString(3),
            Note = r.GetString(4),
            ExcludedDocumentIds = [.. r.GetString(5).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)],
            IsReadyForAosr = r.GetInt64(6) != 0,
            NeedsAttention = r.GetInt64(7) != 0,
            LocalCategory = r.GetString(8),
            LocalBrand = r.GetString(9),
            LocalManufacturer = r.GetString(10),
            LocalUnit = r.GetString(11),
            LegacyMetadataJson = r.GetString(12),
        });
        var snapById = snapMaterials.ToDictionary(m => m.Id);
        var objectById = objectMaterials.ToDictionary(m => m.Id);
        foreach (var (materialId, objectMaterialId, doc) in _connection.Query(
                     "SELECT material_id, object_material_id, id, " + SqliteLibrary.DocumentColumns + " FROM material_document ORDER BY material_id, sort_order",
                     r => (NG(r, 0), NG(r, 1), SqliteLibrary.ReadDocument(r, 2, r.IsDBNull(1) ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object))))
        {
            if (objectMaterialId is { } om)
            {
                if (objectById.TryGetValue(om, out var owner))
                {
                    owner.Documents.Add(doc);
                }
            }
            else if (materialId is { } sharedId && snapById.TryGetValue(sharedId, out var card))
            {
                card.Documents.Add(doc);
            }
        }

        var supporting = _connection.Query("SELECT id, object_id, legacy_id, kind, type_text, number, date, title, sheet_count, issuer, file_path, note, file_hash FROM supporting_document ORDER BY kind, legacy_id", r => new SupportingDocument
        {
            Id = G(r, 0),
            ObjectId = G(r, 1),
            LegacyId = NI(r, 2),
            Kind = (SupportingDocumentKind)r.GetInt32(3),
            TypeText = r.GetString(4),
            Number = r.GetString(5),
            Date = ND(r, 6),
            Title = r.GetString(7),
            SheetCount = NI(r, 8),
            Issuer = r.GetString(9),
            FilePath = NS(r, 10),
            Note = r.GetString(11),
            FileHash = NS(r, 12),
        });
        var design = _connection.Query(
            "SELECT id, object_id, legacy_id, section, sheets, organization_text, file_path, note, code, revision, issue_date, superseded_by, file_hash FROM design_document ORDER BY sort_order, legacy_id",
            r => new DesignDocument
            {
                Id = G(r, 0),
                ObjectId = G(r, 1),
                LegacyId = NI(r, 2),
                Section = r.GetString(3),
                Sheets = r.GetString(4),
                OrganizationText = r.GetString(5),
                FilePath = NS(r, 6),
                Note = r.GetString(7),
                Code = r.GetString(8),
                Revision = r.GetString(9),
                IssueDate = r.GetString(10),
                SupersededById = NG(r, 11),
                FileHash = NS(r, 12),
            });
        // НТД в БД объекта — только наследие Фазы 1C (до общей библиотеки): то, чего нет в библиотеке, возвращается в неё.
        var legacyNormative = _connection.Query("SELECT id, designation, title FROM normative_document ORDER BY rowid", r => new NormativeDocument
        {
            Id = G(r, 0),
            Designation = r.GetString(1),
            Title = r.GetString(2),
        });

        foreach (var material in objectMaterials)
            if (snapById.TryGetValue(material.MaterialId, out var snapshot))
                material.CardSnapshot = snapshot.Snapshot();
        foreach (var (id, json) in _connection.Query("SELECT object_material_id,json FROM object_material_snapshot", r => (G(r, 0), r.GetString(1))))
            if (objectById.TryGetValue(id, out var owner)) owner.CardSnapshot = JsonSerializer.Deserialize<Material>(json);

        var deletedMaterialIds = (library.DeletedMaterialIds ?? []).ToHashSet();
        var missing = new LibrarySnapshot(
            Missing(snapMaterials.Where(m => !deletedMaterialIds.Contains(m.Id)), library.Materials, m => m.Id),
            Missing(legacyNormative, library.Normative, n => n.Id),
            Missing(snapOrganizations.Where(o => !o.IsObjectOnly), library.Organizations, o => o.Id),
            Missing(snapPersons.Where(p => !p.IsObjectOnly), library.Persons, p => p.Id));

        var catalog = new ObjectCatalog(
            site,
            snapOrganizations.Where(o => o.IsObjectOnly).Concat(library.Organizations).Concat(missing.Organizations),
            snapPersons.Where(p => p.IsObjectOnly).Concat(library.Persons).Concat(missing.Persons),
            assignments,
            library.Materials.Concat(missing.Materials),
            objectMaterials,
            supporting,
            design,
            library.Normative.Concat(missing.Normative));
        return new ObjectCatalogLoad(catalog, missing);
    }

    public IReadOnlyList<Act> LoadActs() => LoadActsWhere(null);

    public Act? LoadAct(Guid id) => LoadActsWhere(id).FirstOrDefault();

    public long ExpectedRevision
    {
        get { using var mutation = HoldMutations(); return SaveReceipts.Revision(_connection); }
    }

    public bool HasApplied(Guid operationId)
    {
        using var mutation = HoldMutations();
        return SaveReceipts.AppliedAt(_connection, operationId) is not null;
    }

    public void ApplySave(ObjectChanges changes, SaveStamp stamp) => SaveChanges(changes, stamp);

    public void SaveChanges(ObjectChanges changes) => SaveChanges(changes, null);

    private void SaveChanges(ObjectChanges changes, SaveStamp? stamp)
    {
        using var mutation = HoldMutations();
        using var tx = _connection.BeginTransaction();
        if (stamp is { } expected)
        {
            if (SaveReceipts.AppliedAt(_connection, expected.Id) is not null) return;
            if (SaveReceipts.Revision(_connection) != expected.ExpectedRevision)
                throw new SaveConflictException("Рабочая база изменилась после подготовки сохранения.");
        }
        var oldCatalog = CatalogState.From(this.LoadCatalog());
        var oldActs = LoadActs().ToList();
        var afterActs = oldActs.Where(a => !changes.ActDeletes.Contains(a.Id) && changes.ActUpserts.All(u => u.Id != a.Id)).Concat(changes.ActUpserts).ToList();
        var removed = TrashRestoration.Entries(oldCatalog, oldActs)
            .Except(TrashRestoration.Entries(changes.Catalog is { } current ? CatalogState.From(current) : oldCatalog, afterActs)).ToList();
        if (removed.Count > 0)
        {
            var actIds = removed.Where(entry => entry.Kind == TrashEntryKind.Act).Select(entry => entry.Id);
            var deleted = new DeletedItems(Guid.NewGuid(), oldCatalog, oldActs, removed.Select(e => e.Id).Distinct().ToList(), DateTimeOffset.UtcNow,
                actIds.SelectMany(LoadGeneratedArtifacts).ToList(), removed);
            _connection.Exec(tx, "INSERT INTO deleted_item(id,json) VALUES ($id,$json)", ("$id", S(deleted.Id)), ("$json", SnapshotJson.Write(deleted)));
        }
        SaveChanges(tx, changes);
        if (changes.Catalog is { } catalog)
            MaterialFolderReceipts.Record(_connection, tx, MaterialStore(catalog.Site.Id), () => MaterialFolderSource.FromObject(catalog), changes.MaterialVersions);
        if (!changes.IsEmpty) SaveReceipts.Advance(_connection, tx);
        if (stamp is { } applied) SaveReceipts.Record(_connection, tx, applied.Id);
        tx.Commit();
    }

    private void SaveChanges(SqliteTransaction tx, ObjectChanges changes)
    {
        if (changes.Catalog is { } catalog)
        {
            UpsertObjectData(tx, catalog);
        }

        foreach (var id in changes.ActDeletes)
        {
            _connection.Exec(tx, "DELETE FROM act WHERE id = $id", ("$id", S(id)));
        }

        foreach (var act in changes.ActUpserts)
        {
            act.UpdatedAt = DateTimeOffset.UtcNow;
            WriteAct(tx, act);
        }

        if (changes.Catalog is { } c)
        {
            DeleteMissingObjectData(tx, c);
        }

    }

    public void ReplaceObject(ObjectCatalog catalog, IReadOnlyCollection<Act> acts)
    {
        using var mutation = HoldMutations();
        using var tx = _connection.BeginTransaction();
        foreach (string table in new[]
                 {
                     "generated_artifact", "act_normative_ref", "act_design_document", "act_supporting_document", "act_material_document",
                     "act_material", "act_signatory", "act", "normative_document", "design_document", "supporting_document", "material_document",
                     "object_material", "material", "person_assignment", "person", "organization", "object_site",
                 })
        {
            _connection.Exec(tx, $"DELETE FROM {table}");
        }

        UpsertObjectData(tx, catalog);
        foreach (var act in acts)
        {
            WriteAct(tx, act);
        }

        SaveReceipts.Advance(_connection, tx);
        tx.Commit();
    }

    private void AddGeneratedArtifacts(SqliteTransaction tx, IReadOnlyCollection<GeneratedArtifact> artifacts)
    {
        foreach (var a in artifacts)
        {
            _connection.Exec(tx, "INSERT OR IGNORE INTO generated_artifact VALUES ($id, $obj, $act, $kind, $path, $at, $tname, $tver, $in, $out, $status)",
                ("$id", S(a.Id)), ("$obj", S(a.ObjectId)), ("$act", S(a.ActId)), ("$kind", a.DocumentKind), ("$path", a.OutputPath),
                ("$at", a.GeneratedAt.ToString("O", Inv)), ("$tname", a.TemplateName), ("$tver", a.TemplateVersion), ("$in", a.InputHash), ("$out", a.OutputHash),
                ("$status", a.Status));
        }
    }

    public IReadOnlyList<GeneratedArtifact> LoadGeneratedArtifacts(Guid actId)
        => _connection.Query(
            "SELECT id, object_id, act_id, document_kind, output_path, generated_at, template_name, template_version, input_hash, output_hash, status FROM generated_artifact WHERE act_id = $act ORDER BY generated_at, rowid",
            r => new GeneratedArtifact
            {
                Id = G(r, 0),
                ObjectId = G(r, 1),
                ActId = NG(r, 2),
                DocumentKind = r.GetString(3),
                OutputPath = r.GetString(4),
                GeneratedAt = DateTimeOffset.Parse(r.GetString(5), Inv),
                TemplateName = r.GetString(6),
                TemplateVersion = r.GetString(7),
                InputHash = r.GetString(8),
                OutputHash = r.GetString(9),
                Status = r.GetString(10),
            },
            ("$act", S(actId)));

    public void Dispose()
    {
        try { _connection.Dispose(); }
        finally { _editingLease.Dispose(); }
    }

    private static List<T> Missing<T>(IEnumerable<T> snapshot, IEnumerable<T> library, Func<T, Guid> key)
    {
        var have = library.Select(key).ToHashSet();
        return snapshot.Where(x => !have.Contains(key(x))).ToList();
    }

    /// <summary>Данные объекта и снимок используемых записей библиотеки: вставка или обновление.</summary>
    private void UpsertObjectData(SqliteTransaction tx, ObjectCatalog catalog)
    {
        _connection.Exec(tx, "DELETE FROM object_material_snapshot");
        foreach (var material in catalog.ObjectMaterials.Where(m => m.CardSnapshot is not null))
            _connection.Exec(tx, "INSERT INTO object_material_snapshot VALUES ($id,$json)",
                ("$id", S(material.Id)), ("$json", JsonSerializer.Serialize(material.CardSnapshot)));
        var site = catalog.Site;
        _connection.Exec(tx,
            "INSERT INTO object_site (id, name, address, customer_id, general_contractor_id, designer_id, settings_json, created_at, customer_snapshot, general_contractor_snapshot, designer_snapshot) VALUES ($id, $name, $address, $c, $g, $d, $settings, $created, $cs, $gs, $ds) ON CONFLICT(id) DO UPDATE SET " +
            "name = excluded.name, address = excluded.address, customer_id = excluded.customer_id, general_contractor_id = excluded.general_contractor_id, " +
            "designer_id = excluded.designer_id, settings_json = excluded.settings_json, customer_snapshot = excluded.customer_snapshot, general_contractor_snapshot = excluded.general_contractor_snapshot, designer_snapshot = excluded.designer_snapshot",
            ("$id", S(site.Id)), ("$name", site.Name), ("$address", site.Address), ("$c", S(site.CustomerId)), ("$g", S(site.GeneralContractorId)),
            ("$d", S(site.DesignerId)), ("$settings", SettingsJson.Write(site.Settings)), ("$created", site.CreatedAt.ToString("O", Inv)),
            ("$cs", site.CustomerSnapshot is null ? null : JsonSerializer.Serialize(site.CustomerSnapshot)),
            ("$gs", site.GeneralContractorSnapshot is null ? null : JsonSerializer.Serialize(site.GeneralContractorSnapshot)),
            ("$ds", site.DesignerSnapshot is null ? null : JsonSerializer.Serialize(site.DesignerSnapshot)));

        // Снимок организаций и людей: те, на кого ссылается объект (карточка, назначения).
        var orgIds = new HashSet<Guid?> { site.CustomerId, site.GeneralContractorId, site.DesignerId };
        foreach (var a in catalog.Assignments)
        {
            orgIds.Add(a.OrganizationId);
        }

        foreach (var o in catalog.Organizations.Where(o => o.IsObjectOnly || orgIds.Contains(o.Id)))
        {
            _connection.Exec(tx, "INSERT INTO organization (id, name, requisites, object_only) VALUES ($id, $name, $req, $local) ON CONFLICT(id) DO UPDATE SET name = excluded.name, requisites = excluded.requisites, object_only = excluded.object_only",
                ("$id", S(o.Id)), ("$name", o.Name), ("$req", o.Requisites), ("$local", o.IsObjectOnly ? 1 : 0));
        }

        var personIds = catalog.Assignments.Select(a => a.PersonId).ToHashSet();
        foreach (var p in catalog.Persons.Where(p => p.IsObjectOnly || personIds.Contains(p.Id)))
        {
            _connection.Exec(tx,
                "INSERT INTO person (id, full_name, nrs_number, current_organization_id, current_position, object_only) VALUES ($id, $name, $nrs, $org, $pos, $local) " +
                "ON CONFLICT(id) DO UPDATE SET full_name = excluded.full_name, nrs_number = excluded.nrs_number, " +
                "current_organization_id = excluded.current_organization_id, current_position = excluded.current_position, object_only = excluded.object_only",
                ("$id", S(p.Id)), ("$name", p.FullName), ("$nrs", p.NrsNumber), ("$org", p.CurrentOrganizationId is { } o ? S(o) : null), ("$pos", p.CurrentPosition), ("$local", p.IsObjectOnly ? 1 : 0));
        }

        foreach (var a in catalog.Assignments)
        {
            _connection.Exec(tx,
                "INSERT INTO person_assignment (id, person_id, organization_id, object_id, position, authority_document, valid_from, valid_to, role_hints, include_org_requisites, org_requisites_override, person_name_snapshot, person_nrs_snapshot, organization_name_snapshot) VALUES ($id, $p, $o, $obj, $pos, $doc, $from, $to, $hints, $inc, $req, $personName, $personNrs, $orgName) ON CONFLICT(id) DO UPDATE SET " +
                "person_id = excluded.person_id, organization_id = excluded.organization_id, object_id = excluded.object_id, position = excluded.position, " +
                "authority_document = excluded.authority_document, valid_from = excluded.valid_from, valid_to = excluded.valid_to, role_hints = excluded.role_hints, " +
                "include_org_requisites = excluded.include_org_requisites, org_requisites_override = excluded.org_requisites_override, person_name_snapshot = excluded.person_name_snapshot, person_nrs_snapshot = excluded.person_nrs_snapshot, organization_name_snapshot = excluded.organization_name_snapshot",
                ("$id", S(a.Id)), ("$p", S(a.PersonId)), ("$o", S(a.OrganizationId)), ("$obj", S(a.ObjectId)), ("$pos", a.Position),
                ("$doc", a.AuthorityDocument), ("$from", D(a.ValidFrom)), ("$to", D(a.ValidTo)),
                ("$hints", string.Join(',', a.RoleHints.Order())), ("$inc", a.IncludeOrganizationRequisites ? 1 : 0), ("$req", a.OrganizationRequisitesOverride),
                ("$personName", a.PersonNameSnapshot), ("$personNrs", a.PersonNrsSnapshot), ("$orgName", a.OrganizationNameSnapshot));
        }

        // Снимок карточек материалов, используемых объектом, с общими документами.
        foreach (var card in catalog.ObjectMaterials.Select(catalog.ObjectCard).OfType<Material>().DistinctBy(m => m.Id))
        {
            _connection.Exec(tx,
                "INSERT INTO material (id, object_id, legacy_id, category, name, brand, manufacturer, unit, note, is_archived) " +
                "VALUES ($id, '', NULL, $cat, $name, $brand, $man, $unit, $note, $arch) ON CONFLICT(id) DO UPDATE SET " +
                "category = excluded.category, name = excluded.name, brand = excluded.brand, manufacturer = excluded.manufacturer, unit = excluded.unit, " +
                "note = excluded.note, is_archived = excluded.is_archived",
                ("$id", S(card.Id)), ("$cat", card.Category), ("$name", card.Name), ("$brand", card.Brand), ("$man", card.Manufacturer),
                ("$unit", card.Unit), ("$note", card.Note), ("$arch", card.IsArchived ? 1 : 0));
            for (int i = 0; i < card.Documents.Count; i++)
            {
                SqliteLibrary.WriteDocument(_connection, tx, card.Documents[i], card.Id, null, i);
            }
        }

        for (int i = 0; i < catalog.ObjectMaterials.Count; i++)
        {
            var m = catalog.ObjectMaterials[i];
            _connection.Exec(tx,
                "INSERT INTO object_material (id, material_id, legacy_id, display_name, note, sort_order, excluded_documents, ready_for_aosr, needs_attention, local_category, local_brand, local_manufacturer, local_unit, legacy_metadata_json) " +
                "VALUES ($id, $m, $legacy, $name, $note, $order, $excluded, $ready, $attention, $cat, $brand, $man, $unit, $legacyData) ON CONFLICT(id) DO UPDATE SET " +
                "material_id = excluded.material_id, legacy_id = excluded.legacy_id, display_name = excluded.display_name, note = excluded.note, " +
                "sort_order = excluded.sort_order, excluded_documents = excluded.excluded_documents, ready_for_aosr = excluded.ready_for_aosr, needs_attention = excluded.needs_attention, local_category = excluded.local_category, local_brand = excluded.local_brand, local_manufacturer = excluded.local_manufacturer, local_unit = excluded.local_unit, legacy_metadata_json = excluded.legacy_metadata_json",
                ("$id", S(m.Id)), ("$m", S(m.MaterialId)), ("$legacy", m.LegacyId), ("$name", m.DisplayName), ("$note", m.Note), ("$order", i),
                ("$excluded", string.Join(",", m.ExcludedDocumentIds.Order().Select(g => S(g)))), ("$ready", m.IsReadyForAosr ? 1 : 0), ("$attention", m.NeedsAttention ? 1 : 0),
                ("$cat", m.LocalCategory), ("$brand", m.LocalBrand), ("$man", m.LocalManufacturer), ("$unit", m.LocalUnit), ("$legacyData", m.LegacyMetadataJson));
            for (int k = 0; k < m.Documents.Count; k++)
            {
                SqliteLibrary.WriteDocument(_connection, tx, m.Documents[k], null, m.Id, 1000 + k);
            }
        }

        foreach (var d in catalog.SupportingDocuments)
        {
            _connection.Exec(tx,
                "INSERT INTO supporting_document (id, object_id, legacy_id, kind, type_text, number, date, title, sheet_count, issuer, file_path, note, file_hash) VALUES ($id, $obj, $legacy, $kind, $type, $num, $date, $title, $sheets, $issuer, $file, $note, $hash) " +
                "ON CONFLICT(id) DO UPDATE SET object_id = excluded.object_id, legacy_id = excluded.legacy_id, kind = excluded.kind, type_text = excluded.type_text, " +
                "number = excluded.number, date = excluded.date, title = excluded.title, sheet_count = excluded.sheet_count, issuer = excluded.issuer, " +
                "file_path = excluded.file_path, note = excluded.note, file_hash = excluded.file_hash",
                ("$id", S(d.Id)), ("$obj", S(d.ObjectId)), ("$legacy", d.LegacyId), ("$kind", (int)d.Kind), ("$type", d.TypeText), ("$num", d.Number),
                ("$date", D(d.Date)), ("$title", d.Title), ("$sheets", d.SheetCount), ("$issuer", d.Issuer), ("$file", d.FilePath), ("$note", d.Note), ("$hash", d.FileHash));
        }

        for (int i = 0; i < catalog.DesignDocuments.Count; i++)
        {
            var d = catalog.DesignDocuments[i];
            _connection.Exec(tx,
                "INSERT INTO design_document (id, object_id, legacy_id, section, sheets, organization_text, file_path, note, sort_order, code, revision, issue_date, superseded_by, file_hash) " +
                "VALUES ($id, $obj, $legacy, $section, $sheets, $org, $file, $note, $order, $code, $rev, $date, $sup, $hash) ON CONFLICT(id) DO UPDATE SET " +
                "object_id = excluded.object_id, legacy_id = excluded.legacy_id, section = excluded.section, sheets = excluded.sheets, " +
                "organization_text = excluded.organization_text, file_path = excluded.file_path, note = excluded.note, sort_order = excluded.sort_order, " +
                "code = excluded.code, revision = excluded.revision, issue_date = excluded.issue_date, superseded_by = excluded.superseded_by, file_hash = excluded.file_hash",
                ("$id", S(d.Id)), ("$obj", S(d.ObjectId)), ("$legacy", d.LegacyId), ("$section", d.Section), ("$sheets", d.Sheets),
                ("$org", d.OrganizationText), ("$file", d.FilePath), ("$note", d.Note), ("$order", i),
                ("$code", d.Code), ("$rev", d.Revision), ("$date", d.IssueDate), ("$sup", d.SupersededById is { } sup ? S(sup) : null), ("$hash", d.FileHash));
        }
    }

    /// <summary>Удалить из БД записи объекта, которых нет в рабочем наборе, вместе со связями актов на них.</summary>
    private void DeleteMissingObjectData(SqliteTransaction tx, ObjectCatalog catalog)
    {
        string objectMaterials = InList(catalog.ObjectMaterials.Select(m => m.Id));
        _connection.Exec(tx, $"DELETE FROM act_material WHERE object_material_id NOT IN ({objectMaterials})");
        _connection.Exec(tx, $"DELETE FROM material_document WHERE object_material_id IS NOT NULL AND object_material_id NOT IN ({objectMaterials})");
        _connection.Exec(tx, $"DELETE FROM object_material WHERE id NOT IN ({objectMaterials})");

        // Общие документы, исключённые на объекте, снимаются со всех актов объекта (акт видит только доступные на объекте).
        foreach (var m in catalog.ObjectMaterials.Where(m => m.ExcludedDocumentIds.Count > 0))
        {
            _connection.Exec(tx, $"DELETE FROM act_material_document WHERE object_material_id = $om AND document_id IN ({InList(m.ExcludedDocumentIds)})", ("$om", S(m.Id)));
        }

        // Документы: общие — по карточкам снимка, объектные — по материалам объекта.
        var cards = catalog.ObjectMaterials.Select(catalog.ObjectCard).OfType<Material>().DistinctBy(m => m.Id).ToList();
        var sharedDocs = cards.SelectMany(m => m.Documents).Select(d => d.Id);
        var objectDocs = catalog.ObjectMaterials.SelectMany(m => m.Documents).Select(d => d.Id);
        _connection.Exec(tx, $"DELETE FROM material_document WHERE id NOT IN ({InList(sharedDocs.Concat(objectDocs))})");
        _connection.Exec(tx, $"DELETE FROM material WHERE id NOT IN ({InList(cards.Select(c => c.Id))})");

        string assignments = InList(catalog.Assignments.Select(a => a.Id));
        _connection.Exec(tx, $"DELETE FROM act_signatory WHERE assignment_id NOT IN ({assignments})");
        _connection.Exec(tx, $"DELETE FROM person_assignment WHERE id NOT IN ({assignments})");
        _connection.Exec(tx, $"DELETE FROM person WHERE object_only = 1 AND id NOT IN ({InList(catalog.Persons.Select(p => p.Id))})");
        _connection.Exec(tx, $"DELETE FROM organization WHERE object_only = 1 AND id NOT IN ({InList(catalog.Organizations.Select(o => o.Id))})");

        string supporting = InList(catalog.SupportingDocuments.Select(d => d.Id));
        _connection.Exec(tx, $"DELETE FROM act_supporting_document WHERE document_id NOT IN ({supporting})");
        _connection.Exec(tx, $"DELETE FROM supporting_document WHERE id NOT IN ({supporting})");

        string design = InList(catalog.DesignDocuments.Select(d => d.Id));
        _connection.Exec(tx, $"DELETE FROM act_design_document WHERE design_document_id NOT IN ({design})");
        _connection.Exec(tx, $"DELETE FROM design_document WHERE id NOT IN ({design})");
    }

    private List<Act> LoadActsWhere(Guid? id)
    {
        string filter = id is null ? string.Empty : " WHERE id = $id";
        string linkFilter = id is null ? string.Empty : " WHERE act_id = $id";
        (string, object?)[] p = id is null ? [] : [("$id", S(id))];

        var inheritedSignedIds = new HashSet<Guid>();
        var acts = _connection.Query(
            "SELECT id, object_id, legacy_id, sort_order, act_type, number_base, number_suffix, work_name, level1, level2, level3, elevation, axes, quantity, unit, " +
            "production_conditions, next_works, start_date, end_date, act_date, copies, additional_info, manual_appendices, note, status, marked_for_generation, updated_at, created_at, lifecycle_json " +
            "FROM act" + filter + " ORDER BY sort_order, legacy_id",
            r =>
            {
                var rowId = G(r, 0);
                var status = (ActStatus)r.GetInt32(24);
                var updatedAt = DateTimeOffset.Parse(r.GetString(26), Inv);
                string createdText = r.IsDBNull(27) ? string.Empty : r.GetString(27);
                var createdAt = string.IsNullOrWhiteSpace(createdText) ? updatedAt : DateTimeOffset.Parse(createdText, Inv);
                bool missingLifecycle = r.IsDBNull(28) || string.IsNullOrWhiteSpace(r.GetString(28));
                var lifecycle = missingLifecycle
                    ? new ActLifecycleState()
                    : SnapshotJson.Read<ActLifecycleState>(r.GetString(28));
                if (missingLifecycle && status == ActStatus.Signed)
                    inheritedSignedIds.Add(rowId);
                return new Act
                {
                    Id = rowId,
                    ObjectId = G(r, 1),
                    LegacyId = NI(r, 2),
                    SortOrder = r.GetInt32(3),
                    ActType = r.GetString(4),
                    NumberBase = NI(r, 5),
                    NumberSuffix = r.GetString(6),
                    WorkName = r.GetString(7),
                    Level1 = r.GetString(8),
                    Level2 = r.GetString(9),
                    Level3 = r.GetString(10),
                    Elevation = r.GetString(11),
                    Axes = r.GetString(12),
                    Quantity = r.IsDBNull(13) ? null : decimal.Parse(r.GetString(13), Inv),
                    Unit = r.GetString(14),
                    ProductionConditions = r.GetString(15),
                    NextWorks = r.GetString(16),
                    StartDate = ND(r, 17),
                    EndDate = ND(r, 18),
                    ActDate = ND(r, 19),
                    Copies = r.GetString(20),
                    AdditionalInfo = r.GetString(21),
                    ManualAppendices = r.GetString(22),
                    Note = r.GetString(23),
                    Status = status,
                    MarkedForGeneration = r.GetInt64(25) != 0,
                    CreatedAt = createdAt,
                    UpdatedAt = updatedAt,
                    Lifecycle = lifecycle,
                };
            },
            p);
        var byId = acts.ToDictionary(a => a.Id);

        if (inheritedSignedIds.Count > 0)
        {
            var mask = _connection.Query("SELECT settings_json FROM object_site", r => SettingsJson.Read(r.GetString(0)).NumberMask).FirstOrDefault()
                ?? ObjectSettings.Default.NumberMask;
            foreach (var inheritedId in inheritedSignedIds)
            {
                var inheritedAct = byId[inheritedId];
                string display = ActNumbering.FinalNumber(inheritedAct, mask);
                Guid? pinnedInputId = _connection.Query(
                    "SELECT version_id FROM act_input_current WHERE act_id=$id",
                    r => (Guid?)G(r, 0), ("$id", S(inheritedId))).SingleOrDefault();
                var latestOfficial = LoadGeneratedArtifacts(inheritedId)
                    .LastOrDefault(a => string.Equals(a.DocumentKind, inheritedAct.ActType, StringComparison.Ordinal) &&
                        a.Status is GeneratedArtifact.StatusOk or GeneratedArtifact.StatusWarnings);

                ActReleaseRecord? preservedRelease = null;
                if (latestOfficial is not null)
                {
                    preservedRelease = new ActReleaseRecord(
                        latestOfficial.Id,
                        pinnedInputId,
                        latestOfficial.GeneratedAt,
                        display,
                        latestOfficial.InputHash,
                        Path.GetDirectoryName(latestOfficial.OutputPath) ?? string.Empty,
                        RevisionNumber: 1);
                }

                var inheritedSigning = new ActSigningRecord(
                    StableGuid.From("inherited-signing:" + inheritedId.ToString("N")),
                    SignedAt: null,
                    RevisionNumber: 1,
                    InputVersionId: pinnedInputId,
                    ReleaseId: preservedRelease?.ReleaseId,
                    ActNumber: display,
                    Note: "Наследованное состояние подписания (схема <= 14)",
                    IsInherited: true);

                inheritedAct.Lifecycle.IsInheritedSignedState = true;
                if (preservedRelease is not null)
                {
                    inheritedAct.Lifecycle.CurrentRelease = preservedRelease;
                    inheritedAct.Lifecycle.ReleaseHistory.Add(preservedRelease);
                }
                inheritedAct.Lifecycle.CurrentSigning = inheritedSigning;
                inheritedAct.Lifecycle.SignedHistory.Add(inheritedSigning);
            }
        }

        foreach (var (actId, role, assignment) in _connection.Query("SELECT act_id, role, assignment_id FROM act_signatory" + linkFilter, r => (G(r, 0), (SignatoryRole)r.GetInt32(1), G(r, 2)), p))
        {
            byId[actId].Signatories[role] = assignment;
        }

        foreach (var (actId, materialId, overrideName) in _connection.Query("SELECT act_id, object_material_id, display_name_override FROM act_material" + linkFilter + " ORDER BY act_id, sort_order", r => (G(r, 0), G(r, 1), r.GetString(2)), p))
        {
            byId[actId].Materials.Add(new ActMaterial { ObjectMaterialId = materialId, DisplayNameOverride = overrideName });
        }

        foreach (var (actId, materialId, documentId) in _connection.Query("SELECT act_id, object_material_id, document_id FROM act_material_document" + linkFilter, r => (G(r, 0), G(r, 1), G(r, 2)), p))
        {
            byId[actId].Materials.First(m => m.ObjectMaterialId == materialId).DocumentIds.Add(documentId);
        }

        foreach (var (actId, docId) in _connection.Query("SELECT act_id, document_id FROM act_supporting_document" + linkFilter + " ORDER BY act_id, sort_order", r => (G(r, 0), G(r, 1)), p))
        {
            byId[actId].SupportingDocumentIds.Add(docId);
        }

        foreach (var (actId, docId, in2, in6) in _connection.Query("SELECT act_id, design_document_id, in_point2, in_point6 FROM act_design_document" + linkFilter + " ORDER BY act_id, sort_order", r => (G(r, 0), G(r, 1), r.GetInt64(2) != 0, r.GetInt64(3) != 0), p))
        {
            byId[actId].DesignRefs.Add(new ActDesignRef(docId, in2, in6));
        }

        foreach (var (actId, normId, text) in _connection.Query("SELECT act_id, normative_document_id, text FROM act_normative_ref" + linkFilter + " ORDER BY act_id, sort_order", r => (G(r, 0), NG(r, 1), r.GetString(2)), p))
        {
            byId[actId].NormativeRefs.Add(new ActNormativeRef(normId, text));
        }

        return acts;
    }

    private void WriteAct(SqliteTransaction tx, Act a)
    {
        var created = a.CreatedAt == default ? a.UpdatedAt : a.CreatedAt;
        string? lifecycleJson = SnapshotJson.Write(a.Lifecycle ?? new ActLifecycleState());
        _connection.Exec(tx,
            "INSERT INTO act (id, object_id, legacy_id, sort_order, act_type, number_base, number_suffix, work_name, level1, level2, level3, elevation, axes, quantity, unit, " +
            "production_conditions, next_works, start_date, end_date, act_date, copies, additional_info, manual_appendices, note, status, marked_for_generation, updated_at, created_at, lifecycle_json) " +
            "VALUES ($id, $obj, $legacy, $sort, $type, $num, $suffix, $work, $l1, $l2, $l3, $elev, $axes, $qty, $unit, $cond, $next, $start, $end, $date, $copies, $info, $manual, $note, $status, $marked, $updated, $created, $lifecycle) " +
            "ON CONFLICT(id) DO UPDATE SET object_id = excluded.object_id, legacy_id = excluded.legacy_id, sort_order = excluded.sort_order, act_type = excluded.act_type, " +
            "number_base = excluded.number_base, number_suffix = excluded.number_suffix, work_name = excluded.work_name, level1 = excluded.level1, level2 = excluded.level2, " +
            "level3 = excluded.level3, elevation = excluded.elevation, axes = excluded.axes, quantity = excluded.quantity, unit = excluded.unit, " +
            "production_conditions = excluded.production_conditions, next_works = excluded.next_works, start_date = excluded.start_date, end_date = excluded.end_date, " +
            "act_date = excluded.act_date, copies = excluded.copies, additional_info = excluded.additional_info, manual_appendices = excluded.manual_appendices, " +
            "note = excluded.note, status = excluded.status, marked_for_generation = excluded.marked_for_generation, updated_at = excluded.updated_at, " +
            "created_at = CASE WHEN act.created_at = '' THEN excluded.created_at ELSE act.created_at END, lifecycle_json = excluded.lifecycle_json, version = act.version + 1",
            ("$id", S(a.Id)), ("$obj", S(a.ObjectId)), ("$legacy", a.LegacyId), ("$sort", a.SortOrder), ("$type", a.ActType), ("$num", a.NumberBase),
            ("$suffix", a.NumberSuffix), ("$work", a.WorkName), ("$l1", a.Level1), ("$l2", a.Level2), ("$l3", a.Level3), ("$elev", a.Elevation), ("$axes", a.Axes),
            ("$qty", a.Quantity?.ToString(Inv)), ("$unit", a.Unit), ("$cond", a.ProductionConditions), ("$next", a.NextWorks), ("$start", D(a.StartDate)),
            ("$end", D(a.EndDate)), ("$date", D(a.ActDate)), ("$copies", a.Copies), ("$info", a.AdditionalInfo), ("$manual", a.ManualAppendices), ("$note", a.Note),
            ("$status", (int)a.Status), ("$marked", a.MarkedForGeneration ? 1 : 0), ("$updated", a.UpdatedAt.ToString("O", Inv)),
            ("$created", created.ToString("O", Inv)), ("$lifecycle", lifecycleJson));

        string id = S(a.Id)!;
        foreach (string table in new[] { "act_signatory", "act_material_document", "act_material", "act_supporting_document", "act_design_document", "act_normative_ref" })
        {
            _connection.Exec(tx, $"DELETE FROM {table} WHERE act_id = $id", ("$id", id));
        }

        // Ссылки на записи, которых нет в БД объекта (удалены), не записываются — они ничего не печатают.
        foreach (var (role, assignment) in a.Signatories)
        {
            _connection.Exec(tx, "INSERT INTO act_signatory SELECT $id, $role, $a WHERE EXISTS (SELECT 1 FROM person_assignment WHERE id = $a)",
                ("$id", id), ("$role", (int)role), ("$a", S(assignment)));
        }

        for (int i = 0; i < a.Materials.Count; i++)
        {
            var m = a.Materials[i];
            _connection.Exec(tx, "INSERT INTO act_material SELECT $id, $m, $order, $name WHERE EXISTS (SELECT 1 FROM object_material WHERE id = $m)",
                ("$id", id), ("$m", S(m.ObjectMaterialId)), ("$order", i), ("$name", m.DisplayNameOverride));
            foreach (var doc in m.DocumentIds)
            {
                _connection.Exec(tx,
                    "INSERT INTO act_material_document SELECT $id, $m, $doc WHERE EXISTS (SELECT 1 FROM material_document WHERE id = $doc) " +
                    "AND EXISTS (SELECT 1 FROM act_material WHERE act_id = $id AND object_material_id = $m)",
                    ("$id", id), ("$m", S(m.ObjectMaterialId)), ("$doc", S(doc)));
            }
        }

        for (int i = 0; i < a.SupportingDocumentIds.Count; i++)
        {
            _connection.Exec(tx, "INSERT INTO act_supporting_document SELECT $id, $doc, $order WHERE EXISTS (SELECT 1 FROM supporting_document WHERE id = $doc)",
                ("$id", id), ("$doc", S(a.SupportingDocumentIds[i])), ("$order", i));
        }

        for (int i = 0; i < a.DesignRefs.Count; i++)
        {
            var r = a.DesignRefs[i];
            _connection.Exec(tx, "INSERT INTO act_design_document SELECT $id, $doc, $order, $p2, $p6 WHERE EXISTS (SELECT 1 FROM design_document WHERE id = $doc)",
                ("$id", id), ("$doc", S(r.DesignDocumentId)), ("$order", i), ("$p2", r.InPoint2 ? 1 : 0), ("$p6", r.InPoint6 ? 1 : 0));
        }

        for (int i = 0; i < a.NormativeRefs.Count; i++)
        {
            // НТД — общая библиотека (другая БД): ссылка хранится как Id + текст-снимок, без внешнего ключа.
            var n = a.NormativeRefs[i];
            _connection.Exec(tx, "INSERT INTO act_normative_ref VALUES ($id, $order, $doc, $text)", ("$id", id), ("$order", i), ("$doc", S(n.NormativeDocumentId)), ("$text", n.Text));
        }
    }
}

/// <summary>Настройки объекта в JSON-колонке (enum — строками, чтобы БД читалась человеком и не зависела от порядка enum).</summary>
internal static class SettingsJson
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public static string Write(ObjectSettings s) => JsonSerializer.Serialize(new Dto
    {
        NumberMask = [.. s.NumberMask],
        RemoveEmptyRoleBlocks = [.. s.RemoveEmptyRoleBlocks.Order()],
        ShortSignatoryNames = s.ShortSignatoryNames,
        AppendixOrder = [.. s.AppendixOrder],
        MaterialNamesInAppendix = s.MaterialNamesInAppendix,
        SheetCountInAppendix = s.SheetCountInAppendix,
        MaterialRegistryEnabled = s.MaterialRegistryEnabled,
        AppendixRegistryEnabled = s.AppendixRegistryEnabled,
        RegistryThreshold = s.RegistryThreshold,
        DefaultSignatories = s.DefaultSignatories.ToDictionary(kv => kv.Key, kv => kv.Value),
        DefaultCopies = s.DefaultCopies,
        DefaultSuffix = s.DefaultSuffix,
        RequisitesRoles = [.. s.RequisitesRoles.Order()],
    }, Options);

    public static ObjectSettings Read(string json)
    {
        var d = JsonSerializer.Deserialize<Dto>(json, Options) ?? new Dto();
        return new ObjectSettings
        {
            NumberMask = d.NumberMask,
            RemoveEmptyRoleBlocks = d.RemoveEmptyRoleBlocks.ToHashSet(),
            ShortSignatoryNames = d.ShortSignatoryNames,
            AppendixOrder = d.AppendixOrder,
            MaterialNamesInAppendix = d.MaterialNamesInAppendix,
            SheetCountInAppendix = d.SheetCountInAppendix,
            MaterialRegistryEnabled = d.MaterialRegistryEnabled,
            AppendixRegistryEnabled = d.AppendixRegistryEnabled,
            RegistryThreshold = d.RegistryThreshold,
            DefaultSignatories = d.DefaultSignatories ?? [],
            DefaultCopies = d.DefaultCopies ?? string.Empty,
            DefaultSuffix = d.DefaultSuffix ?? string.Empty,
            RequisitesRoles = (d.RequisitesRoles ?? []).ToHashSet(),
        };
    }

    private sealed class Dto
    {
        public string[] NumberMask { get; set; } = [];

        public SignatoryRole[] RemoveEmptyRoleBlocks { get; set; } = [];

        public bool ShortSignatoryNames { get; set; } = true;

        public AppendixGroup[] AppendixOrder { get; set; } = [];

        public bool MaterialNamesInAppendix { get; set; } = true;

        public bool SheetCountInAppendix { get; set; }

        public bool MaterialRegistryEnabled { get; set; } = true;

        public bool AppendixRegistryEnabled { get; set; } = true;

        public int RegistryThreshold { get; set; } = 5;

        public Dictionary<SignatoryRole, Guid>? DefaultSignatories { get; set; }

        public string? DefaultCopies { get; set; }

        public string? DefaultSuffix { get; set; }

        public SignatoryRole[]? RequisitesRoles { get; set; }
    }
}
