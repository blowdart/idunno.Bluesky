// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Brings a SQL authentication store's database up to the schema version its package requires, by applying the package's numbered migrations.
/// </summary>
/// <remarks>
/// <para>
///   The database records the migrations applied to it in <see cref="VersionTable"/>. Only migrations newer than the database's version
///   are run, so existing tables are changed only when a migration changes them. Each migration runs in its own transaction where the
///   database supports transactional schema changes.
/// </para>
/// <para>
///   A database created before versioning was introduced has no version table. Its version is taken to be the last of the leading
///   migrations whose tables all exist, and that version is recorded without running those migrations again. This matters for
///   least-privilege accounts: PostgreSQL, for example, only lets a table's owner run <c>CREATE INDEX IF NOT EXISTS</c> on it, even when
///   the index exists.
/// </para>
/// <para>
///   Success is remembered for the lifetime of the store, so the version is checked once. Failure is not remembered, so once an operator
///   applies the migrations the next operation succeeds without the application being restarted.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The semaphore's wait handle is never requested, so it holds no unmanaged resources, and the stores which own this initializer are not disposable.")]
internal sealed class StoreSchemaInitializer
{
    /// <summary>
    /// The table which records the migrations applied to a database.
    /// </summary>
    internal const string VersionTable = "idunno_bluesky_schema_migrations";

    private const string UpgradeDocumentation = "https://bluesky.idunno.dev/docs/asp.net.html#upgrading-an-existing-sql-authentication-database";

    private readonly string _providerName;
    private readonly string _packageId;
    private readonly IReadOnlyList<SchemaMigration> _migrations;
    private readonly string _readVersionSql;
    private readonly Func<DbConnection, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> _findMissingTables;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _ready;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoreSchemaInitializer"/> class.
    /// </summary>
    /// <param name="providerName">The database product name shown in log messages and exceptions, for example <c>PostgreSQL</c>.</param>
    /// <param name="packageId">The package that ships the migrations, named in the exception so an operator knows where to find them.</param>
    /// <param name="migrations">The package's migrations, numbered contiguously from 1, in version order.</param>
    /// <param name="identifierQuote">The character the database uses to quote identifiers.</param>
    /// <param name="findMissingTables">A function returning which of the specified tables the connected database does not have.</param>
    internal StoreSchemaInitializer(
        string providerName,
        string packageId,
        IReadOnlyList<SchemaMigration> migrations,
        char identifierQuote,
        Func<DbConnection, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> findMissingTables)
    {
        _providerName = providerName;
        _packageId = packageId;
        _migrations = migrations;
        _readVersionSql = string.Create(
            CultureInfo.InvariantCulture,
            $"SELECT COALESCE(MAX({identifierQuote}Version{identifierQuote}), 0) FROM {identifierQuote}{VersionTable}{identifierQuote}");
        _findMissingTables = findMissingTables;
    }

    /// <summary>
    /// Gets the schema version the store requires, the version of its newest migration.
    /// </summary>
    internal int RequiredVersion => _migrations.Count == 0 ? 0 : _migrations[^1].Version;

    /// <summary>
    /// Ensures the database <paramref name="connection"/> is open against is at <see cref="RequiredVersion"/>, applying any pending migrations.
    /// </summary>
    /// <param name="connection">An open connection to the store's database.</param>
    /// <param name="logger">The store's logger.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="AuthenticationStoreSchemaException">The database is not at the required version, and the pending migrations could not be applied.</exception>
    internal async Task EnsureCreated(DbConnection connection, ILogger logger, CancellationToken cancellationToken)
    {
        if (_ready)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ready)
            {
                return;
            }

            int? recordedVersion = await ReadVersion(connection, cancellationToken).ConfigureAwait(false);
            if (recordedVersion >= RequiredVersion)
            {
                _ready = true;
                return;
            }

            int startingVersion = recordedVersion ?? await DetectUnversionedSchema(connection, cancellationToken).ConfigureAwait(false);
            SchemaMigration? current = null;

            try
            {
                if (recordedVersion is null && startingVersion > 0)
                {
                    await RecordUnversionedSchema(connection, startingVersion, cancellationToken).ConfigureAwait(false);
                }

                foreach (SchemaMigration migration in _migrations.Where(migration => migration.Version > startingVersion))
                {
                    current = migration;
                    await Execute(connection, migration.Sql, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (DbException ex)
            {
                // Another application instance may have applied the migrations at the same moment, which some databases report as a
                // failure of this instance's CREATE TABLE IF NOT EXISTS.
                int databaseVersion = await ReadVersion(connection, cancellationToken).ConfigureAwait(false) ?? startingVersion;
                if (databaseVersion >= RequiredVersion || (current is null && startingVersion >= RequiredVersion))
                {
                    _ready = true;
                    return;
                }

                string step = current is null ? $"record its existing schema version in {VersionTable}" : $"apply migration {current.Name}";
                logger.AuthenticationStoreSchemaMigrationFailed(_providerName, databaseVersion, RequiredVersion, _packageId, ex);
                throw new AuthenticationStoreSchemaException(
                    $"The {_providerName} authentication database is at schema version {databaseVersion}, the application requires version {RequiredVersion}, " +
                    $"and the application could not {step}: {ex.Message} " +
                    $"Run the migrations newer than version {databaseVersion} from the {_packageId} package against the database, " +
                    $"or allow the application's database account to change the schema. See {UpgradeDocumentation}.",
                    databaseVersion,
                    RequiredVersion,
                    ex);
            }

            int migratedVersion = await ReadVersion(connection, cancellationToken).ConfigureAwait(false) ?? 0;
            if (migratedVersion < RequiredVersion)
            {
                logger.AuthenticationStoreSchemaMigrationFailed(_providerName, migratedVersion, RequiredVersion, _packageId, null);
                throw new AuthenticationStoreSchemaException(
                    $"The {_providerName} authentication database is at schema version {migratedVersion} after its migrations ran, and the application requires version {RequiredVersion}. " +
                    $"Run the migrations newer than version {migratedVersion} from the {_packageId} package against the database the application connects to. See {UpgradeDocumentation}.",
                    migratedVersion,
                    RequiredVersion,
                    null);
            }

            logger.AuthenticationStoreSchemaMigrated(_providerName, startingVersion, migratedVersion);
            _ready = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reads the highest migration version recorded in the database.
    /// </summary>
    /// <returns>The version, or <see langword="null"/> when the database has no version table.</returns>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The query is built from constants and the provider's identifier quote character.")]
    private async Task<int?> ReadVersion(DbConnection connection, CancellationToken cancellationToken)
    {
        if ((await _findMissingTables(connection, [VersionTable], cancellationToken).ConfigureAwait(false)).Count != 0)
        {
            return null;
        }

        using DbCommand command = connection.CreateCommand();
        command.CommandText = _readVersionSql;

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Determines the version of a database created before schema versioning, from the tables it has.
    /// </summary>
    /// <returns>The last of the leading migrations whose created tables all exist, or 0 when the database has none of their tables.</returns>
    private async Task<int> DetectUnversionedSchema(DbConnection connection, CancellationToken cancellationToken)
    {
        string[] tables = [.. _migrations
            .SelectMany(migration => migration.CreatedTables)
            .Where(table => !string.Equals(table, VersionTable, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        IReadOnlyList<string> missing = await _findMissingTables(connection, tables, cancellationToken).ConfigureAwait(false);

        int version = 0;
        foreach (SchemaMigration migration in _migrations)
        {
            string[] created = [.. migration.CreatedTables.Where(table => !string.Equals(table, VersionTable, StringComparison.OrdinalIgnoreCase))];
            if (created.Length == 0 || created.Any(table => missing.Contains(table, StringComparer.OrdinalIgnoreCase)))
            {
                break;
            }

            version = migration.Version;
        }

        return version;
    }

    /// <summary>
    /// Creates the version table in a database created before schema versioning, and records <paramref name="version"/> and the versions before it,
    /// without running those migrations' other statements.
    /// </summary>
    private Task RecordUnversionedSchema(DbConnection connection, int version, CancellationToken cancellationToken)
    {
        IEnumerable<string> statements = _migrations
            .Where(migration => migration.Version <= version)
            .SelectMany(migration => migration.Statements)
            .Where(statement => string.Equals(statement.Table, VersionTable, StringComparison.OrdinalIgnoreCase))
            .Select(statement => statement.Sql + ";");

        return Execute(connection, string.Join('\n', statements), cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="sql"/> in a transaction, so a failed migration on a database with transactional schema changes leaves no partial changes.
    /// </summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL is the trusted migrations embedded in the store's own assembly, with no external input.")]
    private static async Task Execute(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
