// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;
using idunno.Bluesky.Labeler.Signing;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace idunno.Bluesky.AspNet.Labeler;

/// <summary>Installs opt-in administration adapters without changing public label distribution.</summary>
public static class LabelerAdministrationExtensions
{
    private static readonly TimeSpan s_defaultMaximumServiceTokenLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Registers administration with mandatory provider-backed team and issuance boundaries.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="audience">The exact DID service reference for administrative service tokens.</param>
    /// <param name="signingKey">The established caller-owned label signing key.</param>
    /// <param name="httpClient">The caller-owned <see cref="HttpClient"/> used for identity and repository requests.</param>
    /// <param name="maximumServiceTokenLifetime">The maximum accepted service-token lifetime. The default is 15 minutes.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumServiceTokenLifetime"/> is zero or negative.</exception>
    /// <exception cref="InvalidOperationException">Storage, policy or administration registration is missing or ambiguous.</exception>
    /// <remarks>
    /// <para>Initialize the database and bootstrap explicitly before accepting commands.
    /// Keys and clients are borrowed, not disposed. No permissive authorizer or HTTP bootstrap is installed.</para>
    /// <para><paramref name="httpClient"/> is used as supplied; its handler must enforce SSRF protection for
    /// destinations resolved from handles and DID documents. A client without those protections can connect to
    /// loopback, link-local or private network addresses, including cloud metadata services. A client created by
    /// an <see cref="IHttpClientFactory"/> registered with
    /// <see cref="idunno.AtProto.ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/> has the library's
    /// connection-time SSRF protections; custom handlers must provide equivalent protections.</para>
    /// <para>Disable automatic redirects on the handler. A handler that follows redirects can send a request to
    /// a disallowed destination before this API can inspect the response.</para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The overloads select between a borrowed single key and a host-owned key ring, which cannot be represented by one unambiguous parameter type.")]
    public static IServiceCollection AddLabelerAdministration(
        this IServiceCollection services,
        AtProtoServiceReference audience,
        LabelSigningKey signingKey,
        HttpClient httpClient,
        TimeSpan? maximumServiceTokenLifetime = null)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        return AddLabelerAdministration(
            services: services,
            audience: audience,
            signingKeyRing: new FixedLabelSigningKeyRing(signingKey),
            httpClient: httpClient,
            maximumServiceTokenLifetime: maximumServiceTokenLifetime);
    }

    /// <summary>Registers administration with a host-owned key ring for issuance and coordinated key rotation.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="audience">The exact DID service reference for administrative service tokens.</param>
    /// <param name="signingKeyRing">The host-owned key ring, including the active and preinstalled replacement keys.</param>
    /// <param name="httpClient">The caller-owned <see cref="HttpClient"/> used for identity and repository requests.</param>
    /// <param name="maximumServiceTokenLifetime">The maximum accepted service-token lifetime. The default is 15 minutes.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumServiceTokenLifetime"/> is zero or negative.</exception>
    /// <exception cref="InvalidOperationException">Storage, policy or administration registration is missing or ambiguous.</exception>
    /// <remarks>
    /// <para>The key ring owns its keys and persists the active key identity. Do not transfer private key material
    /// through administration requests. Initialize the database and bootstrap explicitly before accepting commands.</para>
    /// <para><paramref name="httpClient"/> is used as supplied; its handler must enforce SSRF protection for
    /// destinations resolved from handles and DID documents. A client without those protections can connect to
    /// loopback, link-local or private network addresses, including cloud metadata services. A client created by
    /// an <see cref="IHttpClientFactory"/> registered with
    /// <see cref="idunno.AtProto.ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/> has the library's
    /// connection-time SSRF protections; custom handlers must provide equivalent protections.</para>
    /// <para>Disable automatic redirects on the handler. A handler that follows redirects can send a request to
    /// a disallowed destination before this API can inspect the response.</para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The overloads select between a borrowed single key and a host-owned key ring, which cannot be represented by one unambiguous parameter type.")]
    public static IServiceCollection AddLabelerAdministration(
        this IServiceCollection services,
        AtProtoServiceReference audience,
        ILabelSigningKeyRing signingKeyRing,
        HttpClient httpClient,
        TimeSpan? maximumServiceTokenLifetime = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(signingKeyRing);
        ArgumentNullException.ThrowIfNull(httpClient);
        return RegisterAdministration(
            services: services,
            audience: audience,
            signingKeyRing: signingKeyRing,
            httpClient: httpClient,
            maximumServiceTokenLifetime: maximumServiceTokenLifetime);
    }

    /// <summary>Registers keyless administration for a permanently retired labeler.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="audience">The exact administrative service audience.</param>
    /// <param name="httpClient">The caller-owned <see cref="HttpClient"/> used for identity and repository requests.</param>
    /// <returns>The service collection.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The provider registrations are missing or ambiguous, or signing keys are registered when the services are constructed.</exception>
    /// <remarks>
    /// <para>The host must verify durable retirement and completed publication before starting.
    /// This registration never supplies a dummy signing key or permits label issuance.
    /// Registering an <see cref="ILabelSigningKeyRing"/> conflicts with this explicit role and is rejected at service construction.</para>
    /// <para><paramref name="httpClient"/> is used as supplied; its handler must enforce SSRF protection for
    /// destinations resolved from handles and DID documents. A client without those protections can connect to
    /// loopback, link-local or private network addresses, including cloud metadata services. A client created by
    /// an <see cref="IHttpClientFactory"/> registered with
    /// <see cref="idunno.AtProto.ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/> has the library's
    /// connection-time SSRF protections; custom handlers must provide equivalent protections.</para>
    /// <para>Disable automatic redirects on the handler. A handler that follows redirects can send a request to
    /// a disallowed destination before this API can inspect the response.</para>
    /// </remarks>
    public static IServiceCollection AddKeylessLabelerAdministration(
        this IServiceCollection services,
        AtProtoServiceReference audience,
        HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(httpClient);
        return RegisterAdministration(
            services: services,
            audience: audience,
            signingKeyRing: null,
            httpClient: httpClient,
            maximumServiceTokenLifetime: null);
    }

    /// <summary>Shares the same provider-backed boundary between signing and explicitly keyless retired hosts.</summary>
    private static IServiceCollection RegisterAdministration(
        IServiceCollection services,
        AtProtoServiceReference audience,
        ILabelSigningKeyRing? signingKeyRing,
        HttpClient httpClient,
        TimeSpan? maximumServiceTokenLifetime)
    {
        TimeSpan lifetimeLimit = maximumServiceTokenLifetime ?? s_defaultMaximumServiceTokenLifetime;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetimeLimit, TimeSpan.Zero);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(AdministrationDispatcher)) ||
            services.Count(descriptor => descriptor.ServiceType == typeof(ILabelStore)) != 1 ||
            services.Count(descriptor => descriptor.ServiceType == typeof(ILabelAdministrationStore)) != 1 ||
            services.Count(descriptor => descriptor.ServiceType == typeof(ILabelMaintenanceStore)) != 1 ||
            services.Count(descriptor => descriptor.ServiceType == typeof(ILabelIssuancePolicyProvider)) != 1)
        {
            throw new InvalidOperationException("Register exactly one administrative store and policy, and register administration once.");
        }

        services.AddLogging();
        services.AddOptions<LabelerAdministrationOptions>()
            .Validate(
                options => options.RequestsPerMinutePerPeer is >= 1 and <= 100000 &&
                    options.MaximumConcurrentRequestsPerPeer is >= 1 and <= 1024 &&
                    options.MaximumTrackedPeers is >= 1 and <= 65536 &&
                    options.MaximumDenialAuditsPerMinute is >= 1 and <= 1_000_000,
                "Remote administration requires bounded positive request, concurrency, peer and denial audit limits.")
            .Validate(
                options => options.HasValidPlainHttpIssuanceNetworks(),
                "Every LabelerAdministration:PlainHttpIssuanceNetworks entry must be a network in CIDR notation, such as 10.110.0.0/20.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<RemoteAdministrationAdmission>();
        services.TryAddSingleton<OzoneTeamPresence>();
        services.AddSingleton(new AdministrationConfiguration(
            AdministrationAudience: audience,
            IssuanceAudience: new AtProtoServiceReference(audience.Did, Audience.Issuance),
            HttpClient: httpClient,
            MaximumServiceTokenLifetime: lifetimeLimit));
        if (signingKeyRing is not null)
        {
            services.AddSingleton(signingKeyRing);
        }
        services.AddSingleton(provider =>
        {
            ILabelStore store = provider.GetRequiredService<ILabelStore>();
            ILabelAdministrationStore administration = provider.GetRequiredService<ILabelAdministrationStore>();
            if (!ReferenceEquals(store, administration))
            {
                throw new InvalidOperationException("Team authorization and label decisions must use the same provider instance.");
            }

            return new AdministrationDispatcher(
                store: store,
                administration: administration,
                maintenance: provider.GetRequiredService<ILabelMaintenanceStore>(),
                httpClient: httpClient,
                signingKeyRing: ResolveSigningRole(provider, signingKeyRing),
                policy: provider.GetRequiredService<ILabelIssuancePolicyProvider>(),
                publicEndpoint: provider.GetService<LabelerHostingOptions>()?.PublicEndpoint,
                clock: provider.GetRequiredService<TimeProvider>(),
                host: provider.GetService<LabelerHost>(),
                retirementWorker: provider.GetRequiredService<RetirementWorker>());
        });
        services.AddHostedService(provider => new PolicyWithdrawalWorker(
            dispatcher: provider.GetRequiredService<AdministrationDispatcher>(),
            clock: provider.GetRequiredService<TimeProvider>(),
            logger: provider.GetRequiredService<ILogger<PolicyWithdrawalWorker>>()));
        services.AddSingleton(provider => new RetirementWorker(
            store: provider.GetRequiredService<ILabelStore>(),
            keys: ResolveSigningRole(provider, signingKeyRing),
            host: provider.GetService<LabelerHost>(),
            clock: provider.GetRequiredService<TimeProvider>(),
            logger: provider.GetRequiredService<ILogger<RetirementWorker>>()));
        services.AddHostedService(provider => provider.GetRequiredService<RetirementWorker>());
        return services;
    }

    /// <summary>Preserves the explicitly selected role regardless of key registrations added before or after administration.</summary>
    private static ILabelSigningKeyRing? ResolveSigningRole(IServiceProvider provider, ILabelSigningKeyRing? configured)
    {
        ILabelSigningKeyRing? registered = provider.GetService<ILabelSigningKeyRing>();
        if (configured is null && registered is not null)
        {
            throw new InvalidOperationException("Explicitly keyless administration cannot be combined with a signing-key ring.");
        }

        return configured is null ? null : registered;
    }

    /// <summary>Provides a nonrotating adapter for the legacy single-key registration overload.</summary>
    private sealed class FixedLabelSigningKeyRing(LabelSigningKey signingKey) : ILabelSigningKeyRing
    {
        private const string KeyId = "configured";

        /// <inheritdoc/>
        public string ActiveKeyId => KeyId;

        /// <inheritdoc/>
        public LabelSigningKey GetSigningKey(string keyId) =>
            keyId == KeyId ? signingKey : throw new KeyNotFoundException("The configured single signing key has no replacement.");

        /// <inheritdoc/>
        public string GetPublicKeyMultibase(string keyId) =>
            keyId == KeyId ? signingKey.ExportPublicKeyMultibase() : throw new KeyNotFoundException("The configured single signing key has no replacement.");

        /// <inheritdoc/>
        public Task ActivateAsync(string keyId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (keyId != KeyId)
            {
                throw new KeyNotFoundException("The configured single signing key cannot activate a replacement.");
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Maps HTTPS administration methods using exact-audience service authentication.</summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <param name="remoteEnabled">An optional fixed route setting for every mapped route. When <see langword="null"/>, administration routes use the current monitored <see cref="LabelerAdministrationOptions.RemoteMode"/> setting, which takes precedence over the legacy <see cref="LabelerAdministrationOptions.RemoteEnabled"/> setting, and issuance routes use <see cref="LabelerAdministrationOptions.IssuanceMode"/> when it is configured.</param>
    /// <returns>The endpoint route builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <see langword="null"/>.</exception>
    /// <remarks><para>Remote administration is disabled by default. When <paramref name="remoteEnabled"/> is <see langword="false"/>,
    /// no remote routes are mapped. When it is <see langword="null"/>, mapped remote routes consult monitored options on each request:
    /// a configured <see cref="RemoteAdministrationMode"/> takes precedence, otherwise the legacy
    /// <see cref="LabelerAdministrationOptions.RemoteEnabled"/> value controls access. The <c>dev.idunno.labeler.issuance</c> routes use
    /// <see cref="LabelerAdministrationOptions.IssuanceMode"/> when it is configured, and otherwise follow the same mode. The
    /// <see cref="RemoteAdministrationMode.WebUiControlled"/> mode additionally requires the durable owner-controlled switch.
    /// Local administration remains available in every mode.
    /// Only service JWTs on requests where <see cref="HttpRequest.IsHttps"/> is <see langword="true"/> are accepted, except that
    /// issuance requests sent directly, without forwarding headers, from a network in
    /// <see cref="LabelerAdministrationOptions.PlainHttpIssuanceNetworks"/> may use unencrypted HTTP.
    /// For TLS-terminating proxies, call ASP.NET Core's <c>UseForwardedHeaders</c> before mapping endpoints and
    /// configure its trusted proxies and forward limit. Browser OAuth cookies and PDS OAuth
    /// tokens do not grant access.</para></remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S6667:Logging in a catch clause should pass the caught exception as a parameter",
        Justification = "Untrusted authentication and JSON exceptions may contain sensitive input; log only their category.")]
    public static IEndpointRouteBuilder MapLabelerAdministration(
        this IEndpointRouteBuilder endpoints,
        bool? remoteEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (remoteEnabled is false)
        {
            return endpoints;
        }

        AdministrationDispatcher dispatcher = endpoints.ServiceProvider.GetRequiredService<AdministrationDispatcher>();
        IOptionsMonitor<LabelerAdministrationOptions> remoteOptions =
            endpoints.ServiceProvider.GetRequiredService<IOptionsMonitor<LabelerAdministrationOptions>>();
        AdministrationConfiguration configuration = endpoints.ServiceProvider.GetRequiredService<AdministrationConfiguration>();
        ILabelAdministrationStore store = endpoints.ServiceProvider.GetRequiredService<ILabelAdministrationStore>();
        TimeProvider clock = endpoints.ServiceProvider.GetRequiredService<TimeProvider>();
        ILogger logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("LabelerAdministration");
        foreach (string method in AdministrationDispatcher.s_getMethods)
        {
            Task handler(HttpContext context) => HandleRequestAsync(
                context: context, method: method, serviceNamespace: "admin", audience: configuration.AdministrationAudience,
                isPost: false, dispatcher: dispatcher, configuration: configuration,
                remoteOptions: remoteOptions, fixedRemoteEnabled: remoteEnabled,
                store: store, clock: clock, logger: logger);
            endpoints.MapGet("/xrpc/dev.idunno.labeler.admin." + method, handler).AllowAnonymous();
        }

        foreach (string method in AdministrationDispatcher.s_postMethods)
        {
            Task handler(HttpContext context) => HandleRequestAsync(
                context: context, method: method, serviceNamespace: "admin", audience: configuration.AdministrationAudience,
                isPost: true, dispatcher: dispatcher, configuration: configuration,
                remoteOptions: remoteOptions, fixedRemoteEnabled: remoteEnabled,
                store: store, clock: clock, logger: logger);
            endpoints.MapPost("/xrpc/dev.idunno.labeler.admin." + method, handler).AllowAnonymous();
        }

        foreach (string method in new[] { "getOperationReceipt", "getAvailableLabels", "getIssuanceStatus" })
        {
            Task handler(HttpContext context) => HandleRequestAsync(
                context: context, method: method, serviceNamespace: "issuance", audience: configuration.IssuanceAudience,
                isPost: false, dispatcher: dispatcher, configuration: configuration,
                remoteOptions: remoteOptions, fixedRemoteEnabled: remoteEnabled,
                store: store, clock: clock, logger: logger);
            endpoints.MapGet("/xrpc/dev.idunno.labeler.issuance." + method, handler).AllowAnonymous();
        }

        foreach (string method in new[] { "issueLabel", "negateLabel" })
        {
            Task handler(HttpContext context) => HandleRequestAsync(
                context: context, method: method, serviceNamespace: "issuance", audience: configuration.IssuanceAudience,
                isPost: true, dispatcher: dispatcher, configuration: configuration,
                remoteOptions: remoteOptions, fixedRemoteEnabled: remoteEnabled,
                store: store, clock: clock, logger: logger);
            endpoints.MapPost("/xrpc/dev.idunno.labeler.issuance." + method, handler).AllowAnonymous();
        }

        return endpoints;
    }

    /// <summary>Authenticates one fixed-method route and dispatches its bounded request.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S6667:Logging in a catch clause should pass the caught exception as a parameter",
        Justification = "Untrusted authentication and JSON exceptions may contain sensitive input; log only their category.")]
    private static async Task HandleRequestAsync(
        HttpContext context,
        string method,
        string serviceNamespace,
        AtProtoServiceReference audience,
        bool isPost,
        AdministrationDispatcher dispatcher,
        AdministrationConfiguration configuration,
        IOptionsMonitor<LabelerAdministrationOptions> remoteOptions,
        bool? fixedRemoteEnabled,
        ILabelAdministrationStore store,
        TimeProvider clock,
        ILogger logger)
        => await HandleRemoteRequestAsync(
            context: context,
            method: new("dev.idunno.labeler." + serviceNamespace + "." + method),
            ozone: false,
            issuance: serviceNamespace == "issuance",
            audience: audience,
            configuration: configuration,
            remoteOptions: remoteOptions,
            fixedRemoteEnabled: fixedRemoteEnabled,
            store: store,
            clock: clock,
            logger: logger,
            dispatch: caller => ReadAndDispatchAsync(
                context: context,
                method: method,
                isPost: isPost,
                dispatcher: dispatcher,
                caller: caller),
            write: serviceNamespace == "issuance"
                ? (responseContext, response, status) => WriteIssuanceResponseAsync(
                    responseContext,
                    method,
                    response,
                    status)
                : WriteResponseAsync).ConfigureAwait(false);

    /// <summary>Headers that show a request passed through a proxy, before or after forwarded-header processing.</summary>
    private static readonly string[] s_forwardingHeaders =
    [
        "Forwarded",
        "X-Forwarded-For",
        "X-Forwarded-Proto",
        "X-Forwarded-Host",
        "X-Original-For",
        "X-Original-Proto",
        "X-Original-Host"
    ];

    /// <summary>
    /// Determines whether an unencrypted request comes straight from a configured private network rather than through a proxy.
    /// </summary>
    /// <remarks><para>Any forwarding header disqualifies the request, so traffic relayed by a public TLS-terminating proxy can't use the
    /// exception even when the proxy's own address is inside a configured network. Without forwarding headers, forwarded-header
    /// processing leaves the connection's peer address unchanged.</para></remarks>
    private static bool IsDirectPrivateNetworkRequest(HttpContext context, LabelerAdministrationOptions options)
        => !s_forwardingHeaders.Any(context.Request.Headers.ContainsKey) &&
            options.AllowsPlainHttpIssuanceFrom(context.Connection.RemoteIpAddress);

    /// <summary>
    /// Records an invocation-denial audit row. Denials of unauthenticated callers draw from a process-wide per-minute budget; once it is exhausted,
    /// individual rows are suppressed and the first suppression in each window is logged.
    /// Invocation-denial rows for authenticated callers do not consume the budget.
    /// </summary>
    /// <returns>The audit result, or <see langword="null"/> when the denial was suppressed by the budget.</returns>
    private static async Task<LabelServiceResult<LabelAdministrationReceipt>?> RecordBudgetedDenialAsync(
        HttpContext context,
        ILabelAdministrationStore store,
        ILogger logger,
        LabelerAdministrationOptions options,
        string reason,
        LabelAdministrationCaller? caller)
    {
        if (caller is null &&
            !context.RequestServices.GetRequiredService<RemoteAdministrationAdmission>()
                .TryReserveDenialAudit(options, out bool firstSuppression))
        {
            if (firstSuppression)
            {
                AdministrationLog.DenialAuditSuppressed(logger, options.MaximumDenialAuditsPerMinute);
            }

            return null;
        }

        return await store.RecordAdministrationDenialAsync(
            reason: reason,
            caller: caller,
            cancellationToken: context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Shares transport, replay, live remote-switch and denial-audit enforcement between native and Ozone routes.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S6667:Logging in a catch clause should pass the caught exception as a parameter",
        Justification = "Untrusted authentication and JSON exceptions may contain sensitive input; log only their category.")]
    internal static async Task HandleRemoteRequestAsync(
        HttpContext context,
        Nsid method,
        bool ozone,
        bool issuance,
        AtProtoServiceReference? audience,
        AdministrationConfiguration configuration,
        IOptionsMonitor<LabelerAdministrationOptions> remoteOptions,
        bool? fixedRemoteEnabled,
        ILabelAdministrationStore store,
        TimeProvider clock,
        ILogger logger,
        Func<LabelAdministrationCaller, Task<AdministrationResponse>> dispatch,
        Func<HttpContext, AdministrationResponse, int, Task> write)
    {
        LabelerAdministrationOptions currentOptions = remoteOptions.CurrentValue;
        RemoteAdministrationMode mode = fixedRemoteEnabled switch
        {
            true => RemoteAdministrationMode.Enabled,
            false => RemoteAdministrationMode.Disabled,
            null => issuance ? currentOptions.EffectiveIssuanceMode() : currentOptions.EffectiveRemoteMode()
        };
        if (!Enum.IsDefined(mode) || mode == RemoteAdministrationMode.Disabled)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.Headers.CacheControl = "no-store";
            return;
        }

        using IDisposable? admission = context.RequestServices.GetRequiredService<RemoteAdministrationAdmission>()
            .TryAcquire(context.Connection.RemoteIpAddress, currentOptions);
        if (admission is null)
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.RetryAfter = "60";
            await write(
                context,
                new(false, "RateLimitExceeded", "Remote administration admission is temporarily exhausted."),
                StatusCodes.Status429TooManyRequests).ConfigureAwait(false);
            return;
        }

        // CodeQL cs/user-controlled-bypass is a false positive here: insecure requests return a denial,
        // never dispatch; HTTPS requests still require service-token authentication and team authorization.
        if (!context.Request.IsHttps && !(issuance && IsDirectPrivateNetworkRequest(context, currentOptions)))
        {
            AdministrationResponse transportResponse = new(false, "HttpsRequired", "HTTPS is required.");
            int transportStatus = StatusCodes.Status403Forbidden;
            LabelServiceResult<LabelAdministrationReceipt>? audit = await RecordBudgetedDenialAsync(
                context,
                store,
                logger,
                currentOptions,
                reason: "Insecure transport rejected.",
                caller: null).ConfigureAwait(false);
            if (audit is { Succeeded: false })
            {
                transportResponse = new(false, "ServiceUnavailable", "The required denial audit could not be persisted.");
                transportStatus = StatusCodes.Status503ServiceUnavailable;
            }

            await write(context, transportResponse, transportStatus).ConfigureAwait(false);
            return;
        }

        AdministrationResponse response;
        int status;
        LabelAdministrationCaller? authenticatedCaller = null;
        bool authenticationRequired = false;
        try
        {
            string header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length > 16384)
            {
                authenticationRequired = !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
                throw new InvalidDataException("A service authentication token is required.");
            }

            ServiceAuthenticationResult authentication = ozone
                ? await ServiceAuthentication.VerifyOzoneAdministrationAsync(
                    token: header[7..],
                    labeler: configuration.AdministrationAudience.Did,
                    method: method,
                    httpClient: configuration.HttpClient,
                    timeProvider: clock,
                    cancellationToken: context.RequestAborted,
                    maximumLifetime: configuration.MaximumServiceTokenLifetime).ConfigureAwait(false)
                : await ServiceAuthentication.VerifyAsync(
                    token: header[7..],
                    audience: audience ?? configuration.AdministrationAudience,
                    method: method,
                    httpClient: configuration.HttpClient,
                    timeProvider: clock,
                    cancellationToken: context.RequestAborted,
                    maximumLifetime: configuration.MaximumServiceTokenLifetime).ConfigureAwait(false);
            LabelServiceResult<LabelAdministrationCaller> caller = await store.AuthenticateServiceAsync(authentication, context.RequestAborted).ConfigureAwait(false);
            if (!caller.Succeeded)
            {
                response = new(false, caller.Error.Code.ToString(), caller.Error.Message);
            }
            else
            {
                authenticatedCaller = caller.Result;
                if (mode == RemoteAdministrationMode.WebUiControlled)
                {
                    LabelServiceResult<LabelRemoteAdministrationStatus> remoteStatus = await store.GetRemoteAdministrationStatusAsync(
                        caller: caller.Result,
                        cancellationToken: context.RequestAborted).ConfigureAwait(false);
                    if (!remoteStatus.Succeeded)
                    {
                        response = new(false, remoteStatus.Error.Code.ToString(), remoteStatus.Error.Message);
                    }
                    else if (!remoteStatus.Result.Enabled)
                    {
                        response = new(false, "RemoteAdministrationDisabled", "Remote administration is disabled by the labeler owner.");
                    }
                    else
                    {
                        response = await dispatch(caller.Result).ConfigureAwait(false);
                    }
                }
                else
                {
                    response = await dispatch(caller.Result).ConfigureAwait(false);
                }
            }

            status = ResponseStatus(response);
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidDataException)
        {
            AdministrationLog.Rejected(logger, exception.GetType().Name);
            response = authenticationRequired
                ? new(false, "AuthenticationRequired", "A valid bearer token is required.")
                : new(false, "InvalidToken", "Authentication failed or the message exceeds its bounds.");
            status = StatusCodes.Status401Unauthorized;
        }
        catch (Exception exception) when (ModerationWire.IsMalformedInput(exception) || exception is OverflowException)
        {
            AdministrationLog.Rejected(logger, exception.GetType().Name);
            response = new(false, "InvalidRequest", "The administrative input is invalid.");
            status = StatusCodes.Status400BadRequest;
        }
        catch (HttpRequestException)
        {
            AdministrationLog.Rejected(logger, "identity-unavailable");
            response = new(false, "ServiceUnavailable", "Identity verification is unavailable.");
            status = StatusCodes.Status503ServiceUnavailable;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            AdministrationLog.Rejected(logger, "identity-timeout");
            response = new(false, "ServiceUnavailable", "Identity verification timed out.");
            status = StatusCodes.Status503ServiceUnavailable;
        }

        if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status400BadRequest)
        {
            LabelServiceResult<LabelAdministrationReceipt>? audit = await RecordBudgetedDenialAsync(
                context,
                store,
                logger,
                currentOptions,
                reason: status == StatusCodes.Status401Unauthorized ? "Authentication rejected." : "Malformed administrative invocation.",
                caller: authenticatedCaller).ConfigureAwait(false);
            if (audit is { Succeeded: false })
            {
                response = new(false, "ServiceUnavailable", "The required denial audit could not be persisted.");
                status = StatusCodes.Status503ServiceUnavailable;
            }
        }

        await write(context, response, status).ConfigureAwait(false);
    }

    /// <summary>Reads one method-bound request only after its caller has been authenticated.</summary>
    private static async Task<AdministrationResponse> ReadAndDispatchAsync(
        HttpContext context,
        string method,
        bool isPost,
        AdministrationDispatcher dispatcher,
        LabelAdministrationCaller caller)
    {
        AdministrationCommand command;
        if (isPost)
        {
            byte[] body = await AdministrationWire.ReadAsync(
                context.Request.Body, AdministrationWire.MaximumRequestBytes, context.RequestAborted).ConfigureAwait(false);
            command = JsonSerializer.Deserialize(body, AdministrationJsonContext.Default.AdministrationCommand)
                ?? throw new JsonException("The command is null.");
            command.Validate();
            if (command.Method.Length != 0 && command.Method != method)
            {
                throw new JsonException("The body method does not match the authenticated endpoint.");
            }

            command = command with { Method = method };
        }
        else
        {
            string[] allowedQueryParameters = method switch
            {
                "getAvailableLabels" => ["cid", "reason", "target"],
                "getAuditTargets" => ["sequence", "afterOrdinal", "limit", "reason"],
                "getIssuanceStatus" => ["reason"],
                _ => ["afterSequence", "limit", "operationId", "reason"]
            };
            if (context.Request.QueryString.Value?.Length > 2048 ||
                context.Request.Query.Any(pair => pair.Value.Count != 1 ||
                    !allowedQueryParameters.Contains(pair.Key, StringComparer.Ordinal)))
            {
                throw new JsonException("The query parameters are invalid.");
            }

            command = new(
                Method: method,
                OperationId: context.Request.Query["operationId"].ToString(),
                Reason: context.Request.Query["reason"].ToString() is { Length: > 0 } reason ? reason : "Administrative inspection.",
                Target: context.Request.Query["target"].ToString(),
                Cid: context.Request.Query.ContainsKey("cid") ? context.Request.Query["cid"].ToString() : null,
                AfterSequence: context.Request.Query.ContainsKey("afterSequence") ? long.Parse(context.Request.Query["afterSequence"].ToString(), System.Globalization.CultureInfo.InvariantCulture) : 0,
                Limit: context.Request.Query.ContainsKey("limit") ? int.Parse(context.Request.Query["limit"].ToString(), System.Globalization.CultureInfo.InvariantCulture) : AdministrationCommand.MaximumAuditPageSize,
                AuditSequence: context.Request.Query.ContainsKey("sequence") ? long.Parse(context.Request.Query["sequence"].ToString(), System.Globalization.CultureInfo.InvariantCulture) : null,
                AfterOrdinal: context.Request.Query.ContainsKey("afterOrdinal") ? int.Parse(context.Request.Query["afterOrdinal"].ToString(), System.Globalization.CultureInfo.InvariantCulture) : 0);
        }

        return await dispatcher.DispatchAsync(caller, command, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Writes a bounded administrative response with no-store caching.</summary>
    /// <param name="context">The response context.</param>
    /// <param name="response">The administrative result.</param>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>An asynchronous operation.</returns>
    private static async Task WriteResponseAsync(HttpContext context, AdministrationResponse response, int status)
    {
        byte[] payload = AdministrationWire.SerializeResponse(response, out response);
        if (response.Error == "ResponseTooLarge")
        {
            status = StatusCodes.Status503ServiceUnavailable;
        }

        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        if (status == StatusCodes.Status401Unauthorized)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }

        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Writes an issuance result or standard AT Protocol error without the administration envelope.</summary>
    private static async Task WriteIssuanceResponseAsync(
        HttpContext context,
        string method,
        AdministrationResponse response,
        int status)
    {
        byte[] payload;
        if (status is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices)
        {
            payload = method switch
            {
                "issueLabel" or "negateLabel" or "getOperationReceipt" => SerializeIssuanceReceipt(response),
                "getAvailableLabels" => SerializeAvailableLabels(response),
                "getIssuanceStatus" => SerializeIssuanceStatus(response),
                _ => throw new InvalidOperationException("The issuance response method is not supported.")
            };
        }
        else
        {
            payload = SerializeAtProtoError(
                error: status switch
                {
                    StatusCodes.Status401Unauthorized when response.Error == "AuthenticationRequired" => "AuthenticationRequired",
                    StatusCodes.Status403Forbidden => "Forbidden",
                    _ => response.Error ?? "UnknownError"
                },
                message: response.Message ?? "The request could not be completed.");
        }

        if (payload.Length > AdministrationWire.MaximumResponseBytes)
        {
            status = StatusCodes.Status503ServiceUnavailable;
            payload = SerializeAtProtoError(
                error: "ResponseTooLarge",
                message: "The result is too large to return. Request a smaller response.");
        }

        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        if (status == StatusCodes.Status401Unauthorized)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }

        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Serializes the bounded receipt projection returned by label mutations and receipt lookups.</summary>
    private static byte[] SerializeIssuanceReceipt(AdministrationResponse response)
    {
        if (response.OperationId is null || response.Changed is not { } changed)
        {
            throw new InvalidDataException("The successful issuance response has no operation receipt.");
        }

        IssuanceOperationReceiptResponse receipt = new(
            OperationId: response.OperationId,
            Sequence: response.Sequence,
            Changed: changed);
        return JsonSerializer.SerializeToUtf8Bytes(
            receipt,
            AdministrationJsonContext.Default.IssuanceOperationReceiptResponse);
    }

    /// <summary>Serializes the bounded policy-label projection returned by available-label queries.</summary>
    private static byte[] SerializeAvailableLabels(AdministrationResponse response)
    {
        if (response.Moderation?.LabelChoices is null)
        {
            throw new InvalidDataException("The successful available-label response has no label choices.");
        }

        IssuanceAvailableLabelsResponse availableLabels = new(
            Moderation: response.Moderation,
            Target: response.Target);
        return JsonSerializer.SerializeToUtf8Bytes(
            availableLabels,
            AdministrationJsonContext.Default.IssuanceAvailableLabelsResponse);
    }

    /// <summary>Serializes the caller's role and the active account and record issuance permissions.</summary>
    private static byte[] SerializeIssuanceStatus(AdministrationResponse response)
    {
        if (response.IssuanceStatus is null)
        {
            throw new InvalidDataException("The successful issuance status response has no status.");
        }

        return JsonSerializer.SerializeToUtf8Bytes(
            response.IssuanceStatus,
            AdministrationJsonContext.Default.IssuanceStatusView);
    }

    /// <summary>Serializes the standard AT Protocol error body for one failed issuance request.</summary>
    private static byte[] SerializeAtProtoError(string error, string message) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new AtErrorDetail(error, message),
            AdministrationJsonContext.Default.AtErrorDetail);

    /// <summary>Maps classified service outcomes without collapsing denials into successful empty responses.</summary>
    internal static int ResponseStatus(AdministrationResponse response) => response.Error switch
    {
        null => StatusCodes.Status200OK,
        "ModerationDisabled" => StatusCodes.Status404NotFound,
        "RemoteAdministrationDisabled" => StatusCodes.Status404NotFound,
        "Unauthorized" => StatusCodes.Status403Forbidden,
        "StorageUnavailable" or "OutcomeUnknown" or "ServiceUnavailable" or "ResponseTooLarge" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest
    };
}

/// <summary>Retains trusted configured service identity independently from incoming request headers.</summary>
internal sealed record AdministrationConfiguration(
    AtProtoServiceReference AdministrationAudience,
    AtProtoServiceReference IssuanceAudience,
    HttpClient HttpClient,
    TimeSpan MaximumServiceTokenLifetime);
