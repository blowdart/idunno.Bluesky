// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Data.Sqlite;

namespace idunno.Bluesky.AspNet.Authentication.SQLite.Test;

/// <summary>
/// Creates a SQLite database in a temporary file, provisioned with the schema the package ships.
/// </summary>
/// <remarks>
/// <para>
///   A file is used rather than an in memory database because each connection to <c>:memory:</c> gets its own database,
///   and the store opens a connection per operation.
/// </para>
/// </remarks>
public sealed class TemporarySqliteDatabase : IDisposable
{
    private readonly string _path;

    /// <summary>
    /// Creates a temporary database file.
    /// </summary>
    /// <param name="applySchema">Whether to apply the packaged schema; when <see langword="false"/> the database is empty.</param>
    public TemporarySqliteDatabase(bool applySchema = true)
    {
        _path = Path.Combine(Path.GetTempPath(), $"idunno-bluesky-sqlite-test-{Guid.NewGuid():N}.db");

        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _path
        }.ConnectionString;

        ReadOnlyConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadOnly
        }.ConnectionString;

        if (applySchema)
        {
            Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.sql")));
        }
        else
        {
            // A zero length file is a valid, empty, SQLite database, which a read only connection can open.
            File.WriteAllBytes(_path, []);
        }
    }

    public string ConnectionString { get; }

    /// <summary>
    /// Gets a connection string which opens the database read only, as an account without permission to change the schema would.
    /// </summary>
    public string ReadOnlyConnectionString { get; }

    /// <summary>
    /// Runs <paramref name="sql"/> against the database with a read write connection.
    /// </summary>
    public void Execute(string sql)
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the names of the tables in the database.
    /// </summary>
    public IReadOnlyList<string> Tables()
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT \"name\" FROM \"sqlite_master\" WHERE \"type\" = 'table';";

        List<string> tables = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>
    /// Returns the schema versions recorded in the database, in order.
    /// </summary>
    public IReadOnlyList<long> SchemaVersions()
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT \"Version\" FROM \"idunno_bluesky_schema_migrations\" ORDER BY \"Version\";";

        List<long> versions = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            versions.Add(reader.GetInt64(0));
        }

        return versions;
    }

    /// <summary>
    /// Returns the names of the indexes on <paramref name="table"/>.
    /// </summary>
    public IReadOnlyList<string> Indexes(string table)
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT \"name\" FROM \"sqlite_master\" WHERE \"type\" = 'index' AND \"tbl_name\" = @table AND \"sql\" IS NOT NULL;";
        command.Parameters.AddWithValue("@table", table);

        List<string> indexes = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            indexes.Add(reader.GetString(0));
        }

        return indexes;
    }

    /// <summary>
    /// Counts the rows in <paramref name="table"/>, including any which have expired.
    /// </summary>
    public long CountRows(string table)
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";

        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Marks every row in <paramref name="table"/> as expired.
    /// </summary>
    public void ExpireRows(string table)
    {
        using SqliteConnection connection = new(ConnectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"UPDATE \"{table}\" SET \"ExpiresAtUtcTicks\" = @expiresAtUtcTicks;";
        command.Parameters.AddWithValue("@expiresAtUtcTicks", DateTime.MinValue.Ticks);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        // Clear only this database's pools. Tests run in parallel, and clearing every pool in the process can dispose a
        // native connection handle another test is about to use.
        foreach (string connectionString in (string[])[ConnectionString, ReadOnlyConnectionString])
        {
            using SqliteConnection connection = new(connectionString);
            SqliteConnection.ClearPool(connection);
        }

        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
            // A leftover file in the temporary directory is not worth failing a test run over.
        }
    }
}
