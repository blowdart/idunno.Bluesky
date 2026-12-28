// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.SQLite;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

namespace idunno.Bluesky.Labeler.Host.SQLite;

/// <summary>Registers the canonical host's label and website persistence in one local SQLite database.</summary>
internal static class SqliteLabelerHostExtensions
{
    /// <summary>Registers SQLite labels and optional durable website authentication without a provider fallback.</summary>
    /// <param name="builder">The canonical application builder.</param>
    /// <returns>The application builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The database configuration is missing or selects a different provider.</exception>
    internal static WebApplicationBuilder AddSqliteCanonicalLabelerStorage(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Configuration["Labeler:DatabaseProvider"] is string provider &&
            !StringComparer.OrdinalIgnoreCase.Equals(provider, "sqlite"))
        {
            throw new InvalidOperationException("The SQLite canonical host cannot select another database provider.");
        }
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Labeler:DatabaseCaCertificatePath"]) ||
            !string.IsNullOrWhiteSpace(builder.Configuration["Labeler:DatabaseCaCertificate"]))
        {
            throw new InvalidOperationException("SQLite does not use a database CA certificate.");
        }

        string connectionString = builder.Configuration["Labeler:ConnectionString"]
            ?? throw new InvalidOperationException("Configure Labeler:ConnectionString for the local SQLite database.");
        builder.Services.AddSqliteLabelStorage(connectionString);
        if (builder.Configuration.GetValue<bool>("LabelerUI:Enabled"))
        {
            Uri origin = new(builder.Configuration["Labeler:PublicEndpoint"]
                ?? throw new InvalidOperationException("Configure Labeler:PublicEndpoint."));
            AddPersistentAuthentication(builder.Services, connectionString, origin);
        }
        return builder;
    }

    /// <summary>Shares the SQLite database for protected website identities, login state and Data Protection keys.</summary>
    internal static void AddPersistentAuthentication(IServiceCollection services, string connectionString, Uri origin)
    {
        services.AddDataProtection().SetApplicationName("idunno.Bluesky.Labeler.Host:" + origin.GetLeftPart(UriPartial.Authority));
        services.AddSingleton(new SqliteXmlRepository(connectionString));
        services.AddSingleton<ILabelerHostAuthenticationPersistence>(provider => provider.GetRequiredService<SqliteXmlRepository>());
        services.AddOptions<KeyManagementOptions>()
            .Configure<SqliteXmlRepository>((options, repository) => options.XmlRepository = repository);
        services.AddOptions<BlueskyAuthenticationOptions>(BlueskyAuthenticationDefaults.AuthenticationScheme)
            .Configure<ILoggerFactory>((options, loggerFactory) =>
            {
                options.IdentityStore = new SqliteIdentityStore(
                    connectionString: connectionString,
                    entryTimeToLive: options.IdentityStoreEntryTimeToLive ?? options.ExpireTimeSpan,
                    refreshLockLength: options.RefreshLockLength,
                    loggerFactory: loggerFactory);
                options.CorrelationStateCache = new SqliteCorrelationStateCache(
                    connectionString: connectionString,
                    loggerFactory: loggerFactory);
            });
    }
}
