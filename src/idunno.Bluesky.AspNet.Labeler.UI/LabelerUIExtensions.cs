// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Security;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers the optional Xenon Razor Pages administration UI.</summary>
public static class LabelerUIExtensions
{
    /// <summary>Adds the Xenon administration pages to an ASP.NET Core application.</summary>
    /// <param name="services">The service collection with labeler administration already registered.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Labeler administration has not been registered.</exception>
    /// <remarks><para>Also register Bluesky authentication and its sign-in UI, call authentication and
    /// authorization middleware, and map Razor Pages. Administrative pages require an authenticated
    /// Bluesky DID; provider-backed team membership and permissions are checked again for each operation.
    /// Terms, privacy notices and acknowledgements are publicly accessible.</para></remarks>
    public static IServiceCollection AddLabelerUI(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(idunno.Bluesky.AspNet.Labeler.AdministrationDispatcher)))
        {
            throw new InvalidOperationException("Register labeler administration before adding the Xenon UI.");
        }

        services.TryAddSingleton(serviceProvider =>
        {
            Uri? origin = serviceProvider.GetService<idunno.Bluesky.AspNet.Labeler.LabelerHostingOptions>()?.PublicEndpoint;
            return new idunno.Bluesky.AspNet.Labeler.LabelerEmailUiLink(
                origin is null ? null : new Uri(origin, "/Xenon/"));
        });
        services.AddOptions<idunno.Bluesky.AspNet.Labeler.UI.OperatorNoticeFiles>()
            .BindConfiguration("LabelerUI");
        services.TryAddSingleton<idunno.Bluesky.AspNet.Labeler.UI.OperatorNoticeContent>();
        services.AddHostedService<idunno.Bluesky.AspNet.Labeler.UI.OperatorNoticeContentStartupService>();
        services.AddRazorPages(options =>
        {
            options.Conventions.AddAreaFolderApplicationModelConvention(
                "Bluesky",
                "/",
                model =>
                {
                    model.Filters.Add(new idunno.Bluesky.AspNet.Labeler.UI.AuthenticationLayoutFilter());
                    model.Filters.Add(new idunno.Bluesky.AspNet.Labeler.UI.LabelerUiSecurityHeadersFilter(
                        allowOAuthNavigation: model.ViewEnginePath == "/Login"));
                });
            options.Conventions.AuthorizeAreaFolder("Xenon", "/");
            options.Conventions.AllowAnonymousToAreaPage("Xenon", "/Terms");
            options.Conventions.AllowAnonymousToAreaPage("Xenon", "/Privacy");
            options.Conventions.AllowAnonymousToAreaPage("Xenon", "/Acknowledgements");
            options.Conventions.AllowAnonymousToAreaPage("Xenon", "/Policy/ClientMetadata");
            options.Conventions.AddAreaFolderApplicationModelConvention(
                "Xenon",
                "/",
                model =>
                {
                    model.Filters.Add(new idunno.Bluesky.AspNet.Labeler.UI.LabelerUiSecurityHeadersFilter(
                        allowOAuthNavigation: model.ViewEnginePath == "/Policy/Index"));
                    if (model.ViewEnginePath is not ("/Terms" or "/Privacy" or "/Acknowledgements" or "/Policy/ClientMetadata"))
                    {
                        model.Filters.Add(new ServiceFilterAttribute(typeof(idunno.Bluesky.AspNet.Labeler.UI.LabelerUiPageFilter)));
                    }
                });
        }).AddApplicationPart(typeof(LabelerUIExtensions).Assembly);
        services.AddScoped<idunno.Bluesky.AspNet.Labeler.UI.LabelerUiPageFilter>(
            serviceProvider => new idunno.Bluesky.AspNet.Labeler.UI.LabelerUiPageFilter(
                serviceProvider.GetRequiredService<idunno.Bluesky.AspNet.Labeler.UI.LabelerUiAdministration>()));
        services.TryAddScoped<idunno.Bluesky.AspNet.Labeler.UI.LabelerUiAdministration>(
            serviceProvider => new idunno.Bluesky.AspNet.Labeler.UI.LabelerUiAdministration(
                serviceProvider.GetRequiredService<idunno.Bluesky.Labeler.Administration.ILabelAdministrationStore>(),
                serviceProvider.GetRequiredService<idunno.Bluesky.Labeler.Storage.ILabelStore>(),
                serviceProvider.GetRequiredService<idunno.Bluesky.AspNet.Labeler.AdministrationDispatcher>()));
        services.TryAddSingleton<IDidHandleResolver>(serviceProvider => new DidHandleCache(new DidHandleCacheOptions
        {
            LoggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>(),
            Size = 10_000,
            ResolutionTimeout = TimeSpan.FromSeconds(5)
        }));
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<BlueskyAgentOptions>();
        services.AddOptions<BlueskyAuthenticationOptions>(idunno.Bluesky.AspNet.Labeler.UI.PolicyPublicationService.Scheme)
            .Configure<IServiceProvider>((publication, provider) =>
            {
                // Resolve only when these named options are created, not while constructing their monitor.
                BlueskyAuthenticationOptions website = provider.GetRequiredService<IOptionsMonitor<BlueskyAuthenticationOptions>>()
                    .Get(BlueskyAuthenticationDefaults.AuthenticationScheme);
                publication.DataProtectionProvider = website.DataProtectionProvider;
                publication.TimeProvider = website.TimeProvider;
                publication.CorrelationStateCache = website.CorrelationStateCache;
                publication.CorrelationStateCacheEvents = website.CorrelationStateCacheEvents;
                publication.CorrelationCookie.Path = "/Xenon/Policy";
            });
        services.TryAddScoped<idunno.Bluesky.AspNet.Labeler.UI.PolicyPublicationService>();
        services.AddHostedService(serviceProvider => new idunno.Bluesky.AspNet.Labeler.UI.HandleSearchIndexer(
            store: serviceProvider.GetRequiredService<idunno.Bluesky.Labeler.Storage.ILabelStore>(),
            resolver: serviceProvider.GetRequiredService<IDidHandleResolver>(),
            clock: serviceProvider.GetRequiredService<TimeProvider>(),
            logger: serviceProvider.GetRequiredService<ILogger<idunno.Bluesky.AspNet.Labeler.UI.HandleSearchIndexer>>()));
        services.AddHttpClient(idunno.Bluesky.AspNet.Labeler.UI.SubjectPreviewService.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.MaxResponseContentBufferSize = 524_288;
        }).ConfigurePrimaryHttpMessageHandler(() =>
        {
            SocketsHttpHandler handler = SsrfSocketsHttpHandlerFactory.Create(new SsrfOptions
            {
                ConnectTimeout = TimeSpan.FromSeconds(5)
            });
            handler.AllowAutoRedirect = false;
            handler.UseCookies = false;
            handler.MaxConnectionsPerServer = 8;
            handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
            return handler;
        });
        services.TryAddScoped<idunno.Bluesky.AspNet.Labeler.UI.SubjectPreviewService>(serviceProvider => new(
            clients: serviceProvider.GetRequiredService<IHttpClientFactory>(),
            loggerFactory: serviceProvider.GetRequiredService<ILoggerFactory>(),
            protection: serviceProvider.GetRequiredService<IDataProtectionProvider>(),
            clock: serviceProvider.GetRequiredService<TimeProvider>()));
        return services;
    }
}
