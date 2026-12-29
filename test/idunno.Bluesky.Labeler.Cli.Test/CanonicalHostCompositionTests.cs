// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Host;
using idunno.Bluesky.Labeler.Host.MySQL;
using idunno.Bluesky.Labeler.Host.PostgreSQL;
using idunno.Bluesky.Labeler.Host.SQLite;
using idunno.Bluesky.Labeler.Signing;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using MySqlConnector;

using Npgsql;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Protects explicit provider selection and provider-neutral canonical registration and mapping.</summary>
public class CanonicalHostCompositionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CanonicalProviderRegistersOnlyItsLabelStoreAndOptionalDurableAuthentication(bool mysql, bool ui)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:ConnectionString"] = mysql
            ? "Server=127.0.0.1;Database=fixture;User ID=fixture"
            : "Host=127.0.0.1;Database=fixture;Username=fixture";
        builder.Configuration["Labeler:PublicEndpoint"] = "https://labeler.example";
        builder.Configuration["Labeler:DatabaseProvider"] = mysql ? "MySQL" : "PostgreSQL";
        builder.Configuration["LabelerUI:Enabled"] = ui.ToString();
        if (mysql)
        {
            builder.AddMySqlCanonicalLabelerStorage();
        }
        else
        {
            builder.AddPostgreSqlCanonicalLabelerStorage();
        }
        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(ILabelStore));
        Assert.Equal(ui ? 1 : 0, builder.Services.Count(descriptor => descriptor.ServiceType == typeof(ILabelerHostAuthenticationPersistence)));
        using ServiceProvider services = builder.Services.BuildServiceProvider();
        ILabelStore labels = services.GetRequiredService<ILabelStore>();
        Assert.Equal(mysql ? "idunno.Bluesky.Labeler.MySQL" : "idunno.Bluesky.Labeler.PostgreSQL", labels.GetType().Assembly.GetName().Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CanonicalSqliteProviderRegistersItsLabelStoreAndOptionalAuthentication(bool ui)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:ConnectionString"] = $"Data Source={Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db")}";
        builder.Configuration["Labeler:PublicEndpoint"] = "https://labeler.example";
        builder.Configuration["Labeler:DatabaseProvider"] = "SQLite";
        builder.Configuration["LabelerUI:Enabled"] = ui.ToString();
        builder.AddSqliteCanonicalLabelerStorage();

        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(ILabelStore));
        Assert.Equal(ui ? 1 : 0, builder.Services.Count(descriptor => descriptor.ServiceType == typeof(ILabelerHostAuthenticationPersistence)));
        using ServiceProvider services = builder.Services.BuildServiceProvider();
        ILabelStore labels = services.GetRequiredService<ILabelStore>();
        Assert.Equal("idunno.Bluesky.Labeler.SQLite", labels.GetType().Assembly.GetName().Name);
    }

    [Fact]
    public async Task SqliteDataProtectionRepositoryRetainsElementsAcrossInstances()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string database = Path.Combine(Path.GetTempPath(), "canonical_" + Guid.NewGuid().ToString("N") + ".db");
        string connectionString = $"Data Source={database}";
        try
        {
            SqliteXmlRepository first = new(connectionString);
            await first.InitializeAsync(token);
            XElement key = new("test", new XAttribute("id", "fixture"));
            first.StoreElement(key, "fixture");

            SqliteXmlRepository second = new(connectionString);
            await second.InitializeAsync(token);
            Assert.True(XNode.DeepEquals(key, Assert.Single(second.GetAllElements())));
        }
        finally
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                File.Delete(database + suffix);
            }
        }
    }

    [Fact]
    public async Task SqliteDataProtectionRepositoryRejectsUnencryptedKeys()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string database = Path.Combine(Path.GetTempPath(), "canonical_" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            SqliteXmlRepository repository = new($"Data Source={database}");
            await repository.InitializeAsync(token);

            Assert.Throws<InvalidOperationException>(() =>
                repository.StoreElement(new XElement("key", new XElement("masterKey", "plaintext")), "legacy"));
        }
        finally
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                File.Delete(database + suffix);
            }
        }
    }

    [Fact]
    public async Task SqliteDataProtectionRepositoryDeletesUnencryptedKeysIdempotently()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string database = Path.Combine(Path.GetTempPath(), "canonical_" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            SqliteXmlRepository repository = new($"Data Source={database}");
            await repository.InitializeAsync(token);
            using (SqliteConnection connection = new($"Data Source={database};Pooling=False"))
            {
                await connection.OpenAsync(token);
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO "labeler_data_protection_keys" ("friendly_name", "xml")
                    VALUES ('legacy', '<key><masterKey>plaintext</masterKey></key>');
                    """;
                await command.ExecuteNonQueryAsync(token);
            }

            Assert.Equal(1, await repository.DeleteUnencryptedKeysAsync(token));
            Assert.Empty(repository.GetAllElements());
            Assert.Equal(0, await repository.DeleteUnencryptedKeysAsync(token));
        }
        finally
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                File.Delete(database + suffix);
            }
        }
    }

    [Fact]
    public void CanonicalXenonRequiresAndRegistersDataProtectionCertificate()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new NoNetworkHandler());
        WebApplicationBuilder builder = CreateXenonBuilder(key, includeCertificate: true);
        using EnvironmentLabelSigningKeyRing ring = new(builder.Configuration);

        builder.AddCanonicalBlueskyLabeler(identity, ring);
        using ServiceProvider services = builder.Services.BuildServiceProvider();

        Assert.NotNull(services.GetRequiredService<DataProtectionCertificateSet>());
    }

    [Fact]
    public void CanonicalXenonFailsWithoutDataProtectionCertificate()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new NoNetworkHandler());
        WebApplicationBuilder builder = CreateXenonBuilder(key, includeCertificate: false);
        using EnvironmentLabelSigningKeyRing ring = new(builder.Configuration);

        Assert.Throws<InvalidOperationException>(() => builder.AddCanonicalBlueskyLabeler(identity, ring));
    }

    [Theory]
    [InlineData(false, "mysql")]
    [InlineData(false, "sqlite")]
    [InlineData(true, "postgresql")]
    [InlineData(true, "sqlite")]
    public void CanonicalVariantRejectsAConflictingProvider(bool mysql, string provider)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:DatabaseProvider"] = provider;
        Assert.Throws<InvalidOperationException>(() =>
        {
            if (mysql)
            {
                builder.AddMySqlCanonicalLabelerStorage();
            }
            else
            {
                builder.AddPostgreSqlCanonicalLabelerStorage();
            }
        });
        Assert.DoesNotContain(builder.Services, descriptor => descriptor.ServiceType == typeof(ILabelStore));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DatabaseCaRequiresAnEncryptedConnectionAndBoundsTimeouts(bool mysql)
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");
        if (mysql)
        {
            using MySqlDataSource dataSource = MySqlLabelerHostExtensions.CreateDataSource(
                "Server=db.example;Database=fixture;User ID=fixture;SslMode=None",
                authority);
            MySqlConnectionStringBuilder settings = new(dataSource.ConnectionString);
            Assert.Equal(MySqlSslMode.Required, settings.SslMode);
            Assert.Equal(15u, settings.ConnectionTimeout);
            Assert.Equal(15u, settings.DefaultCommandTimeout);
        }
        else
        {
            using NpgsqlDataSource dataSource = PostgreSqlLabelerHostExtensions.CreateDataSource(
                "Host=db.example;Database=fixture;Username=fixture;SSL Mode=Disable",
                authority);
            NpgsqlConnectionStringBuilder settings = new(dataSource.ConnectionString);
            Assert.Equal(SslMode.VerifyFull, settings.SslMode);
            Assert.Equal(15, settings.Timeout);
            Assert.Equal(15, settings.CommandTimeout);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DatabaseWithoutCaKeepsTheConfiguredTlsMode(bool mysql)
    {
        if (mysql)
        {
            using MySqlDataSource dataSource = MySqlLabelerHostExtensions.CreateDataSource(
                "Server=db.example;Database=fixture;User ID=fixture;SslMode=VerifyFull",
                certificateAuthority: null);
            Assert.Equal(MySqlSslMode.VerifyFull, new MySqlConnectionStringBuilder(dataSource.ConnectionString).SslMode);
        }
        else
        {
            using NpgsqlDataSource dataSource = PostgreSqlLabelerHostExtensions.CreateDataSource(
                "Host=db.example;Database=fixture;Username=fixture;SSL Mode=Require",
                certificateAuthority: null);
            Assert.Equal(SslMode.Require, new NpgsqlConnectionStringBuilder(dataSource.ConnectionString).SslMode);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DatabaseCaCannotAlsoBeConfiguredInTheConnectionString(bool mysql)
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");
        Assert.Throws<InvalidOperationException>(() =>
        {
            if (mysql)
            {
                using MySqlDataSource dataSource = MySqlLabelerHostExtensions.CreateDataSource(
                    "Server=db.example;Database=fixture;User ID=fixture;SslCa=/run/secrets/ca.pem",
                    authority);
            }
            else
            {
                using NpgsqlDataSource dataSource = PostgreSqlLabelerHostExtensions.CreateDataSource(
                    "Host=db.example;Database=fixture;Username=fixture;Root Certificate=/run/secrets/ca.pem",
                    authority);
            }
        });
    }

    [Theory]
    [InlineData("pem")]
    [InlineData("base64")]
    [InlineData("pem-file")]
    [InlineData("der-file")]
    public void DatabaseCaLoadsFromEitherSetting(string format)
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");
        string? file = format.EndsWith("-file", StringComparison.Ordinal) ? Path.GetTempFileName() : null;
        try
        {
            ConfigurationManager configuration = new();
            switch (format)
            {
                case "pem":
                    configuration["Labeler:DatabaseCaCertificate"] = authority.ExportCertificatePem();
                    break;
                case "base64":
                    configuration["Labeler:DatabaseCaCertificate"] = Convert.ToBase64String(authority.RawData);
                    break;
                case "pem-file":
                    File.WriteAllText(file!, authority.ExportCertificatePem());
                    configuration["Labeler:DatabaseCaCertificatePath"] = file;
                    break;
                default:
                    File.WriteAllBytes(file!, authority.RawData);
                    configuration["Labeler:DatabaseCaCertificatePath"] = file;
                    break;
            }

            using X509Certificate2? loaded = LabelerDatabaseCertificate.Load(configuration);
            Assert.NotNull(loaded);
            Assert.Equal(authority.RawData, loaded.RawData);
        }
        finally
        {
            if (file is not null)
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void DatabaseCaIsOptional()
    {
        Assert.Null(LabelerDatabaseCertificate.Load(new ConfigurationManager()));
    }

    [Theory]
    [InlineData("-----BEGIN CERTIFICATE-----\nnot a certificate\n-----END CERTIFICATE-----", null)]
    [InlineData("not base64!", null)]
    [InlineData("AAECAwQF", null)]
    [InlineData(null, "missing.pem")]
    public void DatabaseCaRejectsInvalidValues(string? certificate, string? path)
    {
        ConfigurationManager configuration = new();
        configuration["Labeler:DatabaseCaCertificate"] = certificate;
        configuration["Labeler:DatabaseCaCertificatePath"] = path is null
            ? null
            : Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), path);

        Assert.Throws<InvalidOperationException>(() => LabelerDatabaseCertificate.Load(configuration));
    }

    [Fact]
    public void DatabaseCaCannotBeConfiguredTwice()
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");
        ConfigurationManager configuration = new();
        configuration["Labeler:DatabaseCaCertificate"] = authority.ExportCertificatePem();
        configuration["Labeler:DatabaseCaCertificatePath"] = "/run/secrets/ca.pem";

        Assert.Throws<InvalidOperationException>(() => LabelerDatabaseCertificate.Load(configuration));
    }

    [Theory]
    [InlineData("Labeler:DatabaseCaCertificate")]
    [InlineData("Labeler:DatabaseCaCertificatePath")]
    public void SqliteRejectsADatabaseCa(string setting)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:ConnectionString"] = "Data Source=fixture.db";
        builder.Configuration[setting] = "configured";

        Assert.Throws<InvalidOperationException>(() => builder.AddSqliteCanonicalLabelerStorage());
    }

    [Theory]
    [InlineData("mysql")]
    [InlineData("postgresql")]
    public async Task CanonicalStorageDataSourceIsDisposedWithTheApplication(string provider)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:ConnectionString"] = provider == "mysql"
            ? "Server=127.0.0.1;Port=1;Database=labeler;User ID=labeler;Password=unused"
            : "Host=127.0.0.1;Port=1;Database=labeler;Username=labeler;Password=unused";
        _ = provider == "mysql" ? builder.AddMySqlCanonicalLabelerStorage() : builder.AddPostgreSqlCanonicalLabelerStorage();
        WebApplication app = builder.Build();
        DbDataSource dataSource = app.Services.GetRequiredService<DbDataSource>();

        await app.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, SslPolicyErrors.None, true)]
    [InlineData(true, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [InlineData(true, SslPolicyErrors.RemoteCertificateNameMismatch, false)]
    [InlineData(false, SslPolicyErrors.None, false)]
    public void MySqlServerCertificateMustChainToTheConfiguredCaAndMatchTheHost(bool trustedIssuer, SslPolicyErrors errors, bool expected)
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");
        using X509Certificate2 other = CreateCertificateAuthority("Other CA");
        using X509Certificate2 server = CreateServerCertificate(trustedIssuer ? authority : other, "db.example");

        Assert.Equal(expected, MySqlLabelerHostExtensions.ValidateServerCertificate(authority, server, presentedChain: null, errors));
    }

    [Fact]
    public void MySqlServerCertificateIsRequired()
    {
        using X509Certificate2 authority = CreateCertificateAuthority("Database CA");

        Assert.False(MySqlLabelerHostExtensions.ValidateServerCertificate(
            authority,
            certificate: null,
            presentedChain: null,
            SslPolicyErrors.RemoteCertificateNotAvailable));
    }

    /// <summary>Creates a self-signed certificate authority for TLS validation tests.</summary>
    private static X509Certificate2 CreateCertificateAuthority(string name)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>Issues a server certificate for <paramref name="host"/> from <paramref name="issuer"/>.</summary>
    private static X509Certificate2 CreateServerCertificate(X509Certificate2 issuer, string host)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest request = new($"CN={host}", key, HashAlgorithmName.SHA256);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        return request.Create(issuer, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(7), [1, 2, 3, 4]);
    }

    [Fact]
    public void SharedHostHasNoDatabaseProviderAssemblyReferences()
    {
        string[] dependencies = [.. typeof(LabelerApplicationExtensions).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)];
        Assert.DoesNotContain(dependencies, name => name.EndsWith(".PostgreSQL", StringComparison.Ordinal));
        Assert.DoesNotContain(dependencies, name => name.EndsWith(".MySQL", StringComparison.Ordinal));
        Assert.DoesNotContain(dependencies, name => name.EndsWith(".SQLite", StringComparison.Ordinal));
        Assert.DoesNotContain("Npgsql", dependencies);
        Assert.DoesNotContain("MySqlConnector", dependencies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedExtensionsInitializeAndMapWithoutProviderSelection(bool changedConfiguration)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string database = Path.Combine(Path.GetTempPath(), "canonical_" + Guid.NewGuid().ToString("N") + ".db");
        string endpointName = "canonical-" + Guid.NewGuid().ToString("N");
        string? socketDirectory = OperatingSystem.IsLinux() ? Path.Combine("/tmp", endpointName) : null;
        try
        {
            using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
            using HttpClient identity = new(new NoNetworkHandler());
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Configuration["Labeler:IssuerDid"] = "did:plc:canonical";
            builder.Configuration["Labeler:PublicEndpoint"] = "https://labeler.example";
            builder.Configuration["Labeler:AdministrationAudience"] = "did:plc:canonical#labeler_admin";
            builder.Configuration["Labeler:DeclaredLabels"] = "review";
            builder.Configuration["Labeler:LocalAdministrationEndpoint"] = socketDirectory is null
                ? endpointName
                : Path.Combine(socketDirectory, "admin.sock");
            builder.Configuration["Labeler:SigningKeys:0:Id"] = "fixture";
            builder.Configuration["Labeler:SigningKeys:0:PrivateKeyBase64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ExportPkcs8PrivateKeyPem()));
            builder.Configuration["Labeler:InitialSigningKeyId"] = "fixture";
            builder.Services.AddSqliteLabelStorage($"Data Source={database};Pooling=False");
            using EnvironmentLabelSigningKeyRing ring = new(builder.Configuration);
            builder.AddCanonicalBlueskyLabeler(identity, ring);
            Assert.Throws<InvalidOperationException>(() => builder.AddCanonicalBlueskyLabeler(identity, ring));
            if (changedConfiguration)
            {
                builder.Configuration["Labeler:IssuerDid"] = "did:plc:changed";
                builder.Configuration["Labeler:PublicEndpoint"] = "https://changed.example";
                builder.Configuration["LabelerUI:Enabled"] = "true";
            }
            await using WebApplication app = builder.Build();
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.InitializeCanonicalBlueskyLabelerAsync(null, token));
            await app.InitializeCanonicalBlueskyLabelerAsync(ring, token);
            app.MapCanonicalBlueskyLabeler();
            await app.StartAsync(token);
            Uri address = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using HttpClient client = new() { BaseAddress = address };
            using HttpResponseMessage robots = await client.GetAsync("/robots.txt", token);
            Assert.Equal(HttpStatusCode.OK, robots.StatusCode);
            using HttpResponseMessage metadata = await client.GetAsync("/native-client-metadata.json", token);
            Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
            Assert.Contains("https://labeler.example/native-client-metadata.json", await metadata.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
            LabelStoreState state = await app.Services.GetRequiredService<ILabelStore>().GetStateAsync(token);
            Assert.Equal("did:plc:canonical", state.Issuer);
            Assert.Equal("fixture", ring.ActiveKeyId);
            await app.StopAsync(token);
            if (socketDirectory is not null)
            {
                Assert.False(File.Exists(Path.Combine(socketDirectory, "admin.sock")));
            }
        }
        finally
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                File.Delete(database + suffix);
            }
            if (socketDirectory is not null && Directory.Exists(socketDirectory))
            {
                Directory.Delete(socketDirectory);
            }
        }
    }

    /// <summary>Rejects unexpected external traffic while exercising shared host composition.</summary>
    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Canonical composition must not perform an unsolicited identity lookup.");
    }

    /// <summary>Creates a Xenon host composition with either its required certificate or no certificate.</summary>
    private static WebApplicationBuilder CreateXenonBuilder(LabelSigningKey key, bool includeCertificate)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration["Labeler:IssuerDid"] = "did:plc:canonical";
        builder.Configuration["Labeler:PublicEndpoint"] = "https://labeler.example";
        builder.Configuration["Labeler:AdministrationAudience"] = "did:plc:canonical#labeler_admin";
        builder.Configuration["Labeler:DeclaredLabels"] = "review";
        builder.Configuration["Labeler:ConnectionString"] = $"Data Source={Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db")}";
        builder.Configuration["LabelerUI:Enabled"] = "true";
        builder.Configuration["LabelerModeration:Enabled"] = "true";
        builder.Configuration["Labeler:SigningKeys:0:Id"] = "fixture";
        builder.Configuration["Labeler:SigningKeys:0:PrivateKeyBase64"] =
            Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ExportPkcs8PrivateKeyPem()));
        builder.Configuration["Labeler:InitialSigningKeyId"] = "fixture";
        if (includeCertificate)
        {
            IConfiguration configuration = DataProtectionTestCertificates.CreateConfiguration("Labeler:DataProtection");
            builder.Configuration["Labeler:DataProtection:Certificate"] = configuration["Labeler:DataProtection:Certificate"];
            builder.Configuration["Labeler:DataProtection:CertificatePassword"] = configuration["Labeler:DataProtection:CertificatePassword"];
        }

        builder.AddSqliteCanonicalLabelerStorage();
        return builder;
    }
}
