using System.Reflection;
using System.Text.Json;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Library;

/// <summary>
/// Общая библиотека DocSet в локальном режиме: <c>&lt;рабочая область&gt;\_library\library.docset</c> (SQLite) и папка
/// общих файлов <c>_library\files\</c>. Одна на рабочую область, общая для всех объектов. При создании наполняется
/// справочником НТД legacy (База_НТД, 285 записей) — пользователь не вводит его заново.
/// </summary>
public sealed class SqliteLibrary : ISharedLibrary, ILibraryTrash
{
    public const string FileName = "library.docset";

    internal static IReadOnlyList<string> Steps { get; } =
    [
        """
        CREATE TABLE material (
            id TEXT PRIMARY KEY,
            category TEXT NOT NULL,
            name TEXT NOT NULL,
            brand TEXT NOT NULL,
            manufacturer TEXT NOT NULL,
            unit TEXT NOT NULL,
            note TEXT NOT NULL,
            is_archived INTEGER NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE material_document (
            id TEXT PRIMARY KEY,
            material_id TEXT NOT NULL REFERENCES material(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL,
            kind TEXT NOT NULL,
            number TEXT NOT NULL,
            date_text TEXT NOT NULL,
            sheet_count INTEGER,
            issuer TEXT NOT NULL,
            file_path TEXT,
            file_hash TEXT,
            note TEXT NOT NULL
        );

        CREATE TABLE normative_document (
            id TEXT PRIMARY KEY,
            designation TEXT NOT NULL,
            title TEXT NOT NULL,
            status TEXT NOT NULL,
            note TEXT NOT NULL,
            sort_order INTEGER NOT NULL
        );

        CREATE TABLE organization (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            requisites TEXT NOT NULL
        );

        CREATE TABLE person (
            id TEXT PRIMARY KEY,
            full_name TEXT NOT NULL,
            nrs_number TEXT NOT NULL
        );

        CREATE INDEX ix_material_document ON material_document(material_id, sort_order);
        """,

        // Стабилизация 1D: текущая организация и должность человека — подсказка для новых назначений.
        """
        ALTER TABLE person ADD COLUMN current_organization_id TEXT;
        ALTER TABLE person ADD COLUMN current_position TEXT NOT NULL DEFAULT '';
        """,

        // 1D, второй пакет: пользовательская отметка «Требует внимания» у документов материала.
        """
        ALTER TABLE material_document ADD COLUMN needs_attention INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE material_document ADD COLUMN attention_note TEXT NOT NULL DEFAULT '';
        """,
        // Явно удалённые карточки не восстанавливаются автоматически из снимков старых объектов.
        """
        CREATE TABLE deleted_material (id TEXT PRIMARY KEY);
        """,
        """
        CREATE TABLE deleted_item(id TEXT PRIMARY KEY, json TEXT NOT NULL, restored INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE store_identity(id TEXT PRIMARY KEY);
        INSERT INTO store_identity VALUES (lower(hex(randomblob(16))));
        """,
        "ALTER TABLE material_document ADD COLUMN dates_json TEXT;",
        SaveReceipts.Migration + """
        CREATE TABLE material_file_binding (
            context TEXT NOT NULL, document_id TEXT NOT NULL, version_id TEXT,
            PRIMARY KEY(context, document_id)
        );
        """,
    ];

    private readonly SqliteConnection _connection;
    public long ExpectedRevision { get; private set; }
    public Guid StoreId => _connection.Query("SELECT id FROM store_identity", r => G(r, 0)).Single();
    internal bool Created { get; }

    public SqliteLibrary(string folder)
    {
        Folder = Path.GetFullPath(folder);
        using var mutation = StorageMutation.Enter(Folder, create: true);
        _connection = SqliteSchema.OpenCompatible(Path.Combine(Folder, FileName), Steps, "общей библиотеки", out bool created);
        Created = created;
        if (created)
        {
            SeedLegacyNormative();
        }
        ExpectedRevision = SaveReceipts.Revision(_connection);
    }

    public string Folder { get; }

    /// <summary>Записи НТД legacy из встроенного справочника (обозначение, наименование).</summary>
    private static IReadOnlyList<NormativeDocument> LegacyNormative()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DocSet.LegacyNtd.tsv")
                           ?? throw new InvalidOperationException("Нет встроенного справочника НТД");
        using var reader = new StreamReader(stream);
        var list = new List<NormativeDocument>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.Trim().Length == 0)
            {
                continue;
            }

            var parts = line.Split('\t');
            string designation = parts[0].Trim();
            string title = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            list.Add(new NormativeDocument { Id = NormativeDocument.StableId(designation, title), Designation = designation, Title = title });
        }

        // В База_НТД legacy есть полностью одинаковые строки — это один документ.
        return list.DistinctBy(n => n.Id).ToList();
    }

    public LibrarySnapshot LoadForEditing()
    {
        using var mutation = StorageMutation.Enter(Folder);
        using var tx = _connection.BeginTransaction(deferred: true);
        var snapshot = Load();
        ExpectedRevision = SaveReceipts.Revision(_connection);
        tx.Commit();
        return snapshot;
    }

    public bool HasCurrentRevision() => SaveReceipts.Revision(_connection) == ExpectedRevision;

    public bool HasApplied(Guid operationId)
    {
        using var mutation = StorageMutation.Enter(Folder);
        return SaveReceipts.AppliedAt(_connection, operationId) is not null;
    }

    public LibrarySnapshot Load()
    {
        var materials = _connection.Query("SELECT id, category, name, brand, manufacturer, unit, note, is_archived FROM material ORDER BY name COLLATE NOCASE", r => new Material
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
        var byId = materials.ToDictionary(m => m.Id);
        foreach (var (materialId, doc) in _connection.Query(
                     "SELECT material_id, id, " + DocumentColumns + " FROM material_document ORDER BY material_id, sort_order",
                     r => (G(r, 0), ReadDocument(r, 1, MaterialDocumentScope.Shared))))
        {
            if (byId.TryGetValue(materialId, out var m))
            {
                m.Documents.Add(doc);
            }
        }

        var normative = _connection.Query("SELECT id, designation, title, status, note FROM normative_document ORDER BY sort_order, rowid", r => new NormativeDocument
        {
            Id = G(r, 0),
            Designation = r.GetString(1),
            Title = r.GetString(2),
            Status = r.GetString(3),
            Note = r.GetString(4),
        });
        var organizations = _connection.Query("SELECT id, name, requisites FROM organization ORDER BY name COLLATE NOCASE", r => new Organization
        {
            Id = G(r, 0),
            Name = r.GetString(1),
            Requisites = r.GetString(2),
        });
        var persons = _connection.Query("SELECT id, full_name, nrs_number, current_organization_id, current_position FROM person ORDER BY full_name COLLATE NOCASE", r => new Person
        {
            Id = G(r, 0),
            FullName = r.GetString(1),
            NrsNumber = r.GetString(2),
            CurrentOrganizationId = r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)),
            CurrentPosition = r.GetString(4),
        });
        var deleted = _connection.Query("SELECT id FROM deleted_material", r => G(r, 0));
        return new LibrarySnapshot(materials, normative, organizations, persons, deleted);
    }

    public void Save(LibraryChanges changes) => Save(changes, null);

    public void ApplySave(LibraryChanges changes, SaveStamp stamp) => Save(changes, stamp);

    private void Save(LibraryChanges changes, SaveStamp? stamp)
    {
        if (changes.IsEmpty) return;
        using var mutation = StorageMutation.Enter(Folder);
        using var tx = _connection.BeginTransaction();
        if (stamp is { } operation && SaveReceipts.AppliedAt(_connection, operation.Id) is not null) return;
        long revision = stamp?.ExpectedRevision ?? ExpectedRevision;
        RequireExpectedRevision(revision);
        Save(tx, changes);
        SharedFileBindings.Write(_connection, tx, Folder, changes.MaterialVersions);
        if (changes.Materials.Count != 0 || changes.MaterialDeletes is { Count: > 0 })
            MaterialFolderReceipts.Record(_connection, tx, MaterialStore(), () => MaterialFolderSource.FromLibrary(Load()), changes.MaterialVersions);
        SaveReceipts.Advance(_connection, tx);
        if (stamp is { } applied) SaveReceipts.Record(_connection, tx, applied.Id);
        tx.Commit();
        ExpectedRevision = revision + 1;
    }

    private void RequireExpectedRevision(long revision)
    {
        if (SaveReceipts.Revision(_connection) != revision)
            throw new SaveConflictException("Общая библиотека изменилась в другой сессии. Правки сохранены в текущем окне. Сверьте их с актуальной библиотекой перед повторным внесением.");
    }

    public IReadOnlyList<LibraryDeletedItems> LoadTrash() => _connection.Query("SELECT json FROM deleted_item WHERE restored=0 ORDER BY rowid",
        r => SnapshotJson.Read<LibraryDeletedItems>(r.GetString(0)));

    public IReadOnlyList<TrashHistoryEntry<LibraryDeletedItems>> LoadTrashHistory() => _connection.Query("SELECT json,restored FROM deleted_item ORDER BY rowid",
        r => new TrashHistoryEntry<LibraryDeletedItems>(SnapshotJson.Read<LibraryDeletedItems>(r.GetString(0)), r.GetBoolean(1)));

    public void RestoreDeleted(Guid id)
    {
        using var mutation = StorageMutation.Enter(Folder);
        using var tx = _connection.BeginTransaction();
        RequireExpectedRevision(ExpectedRevision);
        var item = LoadTrash().SingleOrDefault(t => t.Id == id) ?? throw new InvalidOperationException("Запись корзины не найдена");
        var current = Load();
        var changes = TrashRestoration.Restore(item, current);
        if (changes.IsEmpty) throw new InvalidOperationException("Пакет корзины не содержит доступных записей для восстановления.");
        Save(tx, changes);
        if (changes.Normative.Count > 0)
        {
            var ordered = current.Normative.ToList();
            var restored = changes.Normative.Select(n => n.Id).ToHashSet();
            TrashRestoration.RestoreRows(ordered, item.Before.Normative, n => n.Id, restored.Contains);
            for (int i = 0; i < ordered.Count; i++)
                _connection.Exec(tx, "UPDATE normative_document SET sort_order=$order WHERE id=$id", ("$order", i), ("$id", S(ordered[i].Id)));
        }
        _connection.Exec(tx, "UPDATE deleted_item SET restored=1 WHERE id=$id", ("$id", S(id)));
        if (changes.Materials.Count != 0)
            MaterialFolderReceipts.Record(_connection, tx, MaterialStore(), () => MaterialFolderSource.FromLibrary(Load()), restoring: true);
        SaveReceipts.Advance(_connection, tx);
        tx.Commit();
        ExpectedRevision++;
        if (changes.Materials.Count != 0) new FileSystemDocumentFiles().MaterialFolders.Synchronize(MaterialStore());
    }

    private MaterialFolderStore MaterialStore() => new(Folder, StoreId, MaterialFolderScope.Library);

    private void Save(SqliteTransaction tx, LibraryChanges changes)
    {
        if (changes.Organizations.Any(o => o.IsObjectOnly) || changes.Persons.Any(p => p.IsObjectOnly))
            throw new InvalidOperationException("Объектные люди и организации не могут быть записаны в общую библиотеку без явной публикации.");
        var before = Load();
        var removed = (changes.MaterialDeletes ?? []).Concat(changes.NormativeDeletes).Concat(changes.OrganizationDeletes).Concat(changes.PersonDeletes).ToHashSet();
        foreach (var old in before.Materials)
            foreach (var document in old.Documents)
                if (removed.Contains(old.Id) || changes.Materials.Any(m => m.Id == old.Id && m.Documents.All(d => d.Id != document.Id))) removed.Add(document.Id);
        if (removed.Count > 0)
        {
            var item = new LibraryDeletedItems(Guid.NewGuid(), before, [.. removed], DateTimeOffset.UtcNow);
            _connection.Exec(tx, "INSERT INTO deleted_item(id,json) VALUES ($id,$json)", ("$id", S(item.Id)), ("$json", SnapshotJson.Write(item)));
        }
        foreach (var m in changes.Materials)
        {
            _connection.Exec(tx, "DELETE FROM deleted_material WHERE id = $id", ("$id", S(m.Id)));
            _connection.Exec(tx,
                "INSERT INTO material VALUES ($id, $cat, $name, $brand, $man, $unit, $note, $arch, $at) ON CONFLICT(id) DO UPDATE SET " +
                "category = excluded.category, name = excluded.name, brand = excluded.brand, manufacturer = excluded.manufacturer, unit = excluded.unit, " +
                "note = excluded.note, is_archived = excluded.is_archived, updated_at = excluded.updated_at",
                ("$id", S(m.Id)), ("$cat", m.Category), ("$name", m.Name), ("$brand", m.Brand), ("$man", m.Manufacturer), ("$unit", m.Unit),
                ("$note", m.Note), ("$arch", m.IsArchived ? 1 : 0), ("$at", DateTimeOffset.UtcNow.ToString("O", Inv)));
            var keep = m.Documents.Select(d => d.Id).ToList();
            _connection.Exec(tx, $"DELETE FROM material_document WHERE material_id = $m AND id NOT IN ({InList(keep)})", ("$m", S(m.Id)));
            for (int i = 0; i < m.Documents.Count; i++)
            {
                WriteDocument(_connection, tx, m.Documents[i], m.Id, null, i);
            }
        }

        int order = Convert.ToInt32(_connection.Query("SELECT COALESCE(MAX(sort_order), 0) FROM normative_document", r => r.GetInt64(0))[0], Inv);
        foreach (var n in changes.Normative)
        {
            _connection.Exec(tx,
                "INSERT INTO normative_document VALUES ($id, $des, $title, $status, $note, $order) ON CONFLICT(id) DO UPDATE SET " +
                "designation = excluded.designation, title = excluded.title, status = excluded.status, note = excluded.note",
                ("$id", S(n.Id)), ("$des", n.Designation), ("$title", n.Title), ("$status", n.Status), ("$note", n.Note), ("$order", ++order));
        }

        foreach (var o in changes.Organizations)
        {
            _connection.Exec(tx, "INSERT INTO organization VALUES ($id, $name, $req) ON CONFLICT(id) DO UPDATE SET name = excluded.name, requisites = excluded.requisites",
                ("$id", S(o.Id)), ("$name", o.Name), ("$req", o.Requisites));
        }

        foreach (var p in changes.Persons)
        {
            _connection.Exec(tx,
                "INSERT INTO person (id, full_name, nrs_number, current_organization_id, current_position) VALUES ($id, $name, $nrs, $org, $pos) " +
                "ON CONFLICT(id) DO UPDATE SET full_name = excluded.full_name, nrs_number = excluded.nrs_number, " +
                "current_organization_id = excluded.current_organization_id, current_position = excluded.current_position",
                ("$id", S(p.Id)), ("$name", p.FullName), ("$nrs", p.NrsNumber), ("$org", p.CurrentOrganizationId is { } o ? S(o) : null), ("$pos", p.CurrentPosition));
        }

        foreach (var id in changes.MaterialDeletes ?? [])
        {
            _connection.Exec(tx, "INSERT OR IGNORE INTO deleted_material (id) VALUES ($id)", ("$id", S(id)));
            _connection.Exec(tx, "DELETE FROM material_document WHERE material_id = $id", ("$id", S(id)));
            _connection.Exec(tx, "DELETE FROM material WHERE id = $id", ("$id", S(id)));
        }

        foreach (var id in changes.NormativeDeletes)
        {
            _connection.Exec(tx, "DELETE FROM normative_document WHERE id = $id", ("$id", S(id)));
        }

        foreach (var id in changes.OrganizationDeletes)
        {
            _connection.Exec(tx, "DELETE FROM organization WHERE id = $id", ("$id", S(id)));
        }

        foreach (var id in changes.PersonDeletes)
        {
            _connection.Exec(tx, "DELETE FROM person WHERE id = $id", ("$id", S(id)));
        }

    }

    public void Dispose() => _connection.Dispose();

    internal static MaterialDocument ReadDocument(SqliteDataReader r, int i, MaterialDocumentScope scope) => new()
    {
        Id = G(r, i),
        Scope = scope,
        Kind = r.GetString(i + 1),
        Number = r.GetString(i + 2),
        Dates = r.IsDBNull(i + 11) ? MaterialDocumentDates.FromLegacy(r.GetString(i + 3)) :
            JsonSerializer.Deserialize<MaterialDocumentDates>(r.GetString(i + 11))
                ?? throw new InvalidDataException("Не удалось прочитать даты документа материала."),
        SheetCount = NI(r, i + 4),
        Issuer = r.GetString(i + 5),
        FilePath = NS(r, i + 6),
        FileHash = NS(r, i + 7),
        Note = r.GetString(i + 8),
        HasAttentionMark = r.GetInt64(i + 9) != 0,
        AttentionNote = r.GetString(i + 10),
    };

    /// <summary>Колонки документа после id — в порядке <see cref="ReadDocument"/>.</summary>
    internal const string DocumentColumns = "kind, number, date_text, sheet_count, issuer, file_path, file_hash, note, needs_attention, attention_note, dates_json";

    /// <summary>Запись документа материала (общая таблица формата для библиотеки и снимка объекта).</summary>
    internal static void WriteDocument(SqliteConnection c, SqliteTransaction tx, MaterialDocument d, Guid? materialId, Guid? objectMaterialId, int order)
    {
        string objectColumn = objectMaterialId is null ? string.Empty : ", object_material_id";
        string objectValue = objectMaterialId is null ? string.Empty : ", $om";
        string objectUpdate = objectMaterialId is null ? string.Empty : ", object_material_id = excluded.object_material_id";
        c.Exec(tx,
            $"INSERT INTO material_document (id, material_id, sort_order, kind, number, date_text, sheet_count, issuer, file_path, file_hash, note, needs_attention, attention_note, dates_json{objectColumn}) " +
            $"VALUES ($id, $m, $order, $kind, $num, $date, $sheets, $issuer, $file, $hash, $note, $att, $attNote, $dates{objectValue}) ON CONFLICT(id) DO UPDATE SET " +
            "material_id = excluded.material_id, sort_order = excluded.sort_order, kind = excluded.kind, number = excluded.number, date_text = excluded.date_text, " +
            "sheet_count = excluded.sheet_count, issuer = excluded.issuer, file_path = excluded.file_path, file_hash = excluded.file_hash, note = excluded.note, " +
            $"needs_attention = excluded.needs_attention, attention_note = excluded.attention_note, dates_json = excluded.dates_json{objectUpdate}",
            ("$id", S(d.Id)), ("$m", S(materialId)), ("$order", order), ("$kind", d.Kind), ("$num", d.Number),
            ("$date", d.Dates.LegacyOriginal), ("$dates", JsonSerializer.Serialize(d.Dates)),
            ("$sheets", d.SheetCount), ("$issuer", d.Issuer), ("$file", d.FilePath), ("$hash", d.FileHash), ("$note", d.Note),
            ("$att", d.HasAttentionMark ? 1 : 0), ("$attNote", d.AttentionNote), ("$om", S(objectMaterialId)));
    }

    private void SeedLegacyNormative()
    {
        var seed = LegacyNormative();
        Save(new LibraryChanges([], seed, [], [], [], [], []));
    }
}
