// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Security.Claims;
using System.Security.Cryptography;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.MySQL;
using idunno.Bluesky.AspNet.Authentication.PostgreSQL;
using idunno.Bluesky.Labeler.Host.MySQL;
using idunno.Bluesky.Labeler.Host.PostgreSQL;

using MySqlConnector;

using Npgsql;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>
/// Verifies the relational authentication stores migrate their schema when their account is allowed to, and fail clearly when it is not.
/// </summary>
public class RelationalAuthenticationStoreSchemaTests
{
    private static readonly Did s_did = new("did:plc:ec72yg6n2sydzjvtovvdlxrk");

    [Theory]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task StoresApplyEveryMigrationWhenTheAccountCanCreateTables(string engine)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using DisposableDatabase database = await DisposableDatabase.Create(engine, cancellationToken);

        IIdentityStore identityStore = CreateIdentityStore(engine, database.ConnectionString);
        Guid recordKey = await identityStore.Add(CreateIdentity(), cancellationToken);
        Assert.NotNull(await identityStore.GetIdentity(recordKey, cancellationToken));

        ICorrelationStateCache correlationStateCache = CreateCorrelationStateCache(engine, database.ConnectionString);
        Assert.Null(await correlationStateCache.PeekOAuthLoginState(Guid.NewGuid(), cancellationToken));
        Assert.Equal([1L, 2L], await database.ReadSchemaVersions(cancellationToken));
    }

    [Theory]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task StoresFailClearlyWhenTheAccountCannotMigrateAndRecoverOnceMigrated(string engine)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using DisposableDatabase database = await DisposableDatabase.Create(engine, cancellationToken);
        string limitedConnection = await database.CreateLimitedAccount(canCreateTables: false, cancellationToken);

        IIdentityStore identityStore = CreateIdentityStore(engine, limitedConnection);
        AuthenticationStoreSchemaException exception = await Assert.ThrowsAsync<AuthenticationStoreSchemaException>(
            () => identityStore.GetIdentity(Guid.NewGuid(), cancellationToken));
        Assert.Equal(0, exception.DatabaseVersion);
        Assert.Equal(2, exception.RequiredVersion);
        Assert.IsType<DbException>(exception.InnerException, exactMatch: false);

        ICorrelationStateCache correlationStateCache = CreateCorrelationStateCache(engine, limitedConnection);
        AuthenticationStoreSchemaException correlationException = await Assert.ThrowsAsync<AuthenticationStoreSchemaException>(
            () => correlationStateCache.PeekOAuthLoginState(Guid.NewGuid(), cancellationToken));
        Assert.Equal(0, correlationException.DatabaseVersion);
        Assert.Equal(2, correlationException.RequiredVersion);

        await database.ApplySchemaAndGrantLimitedAccount(cancellationToken);

        Guid recordKey = await identityStore.Add(CreateIdentity(), cancellationToken);
        Assert.NotNull(await identityStore.GetIdentity(recordKey, cancellationToken));
        Assert.Null(await correlationStateCache.PeekOAuthLoginState(Guid.NewGuid(), cancellationToken));
    }

    [Theory]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task IdentityStoreUpgradesALegacyDatabaseWhoseTablesBelongToAnotherAccount(string engine)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using DisposableDatabase database = await DisposableDatabase.Create(engine, cancellationToken);
        await database.ApplyLegacySchema(cancellationToken);
        string limitedConnection = await database.CreateLimitedAccount(canCreateTables: true, cancellationToken);

        IIdentityStore identityStore = CreateIdentityStore(engine, limitedConnection);
        Guid recordKey = await identityStore.Add(CreateIdentity(), cancellationToken);

        Assert.NotNull(await identityStore.GetIdentity(recordKey, cancellationToken));
        Assert.Equal(1L, await database.CountLegacyIdentities(cancellationToken));
        Assert.Equal([1L, 2L], await database.ReadSchemaVersions(cancellationToken));
    }

    [Theory]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    public async Task LabelerHostSchemaIsEveryMigrationInOrder(string engine)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        Type host = engine == "mysql" ? typeof(MySqlLabelerHostExtensions) : typeof(PostgreSqlLabelerHostExtensions);
        await using Stream stream = host.Assembly.GetManifestResourceStream("Labeler.AuthenticationSchema.sql")!;
        using StreamReader reader = new(stream);

        Assert.Equal(
            Normalize(await ReadMigrations(engine, cancellationToken)),
            Normalize(await reader.ReadToEndAsync(cancellationToken)));
    }

    /// <summary>
    /// Reads the migrations embedded in the provider's package and joins them, in version order, into the cumulative schema.
    /// </summary>
    private static async Task<string> ReadMigrations(string engine, CancellationToken cancellationToken)
    {
        Type store = engine == "mysql" ? typeof(MySqlIdentityStore) : typeof(PostgreSqlIdentityStore);
        string prefix = $"{store.Namespace}.Migrations.";

        List<string> migrations = [];
        foreach (string resource in store.Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            await using Stream stream = store.Assembly.GetManifestResourceStream(resource)!;
            using StreamReader reader = new(stream);
            migrations.Add(await reader.ReadToEndAsync(cancellationToken));
        }

        return string.Join('\n', migrations);
    }

    private static string Normalize(string sql) => sql.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static IIdentityStore CreateIdentityStore(string engine, string connectionString) =>
        engine == "mysql" ? new MySqlIdentityStore(connectionString) : new PostgreSqlIdentityStore(connectionString);

    private static ICorrelationStateCache CreateCorrelationStateCache(string engine, string connectionString) =>
        engine == "mysql" ? new MySqlCorrelationStateCache(connectionString) : new PostgreSqlCorrelationStateCache(connectionString);

    private static ClaimsIdentity CreateIdentity() =>
        new(
        [
            new Claim(AtProtoClaims.Did, s_did),
            new Claim(AtProtoClaims.AccessToken, "access-token"),
            new Claim(AtProtoClaims.RefreshToken, "refresh-token")
        ],
        "Bluesky");

    /// <summary>
    /// An empty database, and optionally a least-privilege account, created on the disposable server for one test and dropped afterwards.
    /// </summary>
    private sealed class DisposableDatabase : IAsyncDisposable
    {
        private readonly string _engine;
        private readonly string _name;
        private readonly DbConnection _administration;
        private string? _limitedAccount;
        private string? _limitedConnection;

        private DisposableDatabase(string engine, string name, string connectionString, DbConnection administration)
        {
            _engine = engine;
            _name = name;
            ConnectionString = connectionString;
            _administration = administration;
        }

        /// <summary>Gets an administrative connection string for the database.</summary>
        public string ConnectionString { get; }

        private bool IsMySql => _engine == "mysql";

        /// <summary>Creates an empty database on the server named by the engine's test connection environment variable.</summary>
        public static async Task<DisposableDatabase> Create(string engine, CancellationToken cancellationToken)
        {
            string variable = engine == "mysql" ? "LABELER_TEST_MYSQL_CONNECTION" : "LABELER_TEST_POSTGRESQL_CONNECTION";
            string administrativeConnection = Environment.GetEnvironmentVariable(variable)
                ?? throw new InvalidOperationException($"Set {variable} to an administrative connection on a disposable database server.");

            string name = $"auth_schema_{Guid.NewGuid():N}";
            string connectionString = engine == "mysql"
                ? new MySqlConnectionStringBuilder(administrativeConnection) { Database = name, MaximumPoolSize = 4 }.ConnectionString
                : new NpgsqlConnectionStringBuilder(administrativeConnection) { Database = name, MaxPoolSize = 4 }.ConnectionString;

            DbConnection administration = engine == "mysql" ? new MySqlConnection(administrativeConnection) : new NpgsqlConnection(administrativeConnection);
            await administration.OpenAsync(cancellationToken);
            await Execute(administration, $"CREATE DATABASE {name}", cancellationToken);

            return new DisposableDatabase(engine, name, connectionString, administration);
        }

        /// <summary>
        /// Creates an account which can read and write the database's existing tables, but does not own them, and returns its connection string.
        /// </summary>
        /// <param name="cancellationToken">A cancellation token.</param>
        /// <param name="canCreateTables">Whether the account may create new tables in the database.</param>
        public async Task<string> CreateLimitedAccount(bool canCreateTables, CancellationToken cancellationToken)
        {
            _limitedAccount = $"auth_limited_{Guid.NewGuid():N}"[..30];
            string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

            if (IsMySql)
            {
                await Execute(_administration, $"CREATE USER '{_limitedAccount}'@'%' IDENTIFIED BY '{password}'", cancellationToken);
                string privileges = canCreateTables ? "SELECT, INSERT, UPDATE, DELETE, CREATE, INDEX" : "SELECT, INSERT, UPDATE, DELETE";
                await Execute(_administration, $"GRANT {privileges} ON {_name}.* TO '{_limitedAccount}'@'%'", cancellationToken);
                _limitedConnection = new MySqlConnectionStringBuilder(ConnectionString) { UserID = _limitedAccount, Password = password }.ConnectionString;
            }
            else
            {
                // PostgreSQL 15 and later do not let other roles create objects in the public schema.
                await Execute(_administration, $"CREATE ROLE {_limitedAccount} LOGIN PASSWORD '{password}'", cancellationToken);

                await using DbConnection connection = new NpgsqlConnection(ConnectionString);
                await connection.OpenAsync(cancellationToken);
                await Execute(connection, $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {_limitedAccount}", cancellationToken);
                if (canCreateTables)
                {
                    await Execute(connection, $"GRANT CREATE ON SCHEMA public TO {_limitedAccount}", cancellationToken);
                }

                _limitedConnection = new NpgsqlConnectionStringBuilder(ConnectionString) { Username = _limitedAccount, Password = password }.ConnectionString;
            }

            return _limitedConnection;
        }

        /// <summary>
        /// Creates the unversioned version 9 schema as the administrator, and adds one row to the legacy identity table.
        /// </summary>
        public async Task ApplyLegacySchema(CancellationToken cancellationToken)
        {
            await using DbConnection connection = IsMySql ? new MySqlConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await Execute(connection, await ReadPackagedSchema(cancellationToken), cancellationToken);

            string quote = IsMySql ? "`" : "\"";
            await Execute(connection, $"DROP TABLE {quote}idunno_bluesky_sign_in_records{quote}", cancellationToken);
            await Execute(connection, $"DROP TABLE {quote}idunno_bluesky_record_refresh_locks{quote}", cancellationToken);
            await Execute(connection, $"DROP TABLE {quote}idunno_bluesky_schema_migrations{quote}", cancellationToken);
            await Execute(
                connection,
                IsMySql
                    ? "INSERT INTO `idunno_bluesky_identities` (`Did`, `Identity`, `ExpiresAtUtc`) VALUES ('did:plc:legacy', x'00', UTC_TIMESTAMP(6) + INTERVAL 1 DAY)"
                    : "INSERT INTO \"idunno_bluesky_identities\" (\"Did\", \"Identity\", \"ExpiresAtUtc\") VALUES ('did:plc:legacy', '\\x00', now() + interval '1 day')",
                cancellationToken);
        }

        /// <summary>Counts the rows in the legacy identity table.</summary>
        public async Task<long> CountLegacyIdentities(CancellationToken cancellationToken)
        {
            await using DbConnection connection = IsMySql ? new MySqlConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = IsMySql ? "SELECT COUNT(*) FROM `idunno_bluesky_identities`" : "SELECT COUNT(*) FROM \"idunno_bluesky_identities\"";

            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Returns the schema versions recorded in the database, in order.</summary>
        public async Task<IReadOnlyList<long>> ReadSchemaVersions(CancellationToken cancellationToken)
        {
            await using DbConnection connection = IsMySql ? new MySqlConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = IsMySql
                ? "SELECT `Version` FROM `idunno_bluesky_schema_migrations` ORDER BY `Version`"
                : "SELECT \"Version\" FROM \"idunno_bluesky_schema_migrations\" ORDER BY \"Version\"";

            List<long> versions = [];
            await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                versions.Add(Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
            }

            return versions;
        }

        /// <summary>Applies the provider's packaged schema as the administrator and grants the limited account access to its tables.</summary>
        public async Task ApplySchemaAndGrantLimitedAccount(CancellationToken cancellationToken)
        {
            string schema = await ReadPackagedSchema(cancellationToken);

            await using DbConnection connection = IsMySql ? new MySqlConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await Execute(connection, schema, cancellationToken);

            if (!IsMySql)
            {
                await Execute(connection, $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {_limitedAccount}", cancellationToken);
            }
        }

        /// <summary>Reads the cumulative schema built from the provider's packaged migrations.</summary>
        private Task<string> ReadPackagedSchema(CancellationToken cancellationToken) => ReadMigrations(_engine, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (IsMySql)
            {
                MySqlConnection.ClearPool(new MySqlConnection(ConnectionString));
                if (_limitedConnection is not null)
                {
                    MySqlConnection.ClearPool(new MySqlConnection(_limitedConnection));
                }

                await Execute(_administration, $"DROP DATABASE {_name}", CancellationToken.None);
                if (_limitedAccount is not null)
                {
                    await Execute(_administration, $"DROP USER '{_limitedAccount}'@'%'", CancellationToken.None);
                }
            }
            else
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
                if (_limitedConnection is not null)
                {
                    NpgsqlConnection.ClearPool(new NpgsqlConnection(_limitedConnection));
                }

                await Execute(_administration, $"DROP DATABASE {_name} WITH (FORCE)", CancellationToken.None);
                if (_limitedAccount is not null)
                {
                    await Execute(_administration, $"DROP ROLE {_limitedAccount}", CancellationToken.None);
                }
            }

            await _administration.DisposeAsync();
        }

#pragma warning disable CA2100 // Identifiers and passwords are generated by this fixture; the schema is the provider's embedded script.
        private static async Task Execute(DbConnection connection, string sql, CancellationToken cancellationToken)
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
#pragma warning restore CA2100
    }
}
