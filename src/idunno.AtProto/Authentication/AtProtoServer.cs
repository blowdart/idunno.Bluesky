// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

using idunno.AtProto.Authentication;
using idunno.AtProto.Authentication.Models;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    internal static readonly TimeSpan s_defaultServiceAuthExpiry = TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(5);

    // https://docs.bsky.app/docs/api/com-atproto-server-create-session
    private const string CreateSessionEndpoint = "/xrpc/com.atproto.server.createSession";

    // https://docs.bsky.app/docs/api/com-atproto-server-delete-session
    private const string DeleteSessionEndpoint = "/xrpc/com.atproto.server.deleteSession";

    // https://docs.bsky.app/docs/api/com-atproto-server-refresh-session
    private const string RefreshSessionEndpoint = "/xrpc/com.atproto.server.refreshSession";

    // https://docs.bsky.app/docs/api/com-atproto-server-get-session
    private const string GetSessionEndpoint = "/xrpc/com.atproto.server.getSession";

    // https://docs.bsky.app/docs/api/com-atproto-server-get-service-auth
    private const string GetServiceAuthEndpoint = "/xrpc/com.atproto.server.getServiceAuth";

    /// <summary>
    /// Create an authenticated session on the specified <paramref name="service"/>.
    /// </summary>
    /// <param name="identifier">The account identifier to authenticate with.</param>
    /// <param name="password">The account identifier to authenticate with.</param>
    /// <param name="authFactorToken">The multifactor authentication token to authenticate with.</param>
    /// <param name="service">The service to authenticate against.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Throw if <paramref name="identifier"/> or <paramref name="password"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">Throw if <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The allowTakendown overload is required and positional, so calls to this shipped overload cannot become ambiguous.")]
    public static async Task<AtProtoHttpResult<Session>> CreateSession(
        string identifier,
        string password,
        string? authFactorToken,
        Uri service,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default) =>
        await CreateSession(
            identifier: identifier,
            password: password,
            authFactorToken: authFactorToken,
            allowTakendown: false,
            service: service,
            httpClient: httpClient,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Create an authenticated session on the specified <paramref name="service"/>, optionally allowing sessions for taken down accounts.
    /// </summary>
    /// <param name="identifier">The account identifier to authenticate with.</param>
    /// <param name="password">The account identifier to authenticate with.</param>
    /// <param name="authFactorToken">The multifactor authentication token to authenticate with.</param>
    /// <param name="allowTakendown">
    /// <see langword="true"/> to ask the service to return a narrowly scoped session for a taken down account, instead of failing with
    /// an <c>AccountTakedown</c> error.
    /// </param>
    /// <param name="service">The service to authenticate against.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Throw if <paramref name="identifier"/> or <paramref name="password"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException">Throw if <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>A session created for a taken down account has limited scope; most authenticated requests made with it will fail.
    /// The returned session's status reports the account state.</para>
    /// <para><paramref name="allowTakendown"/> is only sent when it is <see langword="true"/>.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "allowTakendown is required and positional, so calls to the shipped overload cannot become ambiguous.")]
    public static async Task<AtProtoHttpResult<Session>> CreateSession(
        string identifier,
        string password,
        string? authFactorToken,
        bool allowTakendown,
        Uri service,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        AtProtoHttpClient<CreateSessionResponse> request = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        CreateSessionRequest loginRequestRecord = new()
        {
            Identifier = identifier,
            Password = password,
            AuthFactorToken = authFactorToken,
            AllowTakendown = allowTakendown ? true : null
        };

        AtProtoHttpResult<CreateSessionResponse> createSessionResponse = await request.Post(
            service,
            CreateSessionEndpoint,
            loginRequestRecord,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (createSessionResponse.Succeeded)
        {
            return new AtProtoHttpResult<Session>(
                result: new Session(createSessionResponse.Result),
                statusCode: createSessionResponse.StatusCode,
                httpResponseHeaders: createSessionResponse.HttpResponseHeaders,
                atErrorDetail: createSessionResponse.AtErrorDetail,
                rateLimit: createSessionResponse.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<Session>(
                null,
                statusCode: createSessionResponse.StatusCode,
                httpResponseHeaders: createSessionResponse.HttpResponseHeaders,
                atErrorDetail: createSessionResponse.AtErrorDetail,
                rateLimit: createSessionResponse.RateLimit);
        }
    }

    /// <summary>
    /// Deletes an authenticated session.
    /// </summary>
    /// <param name="refreshCredential">The refresh credentials to delete the session for.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request`.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="refreshCredential"/>'s refresh token is <see langword="null"/> or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="refreshCredential"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <remarks><para>Delete session requires the refresh token, not the access token.</para></remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public static async Task<AtProtoHttpResult<EmptyResponse>> DeleteSession(
        RefreshCredential refreshCredential,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(refreshCredential);
        ArgumentNullException.ThrowIfNull(httpClient);

        ArgumentException.ThrowIfNullOrWhiteSpace(refreshCredential.RefreshToken);

        AtProtoHttpClient<EmptyResponse> request = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        AtProtoHttpResult<EmptyResponse> response = await request.Post(
            service: refreshCredential.Service,
            endpoint: DeleteSessionEndpoint,
            credentials: refreshCredential,
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return response;
    }

    /// <summary>
    /// Refreshes an authenticated session.
    /// </summary>
    /// <param name="refreshCredential">The access credentials to use.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="refreshCredential"/>'s service.</param>
    /// <param name="credentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when the <paramref name="refreshCredential"/> has a <see langword="null"/> or whitespace refresh token.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="refreshCredential"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>The returned session contains the fields supplied by <c>refreshSession</c>; email fields are not supplied by that endpoint.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public static async Task<AtProtoHttpResult<Session>> RefreshSession(
        RefreshCredential refreshCredential,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        return await RefreshSessionCore(
            refreshCredential: refreshCredential,
            httpClient: httpClient,
            credentialsUpdated: credentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            onSending: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refreshes a session and signals immediately before the request enters the transport.
    /// </summary>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    internal static async Task<AtProtoHttpResult<Session>> RefreshSessionCore(
        RefreshCredential refreshCredential,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        Action? onSending,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(refreshCredential);
        ArgumentNullException.ThrowIfNull(httpClient);

        ArgumentException.ThrowIfNullOrWhiteSpace(refreshCredential.RefreshToken);

        AtProtoHttpClient<RefreshSessionResponse> request = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };
        if (onSending is not null)
        {
            request.OnSendingRequest = (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                onSending();
                return Task.CompletedTask;
            };
        }

        AtProtoHttpResult<RefreshSessionResponse> refreshSessionResponse = await request.Post(
            service: refreshCredential.Service,
            endpoint: RefreshSessionEndpoint,
            credentials: refreshCredential,
            httpClient: httpClient,
            onCredentialsUpdated: credentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!refreshSessionResponse.Succeeded)
        {
            return new AtProtoHttpResult<Session>(
                null,
                statusCode: refreshSessionResponse.StatusCode,
                httpResponseHeaders: refreshSessionResponse.HttpResponseHeaders,
                atErrorDetail: refreshSessionResponse.AtErrorDetail,
                rateLimit: refreshSessionResponse.RateLimit);
        }

        return new AtProtoHttpResult<Session>(
            result: new Session(refreshSessionResponse.Result),
            statusCode: refreshSessionResponse.StatusCode,
            httpResponseHeaders: refreshSessionResponse.HttpResponseHeaders,
            atErrorDetail: refreshSessionResponse.AtErrorDetail,
            rateLimit: refreshSessionResponse.RateLimit);
    }

    /// <summary>
    /// Gets information about session associated with the specified <paramref name="accessCredentials"/>.
    /// </summary>
    /// <param name="accessCredentials">The access credentials to retrieve the session for.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making the API request.</param>
    /// <param name="credentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="accessCredentials"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the access token in <paramref name="accessCredentials"/> is <see langword="null"/> or whitespace.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public static async Task<AtProtoHttpResult<Session>> GetSession(
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrEmpty(accessCredentials.AccessToken);

        AtProtoHttpClient<GetSessionResponse> request = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };

        AtProtoHttpResult<GetSessionResponse> getSessionResponse = await request.Get(
            accessCredentials.Service,
            GetSessionEndpoint,
            accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: credentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (getSessionResponse.Succeeded)
        {
            return new AtProtoHttpResult<Session>(
                result: new Session(getSessionResponse.Result, accessCredentials),
                statusCode: getSessionResponse.StatusCode,
                httpResponseHeaders: getSessionResponse.HttpResponseHeaders,
                atErrorDetail: getSessionResponse.AtErrorDetail,
                rateLimit: getSessionResponse.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<Session>(
                null,
                statusCode: getSessionResponse.StatusCode,
                httpResponseHeaders: getSessionResponse.HttpResponseHeaders,
                atErrorDetail: getSessionResponse.AtErrorDetail,
                rateLimit: getSessionResponse.RateLimit);
        }
    }

    /// <summary>
    /// Get access credentials on behalf of the requesting DID for the requested <paramref name="audience"/>.
    /// </summary>
    /// <param name="audience">The DID of the service that the token will be used to authenticate with.</param>
    /// <param name="expiry">The requested token lifetime. The default is 14 minutes 55 seconds, leaving five seconds of clock-skew headroom below a 15-minute verifier maximum.</param>
    /// <param name="lxm">Lexicon (XRPC) method to bind the requested token to</param>
    /// <param name="service">The service to get a signed token from.</param>
    /// <param name="accessCredentials">The access credentials to retrieve the session for.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="credentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    ///   Thrown when <paramref name="expiry"/>, <paramref name="lxm"/>,
    ///   <paramref name="accessCredentials"/>, <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="audience"/> or the access token in <paramref name="accessCredentials"/> is <see langword="null"/> or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="expiry"/> is zero or negative.</exception>
    /// <exception cref="AccessTokenException">The credentials were issued for a different service.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public static Task<AtProtoHttpResult<ServiceCredential>> GetServiceAuth(
        Did audience,
        TimeSpan? expiry,
        Nsid lxm,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default) =>
        GetServiceAuthWithTimeProvider(
            TimeProvider.System,
            audience,
            expiry,
            lxm,
            service,
            accessCredentials,
            httpClient,
            credentialsUpdated,
            loggerFactory,
            maximumResponseSize,
            cancellationToken);

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    internal static async Task<AtProtoHttpResult<ServiceCredential>> GetServiceAuthWithTimeProvider(
        TimeProvider timeProvider,
        Did audience,
        TimeSpan? expiry,
        Nsid lxm,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(audience);

        return await GetServiceAuthWithTimeProvider(
            timeProvider: timeProvider,
            audience: audience.Value,
            expiry: expiry,
            lxm: lxm,
            service: service,
            accessCredentials: accessCredentials,
            httpClient: httpClient,
            credentialsUpdated: credentialsUpdated,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests a token using the exact audience string and supplied clock.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    internal static async Task<AtProtoHttpResult<ServiceCredential>> GetServiceAuthWithTimeProvider(
        TimeProvider timeProvider,
        string audience,
        TimeSpan? expiry,
        Nsid lxm,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated = null,
        ILoggerFactory? loggerFactory = default,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(lxm);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);

        ArgumentException.ThrowIfNullOrWhiteSpace(accessCredentials.AccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        if (service != accessCredentials.Service)
        {
            throw new AccessTokenException("Credentials not valid for the specified service.");
        }

        if (expiry is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(expiry.Value.TotalSeconds, 0);
        }

        StringBuilder endpointBuilder = new($"{GetServiceAuthEndpoint}?");
        endpointBuilder.Append(CultureInfo.InvariantCulture, $"aud={Uri.EscapeDataString(audience)}");
        DateTimeOffset expiresOn = timeProvider.GetUtcNow() + (expiry ?? s_defaultServiceAuthExpiry);
        endpointBuilder.Append(CultureInfo.InvariantCulture, $"&exp={expiresOn.ToUnixTimeSeconds()}");
        endpointBuilder.Append(CultureInfo.InvariantCulture, $"&lxm={lxm}");
        string endpoint = endpointBuilder.ToString();

        AtProtoHttpClient<ServiceToken> client = new(loggerFactory) { MaximumResponseSize = maximumResponseSize };
        AtProtoHttpResult<ServiceToken> result = await client.Get(
            service,
            endpoint,
            accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: credentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            return new AtProtoHttpResult<ServiceCredential>(
                new ServiceCredential(service, accessToken: result.Result.Token),
                result.StatusCode,
                result.HttpResponseHeaders, result
                .AtErrorDetail,
                result.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<ServiceCredential>(null, result.StatusCode, result.HttpResponseHeaders, result.AtErrorDetail, result.RateLimit);
        }
    }
}
