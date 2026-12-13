// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;

using MySqlConnector;

namespace idunno.Bluesky.AspNet.Authentication.MySQL;

/// <summary>
/// Creates the schema initializers which bring the MySQL stores' database up to the schema version they require.
/// </summary>
internal static class MySqlSchema
{
    private const string MigrationResourcePrefix = "idunno.Bluesky.AspNet.Authentication.MySQL.Migrations.";

    private static readonly Lazy<IReadOnlyList<SchemaMigration>> s_migrations =
        new(() => SchemaMigration.Load(typeof(MySqlSchema).Assembly, MigrationResourcePrefix));

    /// <summary>
    /// Creates an initializer for one of the package's stores.
    /// </summary>
    /// <returns>An initializer which applies any of the package's migrations the database is missing.</returns>
    internal static StoreSchemaInitializer Create() =>
        new(
            providerName: "MySQL",
            packageId: "idunno.Bluesky.AspNet.Authentication.MySQL",
            migrations: s_migrations.Value,
            identifierQuote: '`',
            findMissingTables: FindMissingTables);

    /// <summary>
    /// Returns which of <paramref name="tables"/> are not in the connection's current database.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   <c>information_schema</c> lists only the tables the account has some privilege on, which is every table the stores use
    ///   when the account is able to use them at all.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<string>> FindMissingTables(
        DbConnection connection,
        IReadOnlyList<string> tables,
        CancellationToken cancellationToken)
    {
        List<string> present = [];

        using (MySqlCommand command = ((MySqlConnection)connection).CreateCommand())
        {
            command.CommandText = """
                SELECT `TABLE_NAME`
                FROM `information_schema`.`TABLES`
                WHERE `TABLE_SCHEMA` = DATABASE();
                """;

            using MySqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                present.Add(reader.GetString(0));
            }
        }

        return [.. tables.Where(table => !present.Contains(table, StringComparer.OrdinalIgnoreCase))];
    }
}
