// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.Bluesky.AspNet.Authentication.SQLite.Test;

public class SqliteSchemaInitializationTests
{
    private const string MigrationResourcePrefix = "idunno.Bluesky.AspNet.Authentication.SQLite.Migrations.";

    private const string LegacyRow =
        """
        INSERT INTO "idunno_bluesky_identities" ("Did", "Identity", "ExpiresAtUtcTicks") VALUES ('did:plc:legacy', x'00', 1);
        """;

    private const string RemoveVersionTwo =
        """
        DROP TABLE "idunno_bluesky_record_refresh_locks";
        DROP TABLE "idunno_bluesky_sign_in_records";
        DROP TABLE "idunno_bluesky_schema_migrations";
        """;

    private const string ReplaceSignInRecordIndex =
        """
        DROP INDEX IF EXISTS "IX_idunno_bluesky_sign_in_records_ExpiresAtUtcTicks";
        CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_sign_in_records_ExpiresAtUtcTicks_RecordKey"
            ON "idunno_bluesky_sign_in_records" ("ExpiresAtUtcTicks", "RecordKey");
        INSERT OR IGNORE INTO "idunno_bluesky_schema_migrations" ("Version") VALUES (3);
        """;

    private static readonly Did s_did = new("did:plc:ec72yg6n2sydzjvtovvdlxrk");

    [Fact]
    public async Task StoresApplyEveryMigrationToAnEmptyDatabase()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new(applySchema: false);
        using FakeLoggerProvider loggerProvider = new();
        using LoggerFactory loggerFactory = new([loggerProvider]);

        SqliteIdentityStore identityStore = new(database.ConnectionString, loggerFactory: loggerFactory);
        Guid recordKey = await identityStore.Add(CreateIdentity(), cancellationToken);

        SqliteCorrelationStateCache correlationStateCache = new(database.ConnectionString);
        Assert.Null(await correlationStateCache.PeekOAuthLoginState(Guid.NewGuid(), cancellationToken));

        Assert.NotNull(await identityStore.GetIdentity(recordKey, cancellationToken));
        Assert.Equal([1L, 2L], database.SchemaVersions());
        Assert.Contains("idunno_bluesky_correlation_states", database.Tables());

        FakeLogRecord migrated = Assert.Single(loggerProvider.Collector.GetSnapshot(), record => record.Id.Id == 280);
        Assert.Contains("0", migrated.Message, StringComparison.Ordinal);
        Assert.Contains("2", migrated.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IdentityStoreUpgradesAnUnversionedDatabaseWithoutLosingLegacyRows()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        database.Execute(RemoveVersionTwo);
        database.Execute(LegacyRow);

        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await store.Add(CreateIdentity(), cancellationToken);

        Assert.NotNull(await store.GetIdentity(recordKey, cancellationToken));
        Assert.Equal([1L, 2L], database.SchemaVersions());
        Assert.Equal(1, database.CountRows("idunno_bluesky_identities"));
    }

    [Fact]
    public async Task IdentityStoreThrowsAClearExceptionWhenItCannotMigrateAndRecoversOnceMigrated()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new(applySchema: false);
        using FakeLoggerProvider loggerProvider = new();
        using LoggerFactory loggerFactory = new([loggerProvider]);
        SqliteIdentityStore store = new(database.ReadOnlyConnectionString, loggerFactory: loggerFactory);

        AuthenticationStoreSchemaException exception = await Assert.ThrowsAsync<AuthenticationStoreSchemaException>(
            () => store.GetIdentity(Guid.NewGuid(), cancellationToken));

        Assert.Equal(0, exception.DatabaseVersion);
        Assert.Equal(2, exception.RequiredVersion);
        Assert.Contains("idunno.Bluesky.AspNet.Authentication.SQLite", exception.Message, StringComparison.Ordinal);
        Assert.Single(loggerProvider.Collector.GetSnapshot(), record => record.Id.Id == 281 && record.Level == LogLevel.Critical);

        database.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.sql")));

        Assert.Null(await store.GetIdentity(Guid.NewGuid(), cancellationToken));
    }

    [Fact]
    public async Task StoresDoNotChangeACurrentSchema()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();

        SqliteIdentityStore identityStore = new(database.ReadOnlyConnectionString);
        SqliteCorrelationStateCache correlationStateCache = new(database.ReadOnlyConnectionString);

        Assert.Null(await identityStore.GetIdentity(Guid.NewGuid(), cancellationToken));
        Assert.Null(await correlationStateCache.PeekOAuthLoginState(Guid.NewGuid(), cancellationToken));
    }

    [Fact]
    public async Task InitializerAppliesAMigrationWhichChangesAnExistingTable()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        IReadOnlyList<SchemaMigration> packaged = SchemaMigration.Load(typeof(SqliteIdentityStore).Assembly, MigrationResourcePrefix);
        StoreSchemaInitializer initializer = SqliteSchema.Create(
            [.. packaged, new SchemaMigration(3, "replace_sign_in_record_index", ReplaceSignInRecordIndex)]);

        using (SqliteConnection connection = new(database.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await initializer.EnsureCreated(connection, NullLogger.Instance, cancellationToken);
        }

        Assert.Equal([1L, 2L, 3L], database.SchemaVersions());
        Assert.Equal(
            ["IX_idunno_bluesky_sign_in_records_ExpiresAtUtcTicks_RecordKey"],
            database.Indexes("idunno_bluesky_sign_in_records"));
    }

    [Fact]
    public void PackagedSchemaIsEveryMigrationInOrder()
    {
        IReadOnlyList<SchemaMigration> migrations = SchemaMigration.Load(typeof(SqliteIdentityStore).Assembly, MigrationResourcePrefix);
        string schema = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.sql"));

        Assert.Equal(
            Normalize(string.Join('\n', migrations.Select(migration => migration.Sql))),
            Normalize(schema));
    }

    private static string Normalize(string sql) => sql.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static ClaimsIdentity CreateIdentity() =>
        new(
        [
            new Claim(AtProtoClaims.Did, s_did),
            new Claim(AtProtoClaims.AccessToken, "access-token"),
            new Claim(AtProtoClaims.RefreshToken, "refresh-token")
        ],
        "Bluesky");
}
