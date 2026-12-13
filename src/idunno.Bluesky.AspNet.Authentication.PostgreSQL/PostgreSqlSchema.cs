// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;

using Npgsql;

namespace idunno.Bluesky.AspNet.Authentication.PostgreSQL;

/// <summary>
/// Creates the schema initializers which bring the PostgreSQL stores' database up to the schema version they require.
/// </summary>
internal static class PostgreSqlSchema
{
    private const string MigrationResourcePrefix = "idunno.Bluesky.AspNet.Authentication.PostgreSQL.Migrations.";

    private static readonly Lazy<IReadOnlyList<SchemaMigration>> s_migrations =
        new(() => SchemaMigration.Load(typeof(PostgreSqlSchema).Assembly, MigrationResourcePrefix));

    /// <summary>
    /// Creates an initializer for one of the package's stores.
    /// </summary>
    /// <returns>An initializer which applies any of the package's migrations the database is missing.</returns>
    internal static StoreSchemaInitializer Create() =>
        new(
            providerName: "PostgreSQL",
            packageId: "idunno.Bluesky.AspNet.Authentication.PostgreSQL",
            migrations: s_migrations.Value,
            identifierQuote: '"',
            findMissingTables: FindMissingTables);

    /// <summary>
    /// Returns which of <paramref name="tables"/> cannot be resolved through the connection's search path.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The stores use unqualified table names, so a table counts as present only when <c>to_regclass</c> resolves it the same
    ///   way the stores' own statements will.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<string>> FindMissingTables(
        DbConnection connection,
        IReadOnlyList<string> tables,
        CancellationToken cancellationToken)
    {
        List<string> missing = [];

        using NpgsqlCommand command = ((NpgsqlConnection)connection).CreateCommand();
        command.CommandText = """
            SELECT "name"
            FROM unnest(@tables) AS "name"
            WHERE to_regclass(quote_ident("name")) IS NULL;
            """;
        command.Parameters.Add(new NpgsqlParameter<string[]>("tables", [.. tables]));

        using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            missing.Add(reader.GetString(0));
        }

        return missing;
    }
}
