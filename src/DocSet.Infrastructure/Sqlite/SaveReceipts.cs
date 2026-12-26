using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Sqlite;

internal static class SaveReceipts
{
    internal const string Migration = """
        CREATE TABLE save_revision (value INTEGER NOT NULL);
        INSERT INTO save_revision VALUES (0);
        CREATE TABLE applied_operation (id TEXT PRIMARY KEY, revision INTEGER NOT NULL);
        """;

    internal static long Revision(SqliteConnection connection) =>
        connection.Query("SELECT value FROM save_revision", r => r.GetInt64(0)).Single();

    internal static long? AppliedAt(SqliteConnection connection, Guid id) => connection.Query(
        "SELECT revision FROM applied_operation WHERE id=$id", r => (long?)r.GetInt64(0), ("$id", S(id))).SingleOrDefault();

    internal static void Advance(SqliteConnection connection, SqliteTransaction tx) =>
        connection.Exec(tx, "UPDATE save_revision SET value=value+1");

    internal static void Record(SqliteConnection connection, SqliteTransaction tx, Guid id) =>
        connection.Exec(tx, "INSERT INTO applied_operation SELECT $id,value FROM save_revision", ("$id", S(id)));
}
