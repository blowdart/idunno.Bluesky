// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.MySQL;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

using MySqlConnector;

namespace idunno.Bluesky.Labeler.Host.MySQL;

/// <summary>Registers the canonical host's label and website persistence in one external MySQL database.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "Custom canonical hosts reuse this provider integration through a project reference.")]
public static class MySqlLabelerHostExtensions
{
    /// <summary>Registers MySQL labels and optional durable website authentication without a provider fallback.</summary>
    /// <param name="builder">The canonical application builder.</param>
    /// <returns>The application builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The database configuration is missing or selects a different provider.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The registered singleton factory makes the host service provider own and dispose the data source.")]
    public static WebApplicationBuilder AddMySqlCanonicalLabelerStorage(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Configuration["Labeler:DatabaseProvider"] is string provider && !StringComparer.OrdinalIgnoreCase.Equals(provider, "mysql"))
        {
            throw new InvalidOperationException("The MySQL canonical host cannot select another database provider.");
        }
        string connectionString = builder.Configuration["Labeler:ConnectionString"]
            ?? throw new InvalidOperationException("Configure Labeler:ConnectionString for the external MySQL database.");

        // Every store shares the data source, so they share one pool and one trust configuration.
        MySqlDataSource dataSource = CreateDataSource(connectionString, LabelerDatabaseCertificate.Load(builder.Configuration));
        // The shared host resolves this registration after building, so the container owns and disposes the pool.
        builder.Services.AddSingleton<DbDataSource>(_ => dataSource);
        builder.Services.AddMySqlLabelStorage(dataSource);
        if (builder.Configuration.GetValue<bool>("LabelerUI:Enabled"))
        {
            Uri origin = new(builder.Configuration["Labeler:PublicEndpoint"]
                ?? throw new InvalidOperationException("Configure Labeler:PublicEndpoint."));
            AddPersistentAuthentication(builder.Services, dataSource, origin);
        }
        return builder;
    }

    /// <summary>
    /// Builds the host's data source with bounded timeouts and, when a certificate authority is configured, requires TLS
    /// with certificate-chain and hostname validation against only that authority.
    /// </summary>
    /// <param name="connectionString">The configured connection string.</param>
    /// <param name="certificateAuthority">The optional trusted certificate authority.</param>
    /// <returns>The data source.</returns>
    /// <remarks>
    /// <para>
    ///   MySqlConnector only invokes a custom validation callback in <see cref="MySqlSslMode.Required"/> or
    ///   <see cref="MySqlSslMode.Preferred"/> mode, so the callback performs the full verification itself.
    /// </para>
    /// </remarks>
    internal static MySqlDataSource CreateDataSource(string connectionString, X509Certificate2? certificateAuthority)
    {
        MySqlDataSourceBuilder dataSource = new(connectionString);
        dataSource.ConnectionStringBuilder.ConnectionTimeout = 15;
        dataSource.ConnectionStringBuilder.DefaultCommandTimeout = 15;
        if (certificateAuthority is not null)
        {
            if (!string.IsNullOrEmpty(dataSource.ConnectionStringBuilder.SslCa))
            {
                throw new InvalidOperationException("Configure the database certificate authority either in the connection string or in the labeler settings, not both.");
            }

            dataSource.ConnectionStringBuilder.SslMode = MySqlSslMode.Required;
            dataSource.UseRemoteCertificateValidationCallback(
                (_, certificate, chain, errors) => ValidateServerCertificate(certificateAuthority, certificate, chain, errors));
        }

        return dataSource.Build();
    }

    /// <summary>
    /// Accepts the server certificate only when it matches the server's host name and chains to <paramref name="certificateAuthority"/>.
    /// </summary>
    /// <param name="certificateAuthority">The only trusted root.</param>
    /// <param name="certificate">The server certificate.</param>
    /// <param name="presentedChain">The chain the server presented, whose intermediates may be needed to build the path.</param>
    /// <param name="errors">The errors the TLS stack found; name mismatches and a missing certificate are always fatal.</param>
    /// <returns><see langword="true"/> when the certificate is trusted.</returns>
    internal static bool ValidateServerCertificate(
        X509Certificate2 certificateAuthority,
        X509Certificate? certificate,
        X509Chain? presentedChain,
        SslPolicyErrors errors)
    {
        if (certificate is null ||
            (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != SslPolicyErrors.None)
        {
            return false;
        }

        using X509Certificate2 server = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        using X509Chain chain = new();
        // There is deliberately no extended key usage (EKU) check. The certificates MySQL and PostgreSQL generate by default
        // don't carry an EKU, and neither do many issued by database hosting providers. Trust comes from the chain to the
        // configured authority and the host name match.
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(certificateAuthority);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (presentedChain is not null)
        {
            foreach (X509ChainElement element in presentedChain.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        return chain.Build(server);
    }

    /// <summary>Shares the labeler database for protected website identities, login state and Data Protection keys.</summary>
    internal static void AddPersistentAuthentication(IServiceCollection services, MySqlDataSource dataSource, Uri origin)
    {
        services.AddDataProtection().SetApplicationName("idunno.Bluesky.Labeler.Host:" + origin.GetLeftPart(UriPartial.Authority));
        services.AddSingleton(new MySqlXmlRepository(dataSource));
        services.AddSingleton<ILabelerHostAuthenticationPersistence>(provider => provider.GetRequiredService<MySqlXmlRepository>());
        services.AddOptions<KeyManagementOptions>()
            .Configure<MySqlXmlRepository>((options, repository) => options.XmlRepository = repository);
        services.AddOptions<BlueskyAuthenticationOptions>(BlueskyAuthenticationDefaults.AuthenticationScheme)
            .Configure<ILoggerFactory>((options, loggerFactory) =>
            {
                options.IdentityStore = new MySqlIdentityStore(
                    dataSource: dataSource,
                    entryTimeToLive: options.IdentityStoreEntryTimeToLive ?? options.ExpireTimeSpan,
                    refreshLockLength: options.RefreshLockLength,
                    meterFactory: null,
                    loggerFactory: loggerFactory,
                    expiredEntrySweepInterval: null);
                options.CorrelationStateCache = new MySqlCorrelationStateCache(
                    dataSource: dataSource,
                    entryTimeToLive: null,
                    expiredEntrySweepInterval: null,
                    loggerFactory: loggerFactory);
            });
    }
}
