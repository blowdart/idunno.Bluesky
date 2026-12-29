// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.SQLite;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Xenon.TestHost;

using TestProgram = Xenon.TestHost.Program;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Exercises the test host's actual authentication registrations across independent service-provider lifetimes.</summary>
public class XenonAuthenticationPersistenceTests
{
    [Fact]
    public async Task RestartRetainsCookieIdentityAndSingleUseLoginState()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string directory = Path.Combine(Path.GetTempPath(), "xenon_auth_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string database = Path.Combine(directory, "xenon.db");
        try
        {
            await TestProgram.InitializeAuthenticationAsync(database, token);
            Did did = new("did:plc:persistence");
            Guid correlationId = Guid.NewGuid();
            string accessToken = "retained-opaque-access-token";
            string proofKey = JsonWebKeys.CreateRsaJson();
            OAuthLoginState login = new(
                startUrl: "https://bsky.social/oauth/authorize",
                state: "retained-state",
                codeVerifier: "retained-verifier",
                redirectUri: "https://xenon-test.example/Bluesky/Callback",
                error: string.Empty,
                errorDescription: string.Empty,
                expectedAuthority: "https://bsky.social",
                expectedService: "https://bsky.social",
                proofKey: proofKey,
                correlationId: correlationId);
            string cookie;
            Guid recordKey;
            using (ServiceProvider first = await CreateServices(database, directory, token))
            {
                Assert.Equal(0, await first.GetRequiredService<SqliteXmlRepository>().DeleteUnencryptedKeysAsync(token));
                BlueskyAuthenticationOptions options = Options(first);
                Assert.IsType<SqliteIdentityStore>(options.IdentityStore);
                Assert.IsType<SqliteCorrelationStateCache>(options.CorrelationStateCache);
                ClaimsIdentity identity = new(
                    [
                        new Claim(type: AtProtoClaims.Did, value: did.Value, valueType: ClaimValueTypes.String, issuer: "https://bsky.social"),
                        new Claim(type: AtProtoClaims.AccessToken, value: accessToken, valueType: ClaimValueTypes.String, issuer: "https://bsky.social"),
                        new Claim(type: AtProtoClaims.RefreshToken, value: "retained-refresh-token", valueType: ClaimValueTypes.String, issuer: "https://bsky.social"),
                        new Claim(type: AtProtoClaims.DPoPProof, value: proofKey, valueType: ClaimValueTypes.String, issuer: "https://bsky.social"),
                        new Claim(type: AtProtoClaims.DPoPNonce, value: "retained-nonce", valueType: ClaimValueTypes.String, issuer: "https://bsky.social"),
                        new Claim(type: BlueskyClaimsTransformer.ProfileClaimsAppliedClaimType, value: "true", valueType: ClaimValueTypes.Boolean, issuer: "https://bsky.social")
                    ],
                    BlueskyAuthenticationDefaults.AuthenticationScheme);
                recordKey = await options.IdentityStore.Add(identity, token);
                await options.CorrelationStateCache.AddOAuthLoginState(correlationId, login, token);
                cookie = options.TicketDataFormat.Protect(new AuthenticationTicket(
                    principal: new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("urn:bluesky:aspnet:record-key", recordKey.ToString("N"))
                    ])),
                    properties: new AuthenticationProperties
                    {
                        IssuedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                        ExpiresUtc = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero)
                    },
                    authenticationScheme: BlueskyAuthenticationDefaults.AuthenticationScheme));
                using SqliteConnection connection = new($"Data Source={database};Pooling=False");
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT Identity FROM idunno_bluesky_sign_in_records";
                Assert.DoesNotContain(accessToken, Encoding.UTF8.GetString(Assert.IsType<byte[]>(command.ExecuteScalar())), StringComparison.Ordinal);
                command.CommandText = "SELECT State FROM idunno_bluesky_correlation_states";
                Assert.DoesNotContain("retained-verifier", Assert.IsType<string>(command.ExecuteScalar()), StringComparison.Ordinal);
            }

            await TestProgram.InitializeAuthenticationAsync(database, token);
            using (ServiceProvider second = await CreateServices(database, directory, token))
            {
                Assert.Equal(0, await second.GetRequiredService<SqliteXmlRepository>().DeleteUnencryptedKeysAsync(token));
                BlueskyAuthenticationOptions options = Options(second);
                AuthenticationTicket ticket = Assert.IsType<AuthenticationTicket>(options.TicketDataFormat.Unprotect(cookie));
                string recordKeyValue = Assert.IsType<string>(ticket.Principal.FindFirst("urn:bluesky:aspnet:record-key")?.Value);
                Assert.True(Guid.TryParseExact(recordKeyValue, "N", out Guid ticketRecordKey));
                Assert.Equal(recordKey, ticketRecordKey);
                ClaimsIdentity identity = Assert.IsType<ClaimsIdentity>(await options.IdentityStore!.GetIdentity(recordKey, token));
                Assert.Equal(accessToken, identity.FindFirst(AtProtoClaims.AccessToken)?.Value);
                using IServiceScope requestScope = second.CreateScope();
                DefaultHttpContext request = new() { RequestServices = requestScope.ServiceProvider };
                request.Request.Scheme = "https";
                request.Request.Headers.Cookie = $"{options.Cookie.Name}={cookie}";
                AuthenticateResult result = await request.AuthenticateAsync(BlueskyAuthenticationDefaults.AuthenticationScheme);
                Assert.True(result.Succeeded, result.Failure?.Message);
                Assert.Equal(accessToken, result.Principal?.FindFirst(AtProtoClaims.AccessToken)?.Value);
                OAuthLoginState retained = Assert.IsType<OAuthLoginState>(
                    await options.CorrelationStateCache!.TakeOAuthLoginState(correlationId, token));
                Assert.Equal(login.CodeVerifier, retained.CodeVerifier);
                Assert.Equal(login.ProofKey, retained.ProofKey);
                await options.IdentityStore.Remove(recordKey, token);
            }

            using ServiceProvider third = await CreateServices(database, directory, token);
            Assert.Equal(0, await third.GetRequiredService<SqliteXmlRepository>().DeleteUnencryptedKeysAsync(token));
            Assert.Null(await Options(third).CorrelationStateCache!.TakeOAuthLoginState(correlationId, token));
            Assert.Null(await Options(third).IdentityStore!.GetIdentity(recordKey, token));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DeletesPlaintextFileKeysAndRevocationSurvivesRestart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xenon_keys_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string database = Path.Combine(directory, "xenon.db");
        try
        {
            string protectedValue;
            ServiceCollection legacyServices = new();
            legacyServices.AddDataProtection()
                .SetApplicationName("Xenon.TestHost")
                .PersistKeysToFileSystem(new DirectoryInfo(directory));
            using (ServiceProvider legacy = legacyServices.BuildServiceProvider())
            {
                protectedValue = legacy.GetRequiredService<IDataProtectionProvider>().CreateProtector("restart").Protect("retained");
            }

            string legacyKeyFile = Assert.Single(Directory.EnumerateFiles(directory, "key-*.xml"));
            using (ServiceProvider first = await CreateServices(database, directory, TestContext.Current.CancellationToken))
            {
                Assert.False(File.Exists(legacyKeyFile));
                SqliteXmlRepository repository = first.GetRequiredService<SqliteXmlRepository>();
                using SqliteConnection connection = new($"Data Source={database};Pooling=False");
                connection.Open();
                SeedAuthenticationRows(connection);
                AssertAuthenticationRowCounts(connection, 1);
                Assert.Equal(1, await repository.DeleteUnencryptedKeysAsync(TestContext.Current.CancellationToken));
                AssertAuthenticationRowCounts(connection, 0);
                IDataProtector firstProtector = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("restart");
                Assert.Throws<CryptographicException>(() => firstProtector.Unprotect(protectedValue));
                string newProtectedValue = firstProtector.Protect("retained");
                int count = repository.GetAllElements().Count;
                repository.Initialize(directory, NullLoggerFactory.Instance);
                Assert.Equal(count, repository.GetAllElements().Count);
                SeedAuthenticationRows(connection);
                Assert.Equal(0, await repository.DeleteUnencryptedKeysAsync(TestContext.Current.CancellationToken));
                AssertAuthenticationRowCounts(connection, 1);
                XElement key = Assert.Single(
                    repository.GetAllElements(),
                    element => element.Name.LocalName == "key");
                Assert.Contains(key.Descendants(), element => element.Name.LocalName == "encryptedSecret");
                Assert.DoesNotContain(key.Descendants(), element => element.Name.LocalName == "masterKey");
                first.GetRequiredService<IKeyManager>().RevokeAllKeys(DateTimeOffset.MaxValue, "Test revocation");
                protectedValue = newProtectedValue;
            }

            using ServiceProvider second = await CreateServices(database, directory, TestContext.Current.CancellationToken);
            Assert.Equal(0, await second.GetRequiredService<SqliteXmlRepository>().DeleteUnencryptedKeysAsync(TestContext.Current.CancellationToken));
            IDataProtector protector = second.GetRequiredService<IDataProtectionProvider>().CreateProtector("restart");
            Assert.Throws<CryptographicException>(() => protector.Unprotect(protectedValue));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UnencryptedKeysAreDeletedAndAuthenticationStateIsInvalidated()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string directory = Path.Combine(Path.GetTempPath(), "xenon_plaintext_keys_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string database = Path.Combine(directory, "xenon.db");
        try
        {
            await TestProgram.InitializeAuthenticationAsync(database, token);
            using ServiceProvider services = await CreateServices(database, directory, token);
            BlueskyAuthenticationOptions options = Options(services);
            ClaimsIdentity identity = new(
                [
                    new Claim(AtProtoClaims.Did, "did:plc:plaintext"),
                    new Claim(AtProtoClaims.RefreshToken, "test-refresh-secret")
                ],
                BlueskyAuthenticationDefaults.AuthenticationScheme);
            Guid recordKey = await options.IdentityStore!.Add(identity, token);
            Guid correlationId = Guid.NewGuid();
            await options.CorrelationStateCache!.AddOAuthLoginState(correlationId, new OAuthLoginState(
                startUrl: "https://bsky.social/oauth/authorize",
                state: "test-state",
                codeVerifier: "test-verifier",
                redirectUri: "https://xenon-test.example/Bluesky/Callback",
                error: string.Empty,
                errorDescription: string.Empty,
                expectedAuthority: "https://bsky.social",
                expectedService: "https://bsky.social",
                proofKey: "test-proof",
                correlationId: correlationId), token);
            services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("plaintext-key-cleanup")
                .Protect("encrypted-key-retained");

            using (SqliteConnection connection = new($"Data Source={database};Pooling=False"))
            {
                await connection.OpenAsync(token);
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "INSERT INTO xenon_data_protection_keys (friendly_name, xml) VALUES ($name, $xml)";
                command.Parameters.AddWithValue("$name", "legacy");
                command.Parameters.AddWithValue("$xml", new XElement("key", new XElement("masterKey", "plaintext")).ToString(SaveOptions.DisableFormatting));
                await command.ExecuteNonQueryAsync(token);
            }

            SqliteXmlRepository repository = services.GetRequiredService<SqliteXmlRepository>();
            Assert.Equal(1, await repository.DeleteUnencryptedKeysAsync(token));
            Assert.Contains(repository.GetAllElements(), element =>
                element.Name.LocalName == "key" &&
                element.Descendants().Any(child => child.Name.LocalName == "encryptedSecret"));
            Assert.DoesNotContain(repository.GetAllElements(), element =>
                element.Name.LocalName == "key" &&
                element.Descendants().Any(child => child.Name.LocalName == "masterKey"));
            Assert.Null(await options.IdentityStore.GetIdentity(recordKey, token));
            Assert.Null(await options.CorrelationStateCache.TakeOAuthLoginState(correlationId, token));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RepositoryAppendsElementsWithDuplicateNamesAndReturnsIndependentXml()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xenon_xml_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            SqliteXmlRepository repository = new(Path.Combine(directory, "xenon.db"));
            repository.Initialize(directory, NullLoggerFactory.Instance);
            repository.StoreElement(new XElement("test", new XAttribute("id", "one")), "same-name");
            repository.StoreElement(new XElement("revocation", new XAttribute("id", "two")), "same-name");
            IReadOnlyCollection<XElement> original = repository.GetAllElements();
            Assert.Equal(2, original.Count);
            original.First().SetAttributeValue("id", "changed");
            SqliteXmlRepository restarted = new(Path.Combine(directory, "xenon.db"));
            Assert.Equal("one", restarted.GetAllElements().First().Attribute("id")?.Value);
            Assert.Equal("revocation", restarted.GetAllElements().Last().Name.LocalName);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Seeds opaque rows in the current and legacy stores without generating a Data Protection key.</summary>
    private static void SeedAuthenticationRows(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO idunno_bluesky_identities (Did, Identity, ExpiresAtUtcTicks)
                VALUES ('did:plc:persistence', X'01', 3155378975999999999);
            INSERT INTO idunno_bluesky_refresh_locks (Did, LockToken, ExpiresAtUtcTicks)
                VALUES ('did:plc:persistence', 'legacy-lock', 3155378975999999999);
            INSERT INTO idunno_bluesky_sign_in_records (RecordKey, Identity, Revision, ExpiresAtUtcTicks)
                VALUES ('00000000000000000000000000000001', X'01', 1, 3155378975999999999);
            INSERT INTO idunno_bluesky_record_refresh_locks (RecordKey, LockToken, ExpiresAtUtcTicks)
                VALUES ('00000000000000000000000000000001', 'current-lock', 3155378975999999999);
            INSERT INTO idunno_bluesky_correlation_states (CorrelationId, State, ExpiresAtUtcTicks)
                VALUES (X'00000000000000000000000000000001', 'state', 3155378975999999999);
            """;
        Assert.Equal(5, command.ExecuteNonQuery());
    }

    /// <summary>Checks each authentication table independently so a missed deletion identifies the affected table.</summary>
    private static void AssertAuthenticationRowCounts(SqliteConnection connection, long expected)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT 'idunno_bluesky_identities', COUNT(*) FROM idunno_bluesky_identities
            UNION ALL SELECT 'idunno_bluesky_refresh_locks', COUNT(*) FROM idunno_bluesky_refresh_locks
            UNION ALL SELECT 'idunno_bluesky_sign_in_records', COUNT(*) FROM idunno_bluesky_sign_in_records
            UNION ALL SELECT 'idunno_bluesky_record_refresh_locks', COUNT(*) FROM idunno_bluesky_record_refresh_locks
            UNION ALL SELECT 'idunno_bluesky_correlation_states', COUNT(*) FROM idunno_bluesky_correlation_states
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long actual = reader.GetInt64(1);
            Assert.True(actual == expected, $"{reader.GetString(0)}: expected {expected} rows, found {actual}.");
        }
    }

    /// <summary>Builds a fresh application container with the same named authentication configuration as the host.</summary>
    private static async Task<ServiceProvider> CreateServices(string database, string directory, CancellationToken cancellationToken)
    {
        IServiceCollection services = WebApplication.CreateBuilder().Services;
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        services.AddOptions<BlueskyAuthenticationOptions>(BlueskyAuthenticationDefaults.AuthenticationScheme)
            .Configure(options => options.TimeProvider = clock);
        TestProgram.AddPersistentAuthentication(
            services,
            database,
            DataProtectionTestCertificates.CreateConfiguration("TestHost:DataProtection"));
        idunno.Bluesky.Labeler.Host.Program.AddWebsiteAuthentication(services, new Uri("https://xenon-test.example"));
        ServiceProvider provider = services.BuildServiceProvider();
        await TestProgram.InitializeAuthenticationAsync(database, cancellationToken);
        provider.GetRequiredService<SqliteXmlRepository>().Initialize(directory, NullLoggerFactory.Instance);
        return provider;
    }

    /// <summary>Resolves the scheme-specific postconfigured stores and ticket protector.</summary>
    private static BlueskyAuthenticationOptions Options(ServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<BlueskyAuthenticationOptions>>().Get(BlueskyAuthenticationDefaults.AuthenticationScheme);
}
