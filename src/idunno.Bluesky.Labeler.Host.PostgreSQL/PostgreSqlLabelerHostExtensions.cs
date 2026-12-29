// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography.X509Certificates;

using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.PostgreSQL;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

using Npgsql;

namespace idunno.Bluesky.Labeler.Host.PostgreSQL;

/// <summary>Registers the canonical host's label and website persistence in one external PostgreSQL database.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "Custom canonical hosts reuse this provider integration through a project reference.")]
public static class PostgreSqlLabelerHostExtensions
{
    /// <summary>Registers PostgreSQL labels and optional durable website authentication without a provider fallback.</summary>
    /// <param name="builder">The canonical application builder.</param>
    /// <returns>The application builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The database configuration is missing or selects a different provider.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The registered singleton factory makes the host service provider own and dispose the data source.")]
    public static WebApplicationBuilder AddPostgreSqlCanonicalLabelerStorage(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Configuration["Labeler:DatabaseProvider"] is string provider && !StringComparer.OrdinalIgnoreCase.Equals(provider, "postgresql"))
        {
            throw new InvalidOperationException("The PostgreSQL canonical host cannot select another database provider.");
        }
        string connectionString = builder.Configuration["Labeler:ConnectionString"]
            ?? throw new InvalidOperationException("Configure Labeler:ConnectionString for the external PostgreSQL database.");

        // Every store shares the data source, so they share one pool and one trust configuration.
        NpgsqlDataSource dataSource = CreateDataSource(connectionString, LabelerDatabaseCertificate.Load(builder.Configuration));
        // The shared host resolves this registration after building, so the container owns and disposes the pool.
        builder.Services.AddSingleton<DbDataSource>(_ => dataSource);
        builder.Services.AddPostgreSqlLabelStorage(dataSource);
        if (builder.Configuration.GetValue<bool>("LabelerUI:Enabled"))
        {
            Uri origin = new(builder.Configuration["Labeler:PublicEndpoint"]
                ?? throw new InvalidOperationException("Configure Labeler:PublicEndpoint."));
            AddPersistentAuthentication(builder.Services, dataSource, origin);
        }
        return builder;
    }

    /// <summary>
    /// Builds the host's data source with bounded timeouts and, when a certificate authority is configured, requires
    /// certificate-chain and hostname validation against only that authority.
    /// </summary>
    /// <param name="connectionString">The configured connection string.</param>
    /// <param name="certificateAuthority">The optional trusted certificate authority.</param>
    /// <returns>The data source.</returns>
    internal static NpgsqlDataSource CreateDataSource(string connectionString, X509Certificate2? certificateAuthority)
    {
        NpgsqlDataSourceBuilder dataSource = new(connectionString);
        dataSource.ConnectionStringBuilder.Timeout = 15;
        dataSource.ConnectionStringBuilder.CommandTimeout = 15;
        if (certificateAuthority is not null)
        {
            if (!string.IsNullOrEmpty(dataSource.ConnectionStringBuilder.RootCertificate))
            {
                throw new InvalidOperationException("Configure the database certificate authority either in the connection string or in the labeler settings, not both.");
            }

            dataSource.ConnectionStringBuilder.SslMode = SslMode.VerifyFull;
            // We deliberately add no extended key usage (EKU) requirement. The certificates MySQL and PostgreSQL generate by
            // default don't carry an EKU, and neither do many issued by database hosting providers. Trust comes from the chain
            // to the configured authority and the host name match.
            dataSource.UseRootCertificate(certificateAuthority);
        }

        return dataSource.Build();
    }

    /// <summary>Shares the labeler database for protected website identities, login state and Data Protection keys.</summary>
    internal static void AddPersistentAuthentication(IServiceCollection services, NpgsqlDataSource dataSource, Uri origin)
    {
        services.AddDataProtection().SetApplicationName("idunno.Bluesky.Labeler.Host:" + origin.GetLeftPart(UriPartial.Authority));
        services.AddSingleton(new PostgreSqlXmlRepository(dataSource));
        services.AddSingleton<ILabelerHostAuthenticationPersistence>(provider => provider.GetRequiredService<PostgreSqlXmlRepository>());
        services.AddOptions<KeyManagementOptions>()
            .Configure<PostgreSqlXmlRepository>((options, repository) => options.XmlRepository = repository);
        services.AddOptions<BlueskyAuthenticationOptions>(BlueskyAuthenticationDefaults.AuthenticationScheme)
            .Configure<ILoggerFactory>((options, loggerFactory) =>
            {
                options.IdentityStore = new PostgreSqlIdentityStore(
                    dataSource: dataSource,
                    entryTimeToLive: options.IdentityStoreEntryTimeToLive ?? options.ExpireTimeSpan,
                    refreshLockLength: options.RefreshLockLength,
                    meterFactory: null,
                    loggerFactory: loggerFactory,
                    expiredEntrySweepInterval: null);
                options.CorrelationStateCache = new PostgreSqlCorrelationStateCache(
                    dataSource: dataSource,
                    entryTimeToLive: null,
                    expiredEntrySweepInterval: null,
                    loggerFactory: loggerFactory);
            });
    }
}
