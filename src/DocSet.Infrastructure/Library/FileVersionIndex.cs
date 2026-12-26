using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Library;

internal sealed class FileVersionIndex : IDisposable
{
    private readonly SqliteConnection db;
    internal const string Name = "storage.docset";
    internal static int CurrentVersion => Schema.Length;
    private static readonly string[] Schema = ["""
        CREATE TABLE store(id TEXT PRIMARY KEY);
        INSERT INTO store VALUES (lower(hex(randomblob(16))));
        CREATE TABLE file_record(id TEXT PRIMARY KEY, context TEXT NOT NULL, document_id TEXT NOT NULL, UNIQUE(context, document_id));
        CREATE TABLE file_version(id TEXT PRIMARY KEY, record_id TEXT NOT NULL REFERENCES file_record(id), hash TEXT NOT NULL,
            length INTEGER NOT NULL, name TEXT NOT NULL, created TEXT NOT NULL);
        CREATE TABLE file_location(version_id TEXT PRIMARY KEY REFERENCES file_version(id), path TEXT NOT NULL);
        CREATE TABLE document_file_link(context TEXT NOT NULL, document_id TEXT NOT NULL, version_id TEXT NOT NULL REFERENCES file_version(id),
            role TEXT NOT NULL, ordinal INTEGER NOT NULL, PRIMARY KEY(context, document_id));
        CREATE TRIGGER immutable_version_update BEFORE UPDATE ON file_version BEGIN SELECT RAISE(ABORT, 'Immutable file version'); END;
        CREATE TRIGGER immutable_version_delete BEFORE DELETE ON file_version BEGIN SELECT RAISE(ABORT, 'Immutable file version'); END;
        """];

    public FileVersionIndex(string root, bool readOnly = false)
    {
        string path = StoragePath.Require(root, Name);
        if (!readOnly)
        {
            db = SqliteSchema.OpenCompatible(path, Schema, "версий файлов", out _);
            return;
        }
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        try
        {
            db.Open();
            if (SqliteSchema.GetVersion(db) != Schema.Length)
                throw new InvalidDataException("Версия файлового индекса несовместима с читаемыми папками.");
        }
        catch { db.Dispose(); throw; }
    }

    public FileVersion Register(string context, Guid documentId, StoredFile file, long length, string name, bool bind)
    {
        using var tx = db.BeginTransaction();
        var recordId = StableGuid.From(context + "\n" + documentId);
        db.Exec(tx, "INSERT OR IGNORE INTO file_record VALUES ($id,$context,$doc)", ("$id", S(recordId)), ("$context", context), ("$doc", S(documentId)));
        var prior = db.Query("SELECT v.id,v.record_id,v.hash,v.length,v.name,v.created FROM file_version v JOIN document_file_link l ON l.version_id=v.id JOIN file_location p ON p.version_id=v.id WHERE l.context=$c AND l.document_id=$d AND p.path=$path",
            ReadVersion, ("$c", context), ("$d", S(documentId)), ("$path", file.RelativePath)).SingleOrDefault();
        if (prior is not null && prior.Sha256 == file.Hash && prior.OriginalName == name) { tx.Commit(); return prior; }
        var version = new FileVersion(Guid.NewGuid(), recordId, file.Hash, length, name, DateTimeOffset.UtcNow);
        db.Exec(tx, "INSERT INTO file_version VALUES ($id,$record,$hash,$length,$name,$at)", ("$id", S(version.Id)), ("$record", S(recordId)),
            ("$hash", file.Hash), ("$length", length), ("$name", name), ("$at", version.CreatedAt.ToString("O")));
        db.Exec(tx, "INSERT INTO file_location VALUES ($id,$path)", ("$id", S(version.Id)), ("$path", file.RelativePath));
        if (bind)
            db.Exec(tx, "INSERT OR REPLACE INTO document_file_link VALUES ($c,$d,$v,'attachment',0)", ("$c", context), ("$d", S(documentId)), ("$v", S(version.Id)));
        tx.Commit();
        return version;
    }

    public FileInventory Read()
    {
        var store = db.Query("SELECT id FROM store", r => G(r, 0)).Single();
        return new(store,
            db.Query("SELECT id,context,document_id FROM file_record", r => new FileRecord(G(r, 0), r.GetString(1), G(r, 2))),
            db.Query("SELECT id,record_id,hash,length,name,created FROM file_version", ReadVersion),
            db.Query("SELECT version_id,path FROM file_location", r => new FileLocation(store, G(r, 0), r.GetString(1))),
            db.Query("SELECT context,document_id,version_id,role,ordinal FROM document_file_link", r => new DocumentFileLink(r.GetString(0), G(r, 1), G(r, 2), r.GetString(3), r.GetInt32(4))));
    }

    public void Replicate(string context, Guid documentId, string relativePath, FileVersion source)
    {
        using var tx = db.BeginTransaction();
        var recordId = StableGuid.From(context + "\n" + documentId);
        var version = source with { FileRecordId = recordId };
        var existing = db.Query("SELECT id,record_id,hash,length,name,created FROM file_version WHERE id=$id",
            ReadVersion, ("$id", S(version.Id))).SingleOrDefault();
        if (existing is not null)
        {
            var path = db.Query("SELECT path FROM file_location WHERE version_id=$id", row => row.GetString(0),
                ("$id", S(version.Id))).SingleOrDefault();
            if (existing != version || path is null ||
                !string.Equals(path.Replace('\\', '/'), relativePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("В хранилище есть другая версия с тем же FileVersionId.");
        }
        else
        {
            db.Exec(tx, "INSERT OR IGNORE INTO file_record VALUES ($id,$context,$doc)", ("$id", S(recordId)), ("$context", context), ("$doc", S(documentId)));
            db.Exec(tx, "INSERT INTO file_version VALUES ($id,$record,$hash,$length,$name,$at)",
                ("$id", S(version.Id)), ("$record", S(recordId)), ("$hash", version.Sha256), ("$length", version.Length),
                ("$name", version.OriginalName), ("$at", version.CreatedAt.ToString("O")));
            db.Exec(tx, "INSERT INTO file_location VALUES ($id,$path)", ("$id", S(version.Id)), ("$path", relativePath));
        }
        tx.Commit();
    }

    public void Bind(string context, Guid documentId, Guid? versionId)
    {
        using var tx = db.BeginTransaction();
        if (versionId is { } version && !db.Query("SELECT v.id FROM file_version v JOIN file_record r ON r.id=v.record_id WHERE v.id=$v AND r.context=$c AND r.document_id=$d", r => G(r, 0),
            ("$v", S(version)), ("$c", context), ("$d", S(documentId))).Any()) throw new InvalidOperationException("Версия не принадлежит документу");
        db.Exec(tx, "DELETE FROM document_file_link WHERE context=$c AND document_id=$d", ("$c", context), ("$d", S(documentId)));
        if (versionId is { } id) db.Exec(tx, "INSERT INTO document_file_link VALUES ($c,$d,$v,'attachment',0)", ("$c", context), ("$d", S(documentId)), ("$v", S(id)));
        tx.Commit();
    }

    private static FileVersion ReadVersion(SqliteDataReader r) => new(G(r, 0), G(r, 1), r.GetString(2), r.GetInt64(3), r.GetString(4), DateTimeOffset.Parse(r.GetString(5), Inv));
    public void Dispose() => db.Dispose();
}
