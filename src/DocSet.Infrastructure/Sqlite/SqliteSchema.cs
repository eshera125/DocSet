using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using DocSet.Infrastructure.Library;
using Microsoft.Data.Sqlite;

namespace DocSet.Infrastructure.Sqlite;

/// <summary>
/// Схема БД объекта и её обновление. Версия схемы — PRAGMA user_version; при создании или явном обновлении применяются
/// недостающие шаги по порядку, каждый в своей транзакции. Новый шаг — новый элемент в конце списка;
/// существующие шаги не меняются (иначе старые БД разойдутся с новыми).
/// </summary>
public static class SqliteSchema
{
    public static IReadOnlyList<string> Steps { get; } =
    [
        // 1 — первый vertical slice АОСР.
        """
        CREATE TABLE object_site (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            address TEXT NOT NULL,
            customer_id TEXT,
            general_contractor_id TEXT,
            designer_id TEXT,
            settings_json TEXT NOT NULL,
            created_at TEXT NOT NULL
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

        CREATE TABLE person_assignment (
            id TEXT PRIMARY KEY,
            person_id TEXT NOT NULL REFERENCES person(id),
            organization_id TEXT NOT NULL REFERENCES organization(id),
            object_id TEXT,
            position TEXT NOT NULL,
            authority_document TEXT NOT NULL,
            valid_from TEXT,
            valid_to TEXT,
            role_hints TEXT NOT NULL,
            include_org_requisites INTEGER NOT NULL,
            org_requisites_override TEXT
        );

        CREATE TABLE material (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            legacy_id INTEGER,
            category TEXT NOT NULL,
            name TEXT NOT NULL
        );

        CREATE TABLE material_document (
            id TEXT PRIMARY KEY,
            material_id TEXT NOT NULL REFERENCES material(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL,
            kind TEXT NOT NULL,
            number TEXT NOT NULL,
            date_text TEXT NOT NULL,
            sheet_count INTEGER,
            issuer TEXT NOT NULL
        );

        CREATE TABLE supporting_document (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            legacy_id INTEGER,
            kind INTEGER NOT NULL,
            type_text TEXT NOT NULL,
            number TEXT NOT NULL,
            date TEXT,
            title TEXT NOT NULL,
            sheet_count INTEGER,
            issuer TEXT NOT NULL
        );

        CREATE TABLE design_document (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            legacy_id INTEGER,
            section TEXT NOT NULL,
            sheets TEXT NOT NULL,
            organization_text TEXT NOT NULL
        );

        CREATE TABLE normative_document (
            id TEXT PRIMARY KEY,
            designation TEXT NOT NULL,
            title TEXT NOT NULL
        );

        CREATE TABLE act (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            legacy_id INTEGER,
            sort_order INTEGER NOT NULL,
            act_type TEXT NOT NULL,
            number_base INTEGER,
            number_suffix TEXT NOT NULL,
            work_name TEXT NOT NULL,
            level1 TEXT NOT NULL,
            level2 TEXT NOT NULL,
            level3 TEXT NOT NULL,
            elevation TEXT NOT NULL,
            axes TEXT NOT NULL,
            quantity TEXT,
            unit TEXT NOT NULL,
            production_conditions TEXT NOT NULL,
            next_works TEXT NOT NULL,
            start_date TEXT,
            end_date TEXT,
            act_date TEXT,
            copies TEXT NOT NULL,
            additional_info TEXT NOT NULL,
            manual_appendices TEXT NOT NULL,
            note TEXT NOT NULL,
            status INTEGER NOT NULL,
            marked_for_generation INTEGER NOT NULL,
            updated_at TEXT NOT NULL,
            version INTEGER NOT NULL DEFAULT 1
        );

        CREATE TABLE act_signatory (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            role INTEGER NOT NULL,
            assignment_id TEXT NOT NULL REFERENCES person_assignment(id),
            PRIMARY KEY (act_id, role)
        );

        CREATE TABLE act_material (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            material_id TEXT NOT NULL REFERENCES material(id),
            sort_order INTEGER NOT NULL,
            PRIMARY KEY (act_id, material_id)
        );

        CREATE TABLE act_material_excluded_document (
            act_id TEXT NOT NULL,
            material_id TEXT NOT NULL,
            document_id TEXT NOT NULL REFERENCES material_document(id) ON DELETE CASCADE,
            PRIMARY KEY (act_id, document_id),
            FOREIGN KEY (act_id, material_id) REFERENCES act_material(act_id, material_id) ON DELETE CASCADE
        );

        CREATE TABLE act_supporting_document (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            document_id TEXT NOT NULL REFERENCES supporting_document(id),
            sort_order INTEGER NOT NULL,
            PRIMARY KEY (act_id, document_id)
        );

        CREATE TABLE act_design_document (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            design_document_id TEXT NOT NULL REFERENCES design_document(id),
            sort_order INTEGER NOT NULL,
            PRIMARY KEY (act_id, design_document_id)
        );

        CREATE TABLE act_normative_ref (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL,
            normative_document_id TEXT REFERENCES normative_document(id),
            text TEXT NOT NULL,
            PRIMARY KEY (act_id, sort_order)
        );

        CREATE TABLE generated_artifact (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            act_id TEXT REFERENCES act(id) ON DELETE SET NULL,
            document_kind TEXT NOT NULL,
            output_path TEXT NOT NULL,
            generated_at TEXT NOT NULL,
            template_name TEXT NOT NULL,
            template_version TEXT NOT NULL,
            input_hash TEXT NOT NULL,
            output_hash TEXT NOT NULL
        );

        CREATE INDEX ix_act_sort ON act(object_id, sort_order);
        CREATE INDEX ix_generated_artifact_act ON generated_artifact(act_id, generated_at);
        """,

        // 2 — Фаза 1D (рабочий контур АОСР).
        // Материалы: карточки живут в общей библиотеке DocSet; здесь — материалы объекта (object_material) со своими
        // названиями и объектными документами, а таблицы material / material_document (общие документы) — снимок
        // используемых карточек библиотеки для переносимости и воспроизводимости объекта.
        // Акт: явный выбор документов материала, название для акта, назначение РД (п. 2 / п. 6). Файлы и примечания.
        """
        ALTER TABLE material ADD COLUMN brand TEXT NOT NULL DEFAULT '';
        ALTER TABLE material ADD COLUMN manufacturer TEXT NOT NULL DEFAULT '';
        ALTER TABLE material ADD COLUMN unit TEXT NOT NULL DEFAULT '';
        ALTER TABLE material ADD COLUMN note TEXT NOT NULL DEFAULT '';
        ALTER TABLE material ADD COLUMN is_archived INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE material_document ADD COLUMN object_material_id TEXT;
        ALTER TABLE material_document ADD COLUMN file_path TEXT;
        ALTER TABLE material_document ADD COLUMN file_hash TEXT;
        ALTER TABLE material_document ADD COLUMN note TEXT NOT NULL DEFAULT '';
        ALTER TABLE supporting_document ADD COLUMN file_path TEXT;
        ALTER TABLE supporting_document ADD COLUMN note TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN file_path TEXT;
        ALTER TABLE design_document ADD COLUMN note TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN sort_order INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE act_design_document ADD COLUMN in_point2 INTEGER NOT NULL DEFAULT 1;
        ALTER TABLE act_design_document ADD COLUMN in_point6 INTEGER NOT NULL DEFAULT 1;
        ALTER TABLE generated_artifact ADD COLUMN status TEXT NOT NULL DEFAULT 'OK';
        UPDATE design_document SET sort_order = COALESCE(legacy_id, 0);

        CREATE TABLE object_material (
            id TEXT PRIMARY KEY,
            material_id TEXT NOT NULL,
            legacy_id INTEGER,
            display_name TEXT NOT NULL,
            note TEXT NOT NULL,
            sort_order INTEGER NOT NULL
        );
        INSERT INTO object_material SELECT id, id, legacy_id, '', '', COALESCE(legacy_id, 0) FROM material;

        CREATE TABLE act_material_new (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            object_material_id TEXT NOT NULL REFERENCES object_material(id),
            sort_order INTEGER NOT NULL,
            display_name_override TEXT NOT NULL DEFAULT '',
            PRIMARY KEY (act_id, object_material_id)
        );
        INSERT INTO act_material_new (act_id, object_material_id, sort_order) SELECT act_id, material_id, sort_order FROM act_material;

        CREATE TEMP TABLE selected_document AS
        SELECT am.act_id, am.material_id AS object_material_id, md.id AS document_id
        FROM act_material am JOIN material_document md ON md.material_id = am.material_id
        WHERE NOT EXISTS (SELECT 1 FROM act_material_excluded_document x WHERE x.act_id = am.act_id AND x.document_id = md.id);

        DROP TABLE act_material_excluded_document;
        DROP TABLE act_material;
        ALTER TABLE act_material_new RENAME TO act_material;

        CREATE TABLE act_material_document (
            act_id TEXT NOT NULL,
            object_material_id TEXT NOT NULL,
            document_id TEXT NOT NULL REFERENCES material_document(id) ON DELETE CASCADE,
            PRIMARY KEY (act_id, document_id),
            FOREIGN KEY (act_id, object_material_id) REFERENCES act_material(act_id, object_material_id) ON DELETE CASCADE
        );
        INSERT INTO act_material_document SELECT act_id, object_material_id, document_id FROM selected_document;
        DROP TABLE selected_document;

        -- НТД — общая библиотека (другая БД): ссылка акта — Id + текст-снимок, без внешнего ключа.
        CREATE TABLE act_normative_ref_new (
            act_id TEXT NOT NULL REFERENCES act(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL,
            normative_document_id TEXT,
            text TEXT NOT NULL,
            PRIMARY KEY (act_id, sort_order)
        );
        INSERT INTO act_normative_ref_new SELECT act_id, sort_order, normative_document_id, text FROM act_normative_ref;
        DROP TABLE act_normative_ref;
        ALTER TABLE act_normative_ref_new RENAME TO act_normative_ref;
        """,

        // Стабилизация 1D: текущая организация/должность человека (снимок) и редакции РД (шифр, ревизия, дата, замена).
        """
        ALTER TABLE person ADD COLUMN current_organization_id TEXT;
        ALTER TABLE person ADD COLUMN current_position TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN code TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN revision TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN issue_date TEXT NOT NULL DEFAULT '';
        ALTER TABLE design_document ADD COLUMN superseded_by TEXT;
        """,

        // 1D, второй пакет: отметка «Требует внимания» у документов материала; общие документы карточки, исключённые
        // на объекте (список Id через запятую; пусто — используются все).
        """
        ALTER TABLE material_document ADD COLUMN needs_attention INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE material_document ADD COLUMN attention_note TEXT NOT NULL DEFAULT '';
        ALTER TABLE object_material ADD COLUMN excluded_documents TEXT NOT NULL DEFAULT '';
        """,
        """
        ALTER TABLE object_material ADD COLUMN ready_for_aosr INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE object_material ADD COLUMN needs_attention INTEGER NOT NULL DEFAULT 0;
        """,
        // Документ объекта принадлежит ObjectMaterial и не требует карточку общей библиотеки.
        """
        CREATE TABLE material_document_new (
            id TEXT PRIMARY KEY,
            material_id TEXT REFERENCES material(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL,
            kind TEXT NOT NULL,
            number TEXT NOT NULL,
            date_text TEXT NOT NULL,
            sheet_count INTEGER,
            issuer TEXT NOT NULL,
            object_material_id TEXT,
            file_path TEXT,
            file_hash TEXT,
            note TEXT NOT NULL DEFAULT '',
            needs_attention INTEGER NOT NULL DEFAULT 0,
            attention_note TEXT NOT NULL DEFAULT '',
            CHECK (material_id IS NOT NULL OR object_material_id IS NOT NULL)
        );
        INSERT INTO material_document_new
            SELECT id, CASE WHEN object_material_id IS NULL THEN material_id ELSE NULL END,
                   sort_order, kind, number, date_text, sheet_count, issuer, object_material_id,
                   file_path, file_hash, note, needs_attention, attention_note FROM material_document;
        DROP TABLE material_document;
        ALTER TABLE material_document_new RENAME TO material_document;
        """,
        """
        ALTER TABLE person_assignment ADD COLUMN person_name_snapshot TEXT;
        ALTER TABLE person_assignment ADD COLUMN person_nrs_snapshot TEXT;
        ALTER TABLE person_assignment ADD COLUMN organization_name_snapshot TEXT;
        """,
        """
        ALTER TABLE organization ADD COLUMN object_only INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE person ADD COLUMN object_only INTEGER NOT NULL DEFAULT 0;
        """,
        """
        ALTER TABLE object_site ADD COLUMN customer_snapshot TEXT;
        ALTER TABLE object_site ADD COLUMN general_contractor_snapshot TEXT;
        ALTER TABLE object_site ADD COLUMN designer_snapshot TEXT;
        """,
        """
        ALTER TABLE object_material ADD COLUMN local_category TEXT NOT NULL DEFAULT '';
        ALTER TABLE object_material ADD COLUMN local_brand TEXT NOT NULL DEFAULT '';
        ALTER TABLE object_material ADD COLUMN local_manufacturer TEXT NOT NULL DEFAULT '';
        ALTER TABLE object_material ADD COLUMN local_unit TEXT NOT NULL DEFAULT '';
        ALTER TABLE object_material ADD COLUMN legacy_metadata_json TEXT NOT NULL DEFAULT '';
        """,
        """
        ALTER TABLE supporting_document ADD COLUMN file_hash TEXT;
        ALTER TABLE design_document ADD COLUMN file_hash TEXT;
        """,
        """
        CREATE TABLE storage_format(version INTEGER NOT NULL);
        INSERT INTO storage_format VALUES (1);
        CREATE TABLE object_material_snapshot(object_material_id TEXT PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE act_input_version(id TEXT PRIMARY KEY, act_id TEXT NOT NULL, json TEXT NOT NULL);
        CREATE TABLE act_input_current(act_id TEXT PRIMARY KEY, version_id TEXT NOT NULL REFERENCES act_input_version(id));
        CREATE TABLE deleted_item(id TEXT PRIMARY KEY, json TEXT NOT NULL, restored INTEGER NOT NULL DEFAULT 0);
        """,
        "ALTER TABLE material_document ADD COLUMN dates_json TEXT;",
        SaveReceipts.Migration,
        """
        ALTER TABLE act ADD COLUMN created_at TEXT NOT NULL DEFAULT '';
        UPDATE act SET created_at = updated_at WHERE created_at = '';
        ALTER TABLE act ADD COLUMN lifecycle_json TEXT;
        """,
    ];

    internal static void CheckDatabasePaths(string path)
    {
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            if (DocSet.Application.Objects.StoragePath.HasLink(path + suffix) || Library.StorageHandles.IsLinkedFile(path + suffix))
                throw new InvalidOperationException("Путь к БД содержит файловую ссылку");
        }
    }

    internal static SqliteConnection OpenCompatible(string path, IReadOnlyList<string> steps, string kind, out bool created)
    {
        path = Path.GetFullPath(path);
        CheckDatabasePaths(path);
        created = !File.Exists(path);
        if (!created)
            RequireCurrent(path, steps.Count, kind);

        long startedAt = Stopwatch.GetTimestamp();
        int delayMs = 25;
        while (true)
        {
            var connection = Sql.OpenConnection(path);
            try
            {
                int version;
                try
                {
                    version = GetVersion(connection);
                }
                catch (SqliteException error) when (!created &&
                    IsTransientWindowsShmTeardownError(error, path) &&
                    Stopwatch.GetElapsedTime(startedAt) < TimeSpan.FromSeconds(3))
                {
                    connection.Dispose();
                    Thread.Sleep(delayMs);
                    delayMs = Math.Min(delayMs * 2, 200);
                    continue;
                }

                if (created && version == 0 && Convert.ToInt64(Scalar(connection, "SELECT count(*) FROM sqlite_schema")) == 0)
                    Upgrade(connection, steps, kind);
                else
                {
                    created = false;
                    RequireVersion(path, version, steps.Count, kind);
                    Execute(connection, "PRAGMA foreign_keys = ON");
                }
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }

    // На Windows после аварийного завершения процесса ядро может ещё освобождать memory-mapped секцию файла -shm.
    // При первом открытии существующей WAL-БД SQLite пытается усечь/переоткрыть -shm (SetEndOfFile -> ERROR_USER_MAPPED_FILE -> SQLITE_IOERR_TRUNCATE).
    // Повтор строго ограничен этими расширенными кодами -shm и только при фактическом наличии файла -shm.
    internal static bool IsTransientWindowsShmTeardownError(SqliteException error, string databasePath)
    {
        if (!OperatingSystem.IsWindows() || error.SqliteErrorCode != 10)
            return false;

        const int ioErrTruncate = 1546; // SQLITE_IOERR_TRUNCATE (10 | 6 << 8)
        const int ioErrShmOpen = 4618;  // SQLITE_IOERR_SHMOPEN  (10 | 18 << 8)
        const int ioErrShmSize = 4874;  // SQLITE_IOERR_SHMSIZE  (10 | 19 << 8)
        const int ioErrShmLock = 5130;  // SQLITE_IOERR_SHMLOCK  (10 | 20 << 8)
        const int ioErrShmMap = 5386;   // SQLITE_IOERR_SHMMAP   (10 | 21 << 8)

        return error.SqliteExtendedErrorCode is ioErrTruncate or ioErrShmOpen or ioErrShmSize or ioErrShmLock or ioErrShmMap
            && File.Exists(databasePath + "-shm");
    }

    public static int CurrentVersion => Steps.Count;

    internal static void RequireCurrent(string path, int current, string kind)
        => RequireVersion(path, ReadVersionWithoutChanges(path), current, kind);

    private static void RequireVersion(string path, int version, int current, string kind)
    {
        if (version == current) return;
        string procedure = version > 0 && version < current
            ? "Для миграции подготовьте отдельную копию рабочей области."
            : "Проверьте файл в совместимой версии DocSet.";
        throw new InvalidOperationException($"Несовместимая схема БД {kind}: {version}, требуется {current}. {procedure}\n{path}");
    }

    private static int ReadVersionWithoutChanges(string path)
    {
        // Чтение заголовка не создаёт WAL/SHM рядом с исходной БД.
        using var database = StorageHandles.OpenRead(path, allowWriter: true);
        using var wal = OpenJournal(path + "-wal");
        using var journal = OpenJournal(path + "-journal");
        if (wal is not { Length: > 0 } && journal is not { Length: > 0 })
        {
            Span<byte> header = stackalloc byte[100];
            if (database.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
                !header[..16].SequenceEqual("SQLite format 3\0"u8))
                throw new InvalidOperationException($"Некорректный заголовок БД DocSet: {path}");
            return BinaryPrimitives.ReadInt32BigEndian(header[60..64]);
        }

        // Незавершённый журнал может содержать актуальную версию схемы. SQLite читает его на копии.
        string folder = Directory.CreateTempSubdirectory("docset-schema-").FullName;
        try
        {
            string copy = Path.Combine(folder, Path.GetFileName(path));
            Copy(database, copy);
            if (wal is not null) Copy(wal, copy + "-wal");
            if (journal is not null) Copy(journal, copy + "-journal");
            Verify(database, copy);
            if (wal is not null) Verify(wal, copy + "-wal");
            if (journal is not null) Verify(journal, copy + "-journal");
            using var connection = Sql.OpenConnection(copy);
            return GetVersion(connection);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static void Copy(Stream source, string target)
        {
            using var output = File.Create(target);
            source.CopyTo(output);
        }

        static void Verify(Stream source, string target)
        {
            using var copy = File.OpenRead(target);
            source.Position = 0;
            if (!SHA256.HashData(source).SequenceEqual(SHA256.HashData(copy)))
                throw new IOException("Исходная БД изменилась во время проверки. Повторите операцию.");
        }

        static FileStream? OpenJournal(string journalPath)
            => File.Exists(journalPath) ? StorageHandles.OpenRead(journalPath, allowWriter: true) : null;
    }

    /// <summary>Открыть/создать БД: режим журнала, внешние ключи, недостающие шаги схемы.</summary>
    public static void Upgrade(SqliteConnection connection) => Upgrade(connection, Steps, "объекта");

    /// <summary>Применить недостающие шаги схемы (общий механизм для БД объекта и общего справочника).</summary>
    public static void Upgrade(SqliteConnection connection, IReadOnlyList<string> steps, string what)
    {
        Execute(connection, "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;");
        int version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);
        if (version > steps.Count)
        {
            throw new InvalidOperationException($"БД {what} создана более новой версией DocSet (схема {version}, поддерживается до {steps.Count})");
        }

        for (int step = version; step < steps.Count; step++)
        {
            // Шаги с ALTER/DROP: внешние ключи на время шага выключаются (PRAGMA вне транзакции), затем проверяются.
            Execute(connection, "PRAGMA foreign_keys = OFF;");
            using (var tx = connection.BeginTransaction())
            {
                // После получения блокировки другой процесс уже мог выполнить этот шаг.
                if (Convert.ToInt32(Scalar(connection, "PRAGMA user_version", tx)) == step)
                {
                    Execute(connection, steps[step], tx);
                    Execute(connection, $"PRAGMA user_version = {step + 1}", tx);
                }
                tx.Commit();
            }

            Execute(connection, "PRAGMA foreign_keys = ON;");
        }
    }

    public static int GetVersion(SqliteConnection connection)
        => Convert.ToInt32(Scalar(connection, "PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
