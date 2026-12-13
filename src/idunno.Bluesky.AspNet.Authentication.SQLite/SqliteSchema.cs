// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;

namespace idunno.Bluesky.AspNet.Authentication.SQLite;

/// <summary>
/// Creates the schema initializers which bring the SQLite stores' database up to the schema version they require.
/// </summary>
internal static class SqliteSchema
{
    private const string MigrationResourcePrefix = "idunno.Bluesky.AspNet.Authentication.SQLite.Migrations.";

    private static readonly Lazy<IReadOnlyList<SchemaMigration>> s_migrations =
        new(() => SchemaMigration.Load(typeof(SqliteSchema).Assembly, MigrationResourcePrefix));

    /// <summary>
    /// Creates an initializer for one of the package's stores.
    /// </summary>
    /// <returns>An initializer which applies any of the package's migrations the database is missing.</returns>
    internal static StoreSchemaInitializer Create() => Create(s_migrations.Value);

    /// <summary>
    /// Creates an initializer which applies <paramref name="migrations"/> rather than the package's own.
    /// </summary>
    /// <param name="migrations">The migrations, numbered contiguously from 1, in version order.</param>
    /// <returns>An initializer which applies any of <paramref name="migrations"/> the database is missing.</returns>
    internal static StoreSchemaInitializer Create(IReadOnlyList<SchemaMigration> migrations) =>
        new(
            providerName: "SQLite",
            packageId: "idunno.Bluesky.AspNet.Authentication.SQLite",
            migrations: migrations,
            identifierQuote: '"',
            findMissingTables: FindMissingTables);

    private static async Task<IReadOnlyList<string>> FindMissingTables(
        DbConnection connection,
        IReadOnlyList<string> tables,
        CancellationToken cancellationToken)
    {
        List<string> present = [];

        using (DbCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT \"name\" FROM \"sqlite_master\" WHERE \"type\" = 'table';";

            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                present.Add(reader.GetString(0));
            }
        }

        return [.. tables.Where(table => !present.Contains(table, StringComparer.OrdinalIgnoreCase))];
    }
}
