using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DocSet.Infrastructure.Sqlite;

/// <summary>Мелкие помощники SQL без ORM (параметры, чтение, преобразования типов).</summary>
internal static class Sql
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static SqliteConnection OpenConnection(string path)
    {
        // Pooling=False: после Dispose файл БД сразу свободен (копирование, удаление, перезапуск).
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 10,
        }.ToString());
        connection.Open();
        return connection;
    }

    public static void Exec(this SqliteConnection connection, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        cmd.ExecuteNonQuery();
    }

    public static List<T> Query<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read())
        {
            list.Add(map(r));
        }

        return list;
    }

    public static string? S(Guid? id) => id?.ToString("D");

    public static string? D(DateOnly? d) => d?.ToString("yyyy-MM-dd", Inv);

    public static Guid G(SqliteDataReader r, int i) => Guid.Parse(r.GetString(i));

    public static Guid? NG(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Guid.Parse(r.GetString(i));

    public static int? NI(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    public static string? NS(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    public static DateOnly? ND(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : DateOnly.ParseExact(r.GetString(i), "yyyy-MM-dd", Inv);

    /// <summary>Параметры IN (...) для списка Id.</summary>
    public static string InList(IEnumerable<Guid> ids) => string.Join(",", ids.Select(id => "'" + id.ToString("D") + "'"));
}
