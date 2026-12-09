using Microsoft.Data.Sqlite;

namespace Web.Data;

public sealed class SqliteConnectionFactory(IConfiguration configuration, IWebHostEnvironment environment)
{
    public string GetDatabasePath() => Path.GetFullPath(
        configuration["Database:Path"] ?? "App_Data/dispatch.db", environment.ContentRootPath);

    public SqliteConnection Open()
    {
        var path = GetDatabasePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return OpenConnection(path, SqliteOpenMode.ReadWriteCreate);
    }

    public SqliteConnection OpenReadOnly()
    {
        var path = GetDatabasePath();
        if (!File.Exists(path))
            throw new FileNotFoundException("Dispatch database was not found.");
        return OpenConnection(path, SqliteOpenMode.ReadOnly);
    }

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal static class Sql
{
    internal static SqliteCommand Command(this SqliteConnection connection, string sql,
        SqliteTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    internal static int Execute(this SqliteConnection connection, string sql,
        SqliteTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.Command(sql, transaction, parameters);
        return command.ExecuteNonQuery();
    }

    internal static List<T> Query<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> map,
        SqliteTransaction? transaction = null, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.Command(sql, transaction, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(map(reader));
        return rows;
    }

    internal static long Insert(this SqliteConnection connection, string sql, SqliteTransaction transaction,
        params (string Name, object? Value)[] parameters)
    {
        connection.Execute(sql, transaction, parameters);
        using var command = connection.Command("SELECT last_insert_rowid()", transaction);
        return (long)command.ExecuteScalar()!;
    }

    internal static string Timestamp(DateTime value) => value.ToUniversalTime().ToString("O");
    internal static DateTime ReadTime(string value) =>
        DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
    internal static DateTime Hour(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerHour));
}
