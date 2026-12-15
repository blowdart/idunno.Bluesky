// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto.Authentication;
using idunno.Security;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto;

/// <summary>
/// A helper class to perform HTTP requests against an AT Proto service.
/// </summary>
/// <param name="serviceProxy">Any service a PDS should proxy the request to.</param>
/// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
/// <param name="meterFactory">An optional meter factory to create meters from.</param>
/// <param name="errorMappers">An optional list of error mappers to map errors from the a generic error to a more specific error type.</param>
/// <remarks>
/// <para>Creates a new instance of <see cref="AtProtoHttpClient"/></para>
/// </remarks>
public class AtProtoHttpClient(
    string? serviceProxy = null,
    ILoggerFactory? loggerFactory = null,
    IMeterFactory? meterFactory = null,
    IList<Func<AtErrorDetail?, AtErrorDetail?>>? errorMappers = null)
{
    /// <summary>
    /// The default value of <see cref="MaximumResponseSize"/>, in bytes.
    /// </summary>
    public const int DefaultMaximumResponseSize = 32 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum number of bytes buffered from an XRPC response body.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   This is a backstop against a service returning a response large enough to exhaust the memory of the calling
    ///   process. XRPC responses are JSON and are ordinarily orders of magnitude smaller than the default, so this
    ///   only needs raising if you call an endpoint which legitimately returns a very large response.
    /// </para>
    /// </remarks>
    public int MaximumResponseSize
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = DefaultMaximumResponseSize;

    readonly SocketsHttpHandler _defaultClientHandler = SsrfSocketsHttpHandlerFactory.Create(
                        automaticDecompression: DecompressionMethods.All,
                        loggerFactory: loggerFactory);

    private AtProtoHttpClient<string>? _internalAtProtoHttpClient;

    /// <summary>
    /// Gets the <see cref="HttpClient"/> used when a caller does not supply one of their own.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Created once and reused for the lifetime of this instance. It wraps the handler shared by every request this
    ///   instance makes, so it is created with disposeHandler set to false. A client created and disposed per call would
    ///   take that shared handler with it, and every later request on this instance would throw
    ///   <see cref="ObjectDisposedException"/>.
    /// </para>
    /// </remarks>
    private HttpClient DefaultHttpClient
    {
        get
        {
            lock (_internalAtProtoHttpClientLock)
            {
                return field ??= new HttpClient(
                    handler: _defaultClientHandler,
                    disposeHandler: false)
                {
                    DefaultRequestVersion = HttpVersion.Version20,
                    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
            }
        }
    }

#if NET9_0_OR_GREATER
    private readonly Lock _internalAtProtoHttpClientLock = new();
#else
    private readonly object _internalAtProtoHttpClientLock = new();
#endif

    private AtProtoHttpClient<string> InternalAtProtoHttpClient
    {
        get
        {
            // Cannot be a field initializer, as those run before the MaximumResponseSize init accessor.
            lock (_internalAtProtoHttpClientLock)
            {
                return _internalAtProtoHttpClient ??= new(
                    serviceProxy: serviceProxy,
                    requestHeaders: null,
                    loggerFactory: loggerFactory,
                    meterFactory: meterFactory,
                    errorMappers: errorMappers)
                {
                    MaximumResponseSize = MaximumResponseSize,
                    OnSendingRequest = OnSendingRequest,
                    OnResponseReceived = OnResponseReceived
                };
            }
        }
    }

    /// <summary>
    /// Gets or sets a function called when a request is about to be sent.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value is <see langword="null"/>.</exception>
    public Func<HttpRequestMessage, CancellationToken, Task> OnSendingRequest
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            // Held locally rather than set through InternalAtProtoHttpClient, as doing that would create the inner client
            // before an object initializer had the chance to run the MaximumResponseSize init accessor.
            lock (_internalAtProtoHttpClientLock)
            {
                field = value;

                _internalAtProtoHttpClient?.OnSendingRequest = value;
            }
        }
    } = AtProtoHttpClientDefaults.s_onSendingRequest;

    /// <summary>
    /// Gets or sets a function called when a response has been received.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The response body is buffered, up to <see cref="MaximumResponseSize"/> bytes, before the function is called, so that
    ///   reading it cannot allocate without limit. A response larger than that limit is rejected and the function is not called.
    /// </para>
    /// </remarks>
    public Func<HttpResponseMessage, CancellationToken, Task> OnResponseReceived
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);

            // Held locally rather than set through InternalAtProtoHttpClient, as doing that would create the inner client
            // before an object initializer had the chance to run the MaximumResponseSize init accessor.
            lock (_internalAtProtoHttpClientLock)
            {
                field = value;

                _internalAtProtoHttpClient?.OnResponseReceived = value;
            }
        }
    } = AtProtoHttpClientDefaults.s_onResponseReceived;

    /// <summary>
    /// Gets the result of an AT Proto GET request, returning the raw response wrapped in an <see cref="AtProtoHttpResult{TResult}"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of service to send the request to.</param>
    /// <param name="endpoint">The endpoint on the service to send the request to.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to authenticate with, if any.</param>
    /// <param name="httpClient">The <see cref="HttpClient"/> to use, in any.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<string>> Get(
        Uri service,
        string endpoint,
        AtProtoCredential? credentials = null,
        HttpClient? httpClient = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        return await InternalAtProtoHttpClient.Get(
            service: service,
            endpoint: endpoint,
            credentials: credentials,
            httpClient: httpClient ?? DefaultHttpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            requestHeaders: requestHeaders,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: AtProtoServer.AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the result of an AT Proto GET request, returning the raw response wrapped in an <see cref="AtProtoHttpResult{TResult}"/>.
    /// </summary>
    /// <param name="service">The location of service to send the request to. This must be a uri string.</param>
    /// <param name="endpoint">The endpoint on the service to send the request to.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to authenticate with, if any.</param>
    /// <param name="httpClient">The <see cref="HttpClient"/> to use, in any.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="service"/> or <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<string>> Get(
        string service,
        string endpoint,
        AtProtoCredential? credentials = null,
        HttpClient? httpClient = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        return await Get(
            service: new Uri(service),
            endpoint: endpoint,
            credentials: credentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            requestHeaders: requestHeaders,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Posts the specified <paramref name="body"/> to the <paramref name="service"/> <paramref name="endpoint"/> and returns the result.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of service to send the request to.</param>
    /// <param name="endpoint">The endpoint on the service to send the request to.</param>
    /// <param name="body">The body of the request to send.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to authenticate with, if any.</param>
    /// <param name="httpClient">The <see cref="HttpClient"/> to use, in any.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<string>> Post(
        Uri service,
        string endpoint,
        string? body,
        AtProtoCredential? credentials = null,
        HttpClient? httpClient = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        return await InternalAtProtoHttpClient.Post(
            service: service,
            endpoint: endpoint,
            record: body,
            credentials: credentials,
            httpClient: httpClient ?? DefaultHttpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            requestHeaders: requestHeaders,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: AtProtoServer.AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Posts the specified <paramref name="body"/> to the <paramref name="service"/> <paramref name="endpoint"/> and returns the result.
    /// </summary>
    /// <param name="service">The location of service to send the request to. This must be a uri string.</param>
    /// <param name="endpoint">The endpoint on the service to send the request to.</param>
    /// <param name="body">The body of the request to send.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to authenticate with, if any.</param>
    /// <param name="httpClient">The <see cref="HttpClient"/> to use, in any.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "Using a return type of string avoids json serialization and deserialization in the typed client.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<string>> Post(
        string service,
        string endpoint,
        string? body,
        AtProtoCredential? credentials = null,
        HttpClient? httpClient = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post(
            service: new Uri(service),
            endpoint: endpoint,
            credentials: credentials,
            body: body,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            requestHeaders: requestHeaders,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// A helper class to perform HTTP requests against an AT Proto service.
/// </summary>
/// <typeparam name="TResult">The type of class to use when deserializing results from an AT Proto API call.</typeparam>
public class AtProtoHttpClient<TResult> where TResult : class
{
    private sealed record HttpContentFactory(Func<HttpContent> Create);

    // Each public method must have an overload which takes a required JsonSerializerOptions parameter, and which which does not have the parameter.
    // The overload without the parameter must be marked with [RequiresDynamicCode()] to enable AOT compilation.

    const string DPoPNonceRetryError = "use_dpop_nonce";

    const string DPoPInvalidTokenError = "invalid_token";

    private readonly ILogger<AtProtoHttpClient<TResult>> _logger;

    private readonly AtProtoHttpClientMetrics _metrics;

    private readonly ICollection<NameValueHeaderValue>? _extraRequestHeaders;

    private readonly bool _suppressProxyHeaderCheck;

    /// <summary>
    /// Gets the maximum number of bytes buffered from an XRPC response body.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   This is a backstop against a service returning a response large enough to exhaust the memory of the calling
    ///   process. XRPC responses are JSON and are ordinarily orders of magnitude smaller than the default, so this
    ///   only needs raising if you call an endpoint which legitimately returns a very large response.
    /// </para>
    /// <para>
    ///   A buffered response larger than this fails with an <see cref="AtErrorDetail"/> whose <see cref="AtErrorDetail.Error"/> is <c>ResponseTooLarge</c>.
    /// </para>
    /// <para>
    ///   Successful responses returned as <see cref="Stream"/> are not limited when no <see cref="OnResponseReceived"/>
    ///   callback is configured. The caller must dispose the stream and bound its own consumption as needed.
    ///   Error bodies remain bounded. Configuring a response callback buffers the body under this limit before
    ///   invoking the callback, including for streamed responses; larger responses are rejected without invoking it.
    /// </para>
    /// </remarks>
    public int MaximumResponseSize
    {
        get;

        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = AtProtoHttpClient.DefaultMaximumResponseSize;

    private readonly JsonSerializerOptions _jsonSerializationOptionsDefault = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyFields = false,
        IgnoreReadOnlyProperties = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    };

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    public AtProtoHttpClient()
        : this(
              serviceProxy: null,
              requestHeaders: null,
              loggerFactory: null,
              meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
    public AtProtoHttpClient(ILoggerFactory? loggerFactory)
        : this(
            serviceProxy: null,
            requestHeaders: null,
            loggerFactory: loggerFactory,
            meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="serviceProxy"/> is <see langword="null"/> or white space.</exception>
    /// <remarks>
    ///<para>Passing <see langword="null"/> as the <paramref name="serviceProxy"/> value will suppress the checks for the presence of the atproto-proxy header on requests by this instance.</para>
    /// </remarks>
    public AtProtoHttpClient(string? serviceProxy) : this(
        serviceProxy: serviceProxy,
        requestHeaders: null,
        loggerFactory: null,
        meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="serviceProxy"/> is <see langword="null"/> or white space.</exception>
    /// <remarks>
    ///<para>Passing <see langword="null"/> as the <paramref name="serviceProxy"/> value will suppress the checks for the presence of the atproto-proxy header on requests by this instance.</para>
    /// </remarks>
    public AtProtoHttpClient(string? serviceProxy, ILoggerFactory? loggerFactory) : this(
        serviceProxy: serviceProxy,
        requestHeaders: null,
        loggerFactory: loggerFactory,
        meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeader">An header to add to the requests this instance makes.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="requestHeader"/> is <see langword="null"/>.</exception>
    public AtProtoHttpClient(string serviceProxy, NameValueHeaderValue requestHeader) : this(
            serviceProxy: serviceProxy,
            requestHeaders: [requestHeader],
            loggerFactory: null,
            meterFactory: null)
    {
        ArgumentNullException.ThrowIfNull(requestHeader);
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeader">An header to add to the requests this instance makes.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="requestHeader"/> is <see langword="null"/>.</exception>
    public AtProtoHttpClient(string serviceProxy, NameValueHeaderValue requestHeader, ILoggerFactory? loggerFactory) : this(
            serviceProxy: serviceProxy,
            requestHeaders: [requestHeader],
            loggerFactory: loggerFactory,
            meterFactory: null)
    {
        ArgumentNullException.ThrowIfNull(requestHeader);
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeader">An header to add to the requests this instance makes.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
    /// <param name="meterFactory">An optional meter factory to create meters from.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="requestHeader"/> is <see langword="null"/>.</exception>
    public AtProtoHttpClient(string serviceProxy, NameValueHeaderValue requestHeader, ILoggerFactory? loggerFactory, IMeterFactory? meterFactory) : this(
            serviceProxy: serviceProxy,
            requestHeaders: [requestHeader],
            loggerFactory: loggerFactory,
            meterFactory: meterFactory)
    {
        ArgumentNullException.ThrowIfNull(requestHeader);
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeaders">Optional headers to add to the requests this instance makes.</param>
    public AtProtoHttpClient(string serviceProxy, ICollection<NameValueHeaderValue>? requestHeaders) : this(
            serviceProxy: serviceProxy,
            requestHeaders: requestHeaders,
            loggerFactory: null,
            meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeaders">Optional headers to add to the requests this instance makes.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from/</param>
    public AtProtoHttpClient(string serviceProxy,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ILoggerFactory? loggerFactory) : this(
            serviceProxy: serviceProxy,
            requestHeaders: requestHeaders,
            loggerFactory: loggerFactory,
            meterFactory: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from.</param>
    /// <param name="meterFactory">An optional meter factory to create meters from.</param>
    public AtProtoHttpClient(
        string? serviceProxy,
        ILoggerFactory? loggerFactory,
        IMeterFactory? meterFactory) : this(
            serviceProxy: serviceProxy,
            requestHeaders: null,
            loggerFactory: loggerFactory,
            meterFactory: meterFactory)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeaders">Optional headers to add to the requests this instance makes.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from.</param>
    /// <param name="meterFactory">An optional meter factory to create meters from.</param>
    public AtProtoHttpClient(
        string? serviceProxy,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ILoggerFactory? loggerFactory,
        IMeterFactory? meterFactory) : this(
            serviceProxy: serviceProxy,
            requestHeaders: requestHeaders,
            loggerFactory: loggerFactory,
            meterFactory: meterFactory,
            errorMappers: null)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoHttpClient{TResult}"/>
    /// </summary>
    /// <param name="serviceProxy">The service a PDS should proxy the request to.</param>
    /// <param name="requestHeaders">Optional headers to add to the requests this instance makes.</param>
    /// <param name="loggerFactory">An optional logger factory to create loggers from.</param>
    /// <param name="meterFactory">An optional meter factory to create meters from.</param>
    /// <param name="errorMappers">An optional collection of error mappers to map API errors to more specific errors.</param>
    public AtProtoHttpClient(
        string? serviceProxy,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ILoggerFactory? loggerFactory,
        IMeterFactory? meterFactory,
        IList<Func<AtErrorDetail?, AtErrorDetail?>>? errorMappers)
    {
        requestHeaders ??= [];

        if (serviceProxy is not null)
        {
            if (_extraRequestHeaders == null)
            {
                _extraRequestHeaders = [new("atproto-proxy", serviceProxy)];
            }
            else
            {
                _extraRequestHeaders.Add(new("atproto-proxy", serviceProxy));
            }
        }
        else
        {
            _suppressProxyHeaderCheck = true;
        }

        foreach (NameValueHeaderValue header in requestHeaders)
        {
            if (ContainsHeader(_extraRequestHeaders, header.Name))
            {
                continue;
            }

            if (_extraRequestHeaders is null)
            {
                _extraRequestHeaders = [header];
            }
            else
            {
                _extraRequestHeaders.Add(header);
            }
        }

        loggerFactory ??= NullLoggerFactory.Instance;
        _logger = loggerFactory.CreateLogger<AtProtoHttpClient<TResult>>();

        _metrics = new AtProtoHttpClientMetrics(meterFactory);

        if (errorMappers is not null)
        {
            // Copied before the base mapper is added, so the caller's list is not modified. Adding to the caller's
            // list would also throw for a caller which passed a read only one.
            List<Func<AtErrorDetail?, AtErrorDetail?>> mappers = [.. errorMappers];

            // Ensure the base error mapper is always present, so that it can handle any errors not handled by the other mappers.
            if (!mappers.Contains(AtProtoError.Map))
            {
                mappers.Add(AtProtoError.Map);
            }

            ErrorMapperChain = new ReadOnlyCollection<Func<AtErrorDetail?, AtErrorDetail?>>(mappers);
        }
        else
        {
            // If no error mappers are provided, use the default error mapper.
            ErrorMapperChain = ErrorMapChain.Default;
        }
    }

    /// <summary>
    /// Gets or sets a function called when a request is about to be sent.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value is <see langword="null"/>.</exception>
    public Func<HttpRequestMessage, CancellationToken, Task> OnSendingRequest
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = AtProtoHttpClientDefaults.s_onSendingRequest;

    /// <summary>
    /// Gets or sets a function called when a response has been received.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The response body is buffered, up to <see cref="MaximumResponseSize"/> bytes, before the function is called, so that
    ///   reading it cannot allocate without limit. A response larger than that limit is rejected and the function is not called.
    /// </para>
    /// <para>
    ///   Configuring this callback also buffers successful responses returned as <see cref="Stream"/>.
    ///   Without a configured callback, successful streamed responses bypass buffering and the size limit;
    ///   error bodies remain bounded.
    /// </para>
    /// </remarks>
    public Func<HttpResponseMessage, CancellationToken, Task> OnResponseReceived
    {
        get;

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = AtProtoHttpClientDefaults.s_onResponseReceived;

    /// <summary>
    /// Gets a flag indicating whether an <see cref="OnResponseReceived"/> handler has been attached.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Used to avoid buffering the response body when nothing is going to read it before the bounded read does.
    /// </para>
    /// </remarks>
    private bool HasOnResponseReceivedHandler => !ReferenceEquals(OnResponseReceived, AtProtoHttpClientDefaults.s_onResponseReceived);

    /// <summary>
    /// Gets the collections of functions called to map any error returned from an API call to a more specific error.
    /// </summary>
    protected IReadOnlyCollection<Func<AtErrorDetail?, AtErrorDetail?>> ErrorMapperChain { get; init; }

    /// <summary>
    /// Performs an unauthenticated GET request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresDynamicCode("Use a Get overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a Get overload which takes JsonSerializerOptions instead.")]
    public async Task<AtProtoHttpResult<TResult>> Get(
        Uri service,
        string endpoint,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        return await Get(
            service: service,
            endpoint: endpoint,
            credentials: null,
            httpClient: httpClient,
            onCredentialsUpdated: null,
            subscribedLabelers: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs an unauthenticated GET request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    public async Task<AtProtoHttpResult<TResult>> Get(
        Uri service,
        string endpoint,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        CancellationToken cancellationToken = default)
    {
        return await Get(
            service: service,
            endpoint: endpoint,
            credentials: null,
            onCredentialsUpdated: null,
            httpClient: httpClient,
            subscribedLabelers: null,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a GET request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> or <paramref name="httpClient"/>is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [RequiresDynamicCode("Use a Get overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a Get overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Get(
        Uri service,
        string endpoint,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(httpClient);

        return await MakeRequest<EmptyRequestBody>(
            service: service,
            endpoint: endpoint,
            record: null,
            httpMethod: HttpMethod.Get,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: _jsonSerializationOptionsDefault,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a GET request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/>, <paramref name="httpClient"/> or <paramref name="jsonSerializerOptions"/>is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Get(
        Uri service,
        string endpoint,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ICollection<NameValueHeaderValue>? requestHeaders = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        return await MakeRequest<EmptyRequestBody>(
            service: service,
            endpoint: endpoint,
            record: null,
            httpMethod: HttpMethod.Get,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/> with no request body.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresDynamicCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post(
        Uri service,
        string endpoint,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post<EmptyRequestBody>(
            service: service,
            endpoint: endpoint,
            record: null,
            requestHeaders: _extraRequestHeaders,
            credentials: credentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/> with no request body.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post(
        Uri service,
        string endpoint,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post<EmptyRequestBody>(
            service: service,
            endpoint: endpoint,
            record: null,
            requestHeaders: _extraRequestHeaders,
            credentials: credentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs an anonymous POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the record to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional object to serialize to JSON and send as the request body.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresDynamicCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a the Post overload which takes JsonSerializerOptions instead.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        HttpClient httpClient,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post(
            service,
            endpoint,
            record,
            requestHeaders: null,
            credentials: null,
            httpClient: httpClient,
            onCredentialsUpdated: null,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs an anonymous POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the record to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional object to serialize to JSON and send as the request body.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post(
            service,
            endpoint,
            record,
            requestHeaders: null,
            credentials: null,
            httpClient: httpClient,
            onCredentialsUpdated: null,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the record to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional object to serialize to JSON and send as the request body.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresDynamicCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        AtProtoCredential credentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post(
            service,
            endpoint,
            record,
            requestHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the record to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional object to serialize to JSON and send as the request body.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        AtProtoCredential credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        return await Post(
            service,
            endpoint,
            record,
            requestHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the class to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional record to serialize to JSON and send as the request body.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [RequiresDynamicCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a Post overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        ICollection<NameValueHeaderValue>? requestHeaders,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(httpClient);

        return await MakeRequest(
            service: service,
            endpoint: endpoint,
            record: record,
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: _jsonSerializationOptionsDefault,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request against the supplied <paramref name="service"/> and <paramref name="endpoint"/>.
    /// </summary>
    /// <typeparam name="TRecord">The type of the class to post.</typeparam>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="record">An optional record to serialize to JSON and send as the request body.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials have been updated during the HTTP POST.</param>
    /// <param name="subscribedLabelers">A optional list of labeler <see cref="Did"/>s to accept labels from.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/>, <paramref name="httpClient"/> or <paramref name="jsonSerializerOptions"/>is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="endpoint"/> is <see langword="null"/> or empty.</exception>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> Post<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        ICollection<NameValueHeaderValue>? requestHeaders,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        return await MakeRequest(
            service: service,
            endpoint: endpoint,
            record: record,
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: null,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: subscribedLabelers,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs a POST request with a new request body for each HTTP attempt.
    /// </summary>
    /// <param name="service">The service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="contentFactory">A factory for request content.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="credentials">The credentials to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An HTTP client to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions">The JSON serialization options to apply to the response.</param>
    /// <param name="onCredentialsUpdated">A callback to invoke if credentials need updating.</param>
    /// <param name="cancellationToken">A cancellation token for the request.</param>
    /// <returns>A result for the POST request.</returns>
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    internal Task<AtProtoHttpResult<TResult>> Post(
        Uri service,
        string endpoint,
        Func<HttpContent> contentFactory,
        ICollection<NameValueHeaderValue>? requestHeaders,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(contentFactory);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        return MakeRequest(
            service: service,
            endpoint: endpoint,
            record: new HttpContentFactory(contentFactory),
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: null,
            credentials: credentials,
            retry: true,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: null,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Creates a blob record on the supplied <paramref name="service"/> against the specified <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="blob">The blob to send as the request body.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="contentHeaders">A collection of HTTP content headers to send with the request content.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="blob"/> is an empty array.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpClient"/> or <paramref name="credentials"/> is <see langword="null"/>.</exception>
    [RequiresDynamicCode("Use a PostBlob overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use a PostBlob overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> PostBlob(
        Uri service,
        string endpoint,
        byte[] blob,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ICollection<NameValueHeaderValue>? contentHeaders,
        AtProtoCredential credentials,
        HttpClient httpClient,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        ArgumentNullException.ThrowIfNull(blob);
        if (blob.Length == 0)
        {
            throw new ArgumentException("Blob cannot be empty.", nameof(blob));
        }

        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (credentials is not IAccessCredential and not ServiceCredential)
        {
            throw new ArgumentException("credentials must have access credential", nameof(credentials));
        }

        return await MakeRequest(
            service: service,
            endpoint: endpoint,
            record: blob,
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: contentHeaders,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: null,
            jsonSerializerOptions: _jsonSerializationOptionsDefault,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a blob record on the supplied <paramref name="service"/> against the specified <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="blob">The blob to send as the request body.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="contentHeaders">A collection of HTTP content headers to send with the request content.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="blob"/> is an empty array.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpClient"/> or <paramref name="credentials"/> is <see langword="null"/>.</exception>
    [RequiresUnreferencedCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Pre-existing overload set. The onCredentialsUpdated delegate type changed in this release, which makes the analyzer treat these as newly added overloads.")]
    public async Task<AtProtoHttpResult<TResult>> PostBlob(
        Uri service,
        string endpoint,
        byte[] blob,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ICollection<NameValueHeaderValue>? contentHeaders,
        AtProtoCredential credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        ArgumentNullException.ThrowIfNull(blob);
        if (blob.Length == 0)
        {
            throw new ArgumentException("Blob cannot be empty.", nameof(blob));
        }

        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        if (credentials is not IAccessCredential and not ServiceCredential)
        {
            throw new ArgumentException("credentials must have access credential", nameof(credentials));
        }

        return await MakeRequest(
            service: service,
            endpoint: endpoint,
            record: blob,
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: contentHeaders,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: null,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a blob record on the supplied <paramref name="service"/> against the specified <paramref name="endpoint"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service to call.</param>
    /// <param name="endpoint">The endpoint on the <paramref name="service"/> to call.</param>
    /// <param name="blob">The blob to send as the request body.</param>
    /// <param name="requestHeaders">A collection of HTTP headers to send with the request.</param>
    /// <param name="contentHeaders">A collection of HTTP content headers to send with the request content.</param>
    /// <param name="credentials">The <see cref="AtProtoCredential"/> to use when calling <paramref name="service"/>.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request to the <paramref name="service"/>.</param>
    /// <param name="jsonSerializerOptions"><see cref="JsonSerializerOptions"/> to apply during deserialization.</param>
    /// <param name="onCredentialsUpdated">An <see cref="Func{T1, T2, TResult}" /> to await if the credentials in the request need updating.</param>
    /// <param name="cancellationToken">An optional cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="blob"/> is an empty array.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpClient"/> or <paramref name="credentials"/> is <see langword="null"/>.</exception>
    [RequiresUnreferencedCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Only difference is the blob parameter type")]
    public async Task<AtProtoHttpResult<TResult>> PostBlob(
        Uri service,
        string endpoint,
        ReadOnlyMemory<byte> blob,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ICollection<NameValueHeaderValue>? contentHeaders,
        AtProtoCredential credentials,
        HttpClient httpClient,
        JsonSerializerOptions jsonSerializerOptions,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        if (blob.Length == 0)
        {
            throw new ArgumentException("Blob cannot be empty.", nameof(blob));
        }

        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        if (credentials is not IAccessCredential and not ServiceCredential)
        {
            throw new ArgumentException("credentials must have access credential", nameof(credentials));
        }

        return await MakeRequest(
            service: service,
            endpoint: endpoint,
            record: blob,
            httpMethod: HttpMethod.Post,
            requestHeaders: MergeRequestHeaders(requestHeaders),
            contentHeaders: contentHeaders,
            credentials: credentials,
            httpClient: httpClient,
            retry: true,
            onCredentialsUpdated: onCredentialsUpdated,
            subscribedLabelers: null,
            jsonSerializerOptions: jsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    [SuppressMessage("Major Code Smell", "S108:Nested blocks of code should not be left empty", Justification = "A malformed error body is still reported with its raw content, so as to return as much as can be returned.")]
    private AtErrorDetail ExtractErrorDetailFromResponse(
        HttpRequestMessage request,
        HttpResponseMessage responseMessage,
        string responseContent)
    {
        AtErrorDetail errorDetail = new()
        {
            Instance = request.RequestUri,
            HttpMethod = request.Method,
            RawContent = responseContent
        };

        if (responseMessage.Content.Headers.ContentType is not null &&
            responseMessage.Content.Headers.ContentType.MediaType is not null &&
            responseMessage.Content.Headers.ContentType.MediaType.Equals(MediaTypeNames.Application.Json, StringComparison.OrdinalIgnoreCase) &&
            responseContent is not null &&
            responseContent.Length > 0)
        {
            try
            {
                AtErrorDetail? responseAtErrorDetail = JsonSerializer.Deserialize<AtErrorDetail>(
                    responseContent,
                    SourceGenerationContext.Default.AtErrorDetail);

                if (responseAtErrorDetail is not null)
                {
                    errorDetail.Error = responseAtErrorDetail.Error;
                    errorDetail.Message = responseAtErrorDetail.Message;
                    errorDetail.ExtensionData = responseAtErrorDetail.ExtensionData;
                }
            }
            catch (JsonException) { }
            catch (NotSupportedException ex)
            {
                // Only reachable if the serialization context is misconfigured, which is a bug in this library rather
                // than something a service did, so it is logged rather than silently discarded.
                Logger.AtProtoClientErrorBodyDeserializationFailed(_logger, request.RequestUri!, request.Method, ex);
            }
        }

        if (errorDetail.Error is not null)
        {
            foreach (Func<AtErrorDetail?, AtErrorDetail?> mapper in ErrorMapperChain)
            {
                AtErrorDetail? mappedErrorDetail = mapper(errorDetail);

                if (mappedErrorDetail is not null && mappedErrorDetail.GetType() != typeof(AtErrorDetail))
                {
                    errorDetail = mappedErrorDetail;
                    break;
                }
            }
        }

        return errorDetail;
    }

    private static RateLimit? ExtractRateLimitFromResponse(HttpResponseHeaders responseHeaders)
    {
        if (!responseHeaders.TryGetValues("ratelimit-limit", out IEnumerable<string>? limitHeaderValues) ||
            !responseHeaders.TryGetValues("ratelimit-remaining", out IEnumerable<string>? remainingValues) ||
            !responseHeaders.TryGetValues("ratelimit-reset", out IEnumerable<string>? resetValues) ||
            !responseHeaders.TryGetValues("ratelimit-policy", out IEnumerable<string>? limitPolicyValues))
        {
            return null;
        }

        string? limitHeaderValue = limitHeaderValues.FirstOrDefault();
        string? remainingHeaderValue = remainingValues.FirstOrDefault();
        string? resetHeaderValue = resetValues.FirstOrDefault();
        string? policyHeaderValue = limitPolicyValues.FirstOrDefault();

        if (limitHeaderValue is null ||
            remainingHeaderValue is null ||
            resetHeaderValue is null ||
            string.IsNullOrEmpty(policyHeaderValue))
        {
            return null;
        }

        if (!int.TryParse(limitHeaderValue, out int limit) ||
           !int.TryParse(remainingHeaderValue, out int remaining) ||
           !long.TryParse(resetHeaderValue, out long reset))
        {
            return null;
        }

        if (!policyHeaderValue.Contains(";w=", StringComparison.Ordinal))
        {
            return null;
        }

        string[] policyParts = policyHeaderValue.Split(";w=");

        if (policyParts.Length != 2 ||
            !int.TryParse(policyParts[0], out int readLimit) ||
            !int.TryParse(policyParts[1], out int writeLimit))
        {
            return null;
        }

        return new RateLimit(limit, remaining, reset, readLimit, writeLimit);
    }


    private static void SetRequestHeaders(
        HttpRequestMessage httpRequestMessage,
        HttpClient httpClient,
        IEnumerable<Did>? subscribedLabelers = null,
        ICollection<NameValueHeaderValue>? headerValues = null)
    {
        // Because we're using HttpRequestMessage.SendAsync none of the useful default configuration on the httpClient comes through.
        // So copy the ones we care most about into the request message.
        httpRequestMessage.Version = httpClient.DefaultRequestVersion;
        httpRequestMessage.VersionPolicy = httpClient.DefaultVersionPolicy;

        foreach (KeyValuePair<string, IEnumerable<string>> header in httpClient.DefaultRequestHeaders)
        {
            httpRequestMessage.Headers.Add(header.Key, header.Value);
        }

        if (subscribedLabelers is not null)
        {
            List<string> labelerIdentifiers = [.. subscribedLabelers];

            if (labelerIdentifiers.Count != 0)
            {
                httpRequestMessage.Headers.Add("atproto-accept-labelers", labelerIdentifiers);
            }
        }

        if (headerValues is not null)
        {
            foreach (NameValueHeaderValue headerValue in headerValues)
            {
                httpRequestMessage.Headers.TryAddWithoutValidation(headerValue.Name, headerValue.Value);
            }
        }

        // Force the response to be json.
        if (!httpRequestMessage.Headers.Contains("accept"))
        {
            httpRequestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypeNames.Application.Json));
        }
    }

    private static void SetContentHeaders(
        HttpRequestMessage httpRequestMessage,
        ICollection<NameValueHeaderValue>? headerValues = null)
    {
        if (headerValues is not null && httpRequestMessage.Content is not null)
        {
            foreach (NameValueHeaderValue headerValue in headerValues)
            {
                httpRequestMessage.Content.Headers.TryAddWithoutValidation(headerValue.Name, headerValue.Value);
            }
        }
    }

    /// <summary>
    /// Updates the DPoP nonce held by <paramref name="credentials"/> if the server returned a new one, raising
    /// <paramref name="credentialsUpdated"/> so the change can be persisted.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The nonce is applied whether or not a <paramref name="credentialsUpdated"/> callback was supplied. Applying it is
    ///   what makes the next request, and the retry of this one, carry a proof the server will accept; notification is only
    ///   how a caller persists that change. Skipping the update when nobody asked to be notified leaves the credential
    ///   pinned to a nonce the server has already rejected, and every subsequent request fails.
    /// </para>
    /// </remarks>
    private async Task UpdateDPoPNonceAndRaiseCredentialsUpdated(
        AtProtoCredential? credentials,
        HttpRequestMessage httpRequestMessage,
        HttpResponseMessage httpResponseMessage,
        Func<AtProtoCredential, CancellationToken, Task>? credentialsUpdated,
        CancellationToken cancellationToken)
    {
        if (credentials is not IDPoPBoundCredential dPoPBoundCredential ||
            !httpResponseMessage.Headers.ContainsDPoPNonce())
        {
            return;
        }

        string? returnedDPoPNonce = httpResponseMessage.Headers.DPoPNonce();

        // An empty nonce header carries nothing to rotate to. Assigning it would throw on a credential whose nonce
        // setter requires a value, out of the middle of handling a response, and would discard a working nonce on one
        // whose setter does not.
        if (string.IsNullOrWhiteSpace(returnedDPoPNonce))
        {
            return;
        }

        if (credentials is IOriginBoundDPoPCredential originBoundCredential)
        {
            if (!originBoundCredential.NonceStore.Set(httpRequestMessage.RequestUri!, returnedDPoPNonce))
            {
                return;
            }
        }
        else if (string.Equals(dPoPBoundCredential.DPoPNonce, returnedDPoPNonce, StringComparison.Ordinal))
        {
            return;
        }

        Logger.AtProtoClientDetectedDPoPNonceChanged(_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method);

        if (credentials is not IOriginBoundDPoPCredential)
        {
            dPoPBoundCredential.DPoPNonce = returnedDPoPNonce;
        }

        // Only credentials a caller can hold on to are worth raising an update for. A refresh credential is created for a
        // single exchange and discarded, so there is nothing for a handler to persist.
        if (credentialsUpdated is not null &&
            (credentials is IAccessCredential || credentials is DPoPRevokeCredentials))
        {
            await credentialsUpdated(credentials, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Merges the headers configured on this instance with those supplied for a single call.
    /// </summary>
    /// <param name="requestHeaders">The headers supplied for the call being made.</param>
    /// <returns>The headers to send with the request.</returns>
    /// <remarks>
    /// <para>
    ///   A header supplied for a single call wins over one configured on this instance. The merged collection is a new one;
    ///   the collection a caller supplies belongs to the caller and may be reused across calls, so adding this instance's
    ///   headers to it would accumulate them on every call.
    /// </para>
    /// </remarks>
    internal ICollection<NameValueHeaderValue>? MergeRequestHeaders(ICollection<NameValueHeaderValue>? requestHeaders)
    {
        if (_extraRequestHeaders is null || _extraRequestHeaders.Count == 0)
        {
            return requestHeaders;
        }

        if (requestHeaders is null || requestHeaders.Count == 0)
        {
            return _extraRequestHeaders;
        }

        List<NameValueHeaderValue> mergedHeaders = [.. requestHeaders];

        foreach (NameValueHeaderValue header in _extraRequestHeaders)
        {
            if (ContainsHeader(mergedHeaders, header.Name))
            {
                continue;
            }

            mergedHeaders.Add(header);
        }

        return mergedHeaders;
    }

    /// <summary>
    /// Gets a flag indicating whether <paramref name="headers"/> contains a header named <paramref name="name"/>, ignoring case.
    /// </summary>
    /// <param name="headers">The headers to search.</param>
    /// <param name="name">The name of the header to find.</param>
    /// <returns><see langword="true"/> if <paramref name="headers"/> contains a header named <paramref name="name"/>, otherwise <see langword="false"/>.</returns>
    [SuppressMessage("Minor Code Smell", "S3267:Loops should be simplified with \"LINQ\" expressions", Justification = "Avoid linq allocations in a hot path.")]
    private static bool ContainsHeader(ICollection<NameValueHeaderValue>? headers, string name)
    {
        if (headers is null)
        {
            return false;
        }

        foreach (NameValueHeaderValue header in headers)
        {
            if (header.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the name of the XRPC method an endpoint path calls, for use in metrics.
    /// </summary>
    /// <param name="endpoint">The endpoint path, which may include a query string.</param>
    /// <returns>The XRPC method name, or an empty string if <paramref name="endpoint"/> is not an XRPC endpoint.</returns>
    internal static string GetXrpcEndpointName(string endpoint)
    {
        const string xrpcPrefix = "/xrpc/";

        if (!endpoint.StartsWith(xrpcPrefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> name = endpoint.AsSpan(xrpcPrefix.Length);

        int end = name.IndexOfAny('/', '?');

        if (end >= 0)
        {
            name = name[..end];
        }

        return name.ToString();
    }

    [RequiresUnreferencedCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresDynamicCode("Make sure all the required types are preserved in the jsonSerializerOptions parameter.")]
    private async Task<AtProtoHttpResult<TResult>> MakeRequest<TRecord>(
        Uri service,
        string endpoint,
        TRecord? record,
        JsonSerializerOptions jsonSerializerOptions,
        HttpMethod httpMethod,
        ICollection<NameValueHeaderValue>? requestHeaders,
        ICollection<NameValueHeaderValue>? contentHeaders,
        AtProtoCredential? credentials,
        HttpClient httpClient,
        bool retry = false,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        IEnumerable<Did>? subscribedLabelers = null,
        CancellationToken cancellationToken = default)
    {
        long startTimestamp = Stopwatch.GetTimestamp();
        string xrpcEndpoint = GetXrpcEndpointName(endpoint);
        string outcome = "exception";
        bool durationRecorded = false;

        void RecordDuration()
        {
            if (durationRecorded)
            {
                return;
            }

            durationRecorded = true;
            TagList tags = [new KeyValuePair<string, object?>("server", service.Host.ToString())];

            if (!string.IsNullOrEmpty(xrpcEndpoint))
            {
                tags.Add(new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint));
            }

            tags.Add(new KeyValuePair<string, object?>("outcome", outcome));
            _metrics.RequestDuration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tags);
        }

        async Task<T> AwaitTransportAsync<T>(Task<T> operation)
        {
            try
            {
                return await operation.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                outcome = cancellationToken.IsCancellationRequested ? "cancelled" : "transport_error";
                throw;
            }
            catch (HttpRequestException)
            {
                outcome = "transport_error";
                throw;
            }
        }

        try
        {
            // The Bluesky 2025 Protocol roadmap announced that the default PDS implementation would stop forwarding app.bsky.* endpoints to the the Bluesky API server
            // at some future point, so log a warning if a request is made to any API endpoint not that is not a PDS endpoint (com.atproto.*).
            // https://docs.bsky.app/blog/2025-protocol-roadmap-spring
            if (!_suppressProxyHeaderCheck)
            {
                bool needsProxyHeader = (!service.Host.Equals("video.bsky.app", StringComparison.OrdinalIgnoreCase) &&
                    !endpoint.StartsWith("/xrpc/com.atproto", StringComparison.Ordinal) &&
                    !endpoint.StartsWith("/oauth/", StringComparison.Ordinal));

                if (needsProxyHeader)
                {
                    bool hasProxyHeader = ContainsHeader(requestHeaders, "atproto-proxy");
                    if (!hasProxyHeader)
                    {
                        Logger.AtProtoHttpClientMakingCallToNoneComAtProtoEndpointWithoutProxyHeader(_logger, endpoint);
                    }

                    // If the request needs an at-proto proxy header, but is missing one, break in debug builds to make sure the developer is aware of the issue.
                    Debug.Assert(hasProxyHeader, "Request is missing an atproto-proxy header.");
                }
            }

            using (var httpRequestMessage = new HttpRequestMessage(httpMethod, new Uri(service, endpoint)))
            {
                bool callerSuppliedContent = false;

                SetRequestHeaders(httpRequestMessage, httpClient, subscribedLabelers, requestHeaders);

                // Add authentication headers
                credentials?.SetAuthenticationHeaders(httpRequestMessage);

                // Request bodies are, in theory, allowed for all methods except TRACE, however they are not commonly used except in PUT, POST and PATCH,
                // so limit bodies to those methods. AtProto only accepts, for now, GET and POST methods anyway.
                if (record is not null &&
                    record is not EmptyRequestBody &&
                    (httpMethod == HttpMethod.Post || httpMethod == HttpMethod.Patch || httpMethod == HttpMethod.Put))
                {
                    switch (record)
                    {
                        case HttpContentFactory contentFactory:
                            httpRequestMessage.Content = contentFactory.Create() ??
                                throw new InvalidOperationException("The HTTP content factory returned null.");
                            break;

                        case HttpContent httpContent:
                            httpRequestMessage.Content = httpContent;
                            callerSuppliedContent = true;
                            break;

                        case byte[] blob:
                            httpRequestMessage.Content = new ByteArrayContent(blob);
                            break;

                        case ReadOnlyMemory<byte> blob:
                            httpRequestMessage.Content = new ByteArrayContent(blob.ToArray());
                            break;

                        case string stringContent:
                            httpRequestMessage.Content = new StringContent(stringContent, Encoding.UTF8, MediaTypeNames.Application.Json);
                            break;

                        default:
                            // Serializing straight to UTF-8 avoids building the body as a string and then encoding it again.
                            ByteArrayContent jsonContent = new(JsonSerializer.SerializeToUtf8Bytes(record, jsonSerializerOptions));
                            jsonContent.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Json) { CharSet = Encoding.UTF8.WebName };

                            httpRequestMessage.Content = jsonContent;
                            break;
                    }

                    if (contentHeaders is not null)
                    {
                        SetContentHeaders(httpRequestMessage, contentHeaders);
                    }

                    if (callerSuppliedContent && retry && credentials is IDPoPBoundCredential)
                    {
                        // A DPoP nonce error causes the request to be reissued with the same HttpContent instance. Caller supplied
                        // content may be backed by a stream which can only be read once, so buffer it now so that the retry has
                        // something it can serialize a second time.
#if NET9_0_OR_GREATER
                        await httpRequestMessage.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
#else
                        // The overload which takes a CancellationToken was only added in .NET 9.
                        await httpRequestMessage.Content.LoadIntoBufferAsync().ConfigureAwait(false);
#endif
                    }
                }

                try
                {
                    await OnSendingRequest(httpRequestMessage, cancellationToken).ConfigureAwait(false);

                    if (httpRequestMessage.Content?.Headers.ContentLength is long requestContentLength)
                    {
                        _metrics.RequestContentLength.Add(
                            requestContentLength,
                            new KeyValuePair<string, object?>("server", service.Host.ToString()),
                            new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                            new KeyValuePair<string, object?>("http_method", httpMethod.ToString()));
                    }

                    _metrics.RequestsSent.Add(
                        1,
                        new KeyValuePair<string, object?>("server", service.Host.ToString()),
                        new KeyValuePair<string, object?>("http_method", httpMethod.ToString()));

                    if (xrpcEndpoint.Length != 0)
                    {
                        _metrics.XrpcRequests.Add(1,
                            new TagList(
                                new KeyValuePair<string, object?>("server", service.Host.ToString()),
                                new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                                new KeyValuePair<string, object?>("http_method", httpMethod.ToString())
                                ));
                    }

                    HttpResponseMessage httpResponseMessage = await AwaitTransportAsync(httpClient.SendAsync(httpRequestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken)).ConfigureAwait(false);
                    bool responseOwnershipTransferred = false;
                    try
                    {
                        _metrics.ResponsesReceived.Add(1, new KeyValuePair<string, object?>("server", service.Host.ToString()));

                        if (httpResponseMessage.Content.Headers.ContentLength is long responseContentLength)
                        {
                            _metrics.ResponseContentLength.Add(
                                responseContentLength,
                                new KeyValuePair<string, object?>("server", service.Host.ToString()),
                                new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                                new KeyValuePair<string, object?>("http_method", httpMethod.ToString()));
                        }

                        AtProtoHttpResult<TResult> result = new()
                        {
                            StatusCode = httpResponseMessage.StatusCode,
                            RateLimit = ExtractRateLimitFromResponse(httpResponseMessage.Headers)
                        };

                        await UpdateDPoPNonceAndRaiseCredentialsUpdated(credentials, httpRequestMessage, httpResponseMessage, onCredentialsUpdated, cancellationToken).ConfigureAwait(false);

                        if (HasOnResponseReceivedHandler)
                        {
                            // The request was made with ResponseHeadersRead, so the body has not been read yet and the handler would
                            // otherwise be handed an unbuffered network stream. A handler which read that stream would allocate
                            // whatever the service chose to send, bypassing MaximumResponseSize entirely, so buffer under the limit
                            // first. The buffered body is replayed to the bounded read below, so nothing is read from the wire twice.
                            try
                            {
#if NET9_0_OR_GREATER
                                await httpResponseMessage.Content.LoadIntoBufferAsync(MaximumResponseSize, cancellationToken).ConfigureAwait(false);
#else
                                // The overload which takes a CancellationToken was only added in .NET 9.
                                await httpResponseMessage.Content.LoadIntoBufferAsync(MaximumResponseSize).ConfigureAwait(false);
#endif
                            }
                            catch (OperationCanceledException)
                            {
                                outcome = cancellationToken.IsCancellationRequested ? "cancelled" : "transport_error";
                                throw;
                            }
                            catch (HttpRequestException)
                            {
                                outcome = "response_too_large";

                                // The service returned more than we are willing to allocate, so the response cannot be used and
                                // must not be handed to the handler.
                                Logger.AtProtoClientResponseTooLarge(_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method, MaximumResponseSize);

                                result.AtErrorDetail = new AtErrorDetail
                                {
                                    Instance = httpRequestMessage.RequestUri,
                                    HttpMethod = httpRequestMessage.Method,
                                    Error = "ResponseTooLarge",
                                    Message = $"The response exceeded the maximum of {MaximumResponseSize} bytes."
                                };

                                return result;
                            }

                            await OnResponseReceived(httpResponseMessage, cancellationToken).ConfigureAwait(false);
                        }

                        if (httpResponseMessage.IsSuccessStatusCode)
                        {
                            outcome = "success";

                            _metrics.SuccessfulRequests.Add(
                                1,
                                new KeyValuePair<string, object?>("server", service.Host.ToString()),
                                new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                                new KeyValuePair<string, object?>("http_method", httpMethod.ToString()));

                            Logger.AtProtoClientRequestSucceeded
                                (_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method);

                            if (typeof(TResult) == typeof(EmptyResponse))
                            {
                                result.Result = new EmptyResponse() as TResult;
                            }
                            else if (typeof(TResult) == typeof(Stream))
                            {
                                Stream stream = await AwaitTransportAsync(httpResponseMessage.Content.ReadAsStreamAsync(cancellationToken)).ConfigureAwait(false);
                                result.Result = (TResult)(object)AtProtoServer.OwnResponseStream(stream, httpResponseMessage);
                                responseOwnershipTransferred = true;
                            }
                            else
                            {
                                using PooledContent? responseContent = await AwaitTransportAsync(HttpContentReader.ReadAsPooledBytes(
                                    httpResponseMessage.Content,
                                    MaximumResponseSize,
                                    cancellationToken)).ConfigureAwait(false);

                                if (responseContent is null)
                                {
                                    outcome = "response_too_large";

                                    // The service returned more than we are willing to allocate, so the response cannot be used.
                                    Logger.AtProtoClientResponseTooLarge(_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method, MaximumResponseSize);

                                    result.AtErrorDetail = new AtErrorDetail
                                    {
                                        Instance = httpRequestMessage.RequestUri,
                                        HttpMethod = httpRequestMessage.Method,
                                        Error = "ResponseTooLarge",
                                        Message = $"The response exceeded the maximum of {MaximumResponseSize} bytes."
                                    };

                                    return result;
                                }

                                try
                                {
                                    if (typeof(TResult) == typeof(string))
                                    {
                                        result.Result = responseContent.ToString() as TResult;
                                    }
                                    else if (typeof(TResult) == typeof(JsonNode))
                                    {
                                        result.Result = JsonNode.Parse(responseContent.Span) as TResult;
                                    }
                                    else if (typeof(TResult) == typeof(JsonObject))
                                    {
                                        result.Result = JsonObject.Parse(responseContent.Span) as TResult;
                                    }
                                    else if (typeof(TResult) == typeof(JsonDocument))
                                    {
                                        // A JsonDocument must own its memory after the pooled buffer is returned.
                                        result.Result = JsonDocument.Parse(responseContent.Span.ToArray()) as TResult;
                                    }
                                    else
                                    {
                                        result.Result = JsonSerializer.Deserialize<TResult>(
                                            responseContent.Span,
                                            jsonSerializerOptions);
                                    }
                                }
                                catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
                                {
                                    outcome = "deserialization_error";

                                    _metrics.DeserializationFailures.Add(
                                        1,
                                        new KeyValuePair<string, object?>("server", service.Host.ToString()),
                                        new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                                        new KeyValuePair<string, object?>("http_method", httpMethod.ToString()),
                                        new KeyValuePair<string, object?>("type", typeof(TResult).FullName));
                                    Logger.AtProtoClientResponseDeserializationThrew(_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method, ex);
                                    result.AtErrorDetail = new AtErrorDetail
                                    {
                                        Instance = httpRequestMessage.RequestUri,
                                        HttpMethod = httpRequestMessage.Method,
                                        Error = "InvalidResponse",
                                        Message = "The response could not be decoded."
                                    };
                                }
                            }
                        }
                        else
                        {
                            outcome = "http_error";

                            _metrics.FailedRequests.Add(
                                1,
                                new KeyValuePair<string, object?>("server", service.Host.ToString()),
                                new KeyValuePair<string, object?>("http_status_code", (int)httpResponseMessage.StatusCode),
                                new KeyValuePair<string, object?>("xrpc_endpoint", xrpcEndpoint),
                                new KeyValuePair<string, object?>("http_method", httpMethod.ToString()));

                            string errorContent = await AwaitTransportAsync(HttpContentReader.ReadAsStringTruncating(
                                httpResponseMessage.Content, MaximumResponseSize, cancellationToken)).ConfigureAwait(false);
                            AtErrorDetail atErrorDetail = ExtractErrorDetailFromResponse(
                                httpRequestMessage,
                                httpResponseMessage,
                                errorContent);

                            // Retry if the error returned is there has been a DPoP nonce change and we're sending a DPoP authenticated request.
                            // BadRequest comes from an authorization server, Unauthorized comes from a resource server (the PDS).

                            bool containsDPoPHeader = httpResponseMessage.Headers.ContainsDPoPNonce();

                            if (credentials is IDPoPBoundCredential _ &&
                                retry &&
                                containsDPoPHeader)
                            {
                                // use_dpop_nonce is an OAuth error code (RFC 9449), not an atproto lexicon error name, so it is
                                // matched leniently here whilst AtProtoError.Map matches lexicon names ordinally. Being lenient
                                // can only ever cause an extra nonce-carrying retry, which is the correct response anyway.
                                bool isAuthorizationServerNonceError = httpResponseMessage.StatusCode == HttpStatusCode.BadRequest &&
                                    string.Equals(DPoPNonceRetryError, atErrorDetail.Error, StringComparison.OrdinalIgnoreCase);

                                bool isAuthorizationServerNonceErrorInHeader = httpResponseMessage.StatusCode == HttpStatusCode.BadRequest &&
                                    httpResponseMessage.Headers.WwwAuthenticate is not null &&
                                    httpResponseMessage.Headers.WwwAuthenticate.Count == 1 &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Parameter is not null &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Scheme == "DPoP" &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Parameter!.StartsWith("error=\"use_dpop_nonce\"", StringComparison.OrdinalIgnoreCase);

                                bool isResourceServerNonceErrorInBody = httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized &&
                                    string.Equals(DPoPNonceRetryError, atErrorDetail.Error, StringComparison.OrdinalIgnoreCase);

                                bool isResourceServerNonceErrorInHeader = httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized &&
                                    httpResponseMessage.Headers.WwwAuthenticate is not null &&
                                    httpResponseMessage.Headers.WwwAuthenticate.Count == 1 &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Parameter is not null &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Scheme == "DPoP" &&
                                    httpResponseMessage.Headers.WwwAuthenticate.First().Parameter!.StartsWith("error=\"use_dpop_nonce\"", StringComparison.OrdinalIgnoreCase);

                                if (isAuthorizationServerNonceError ||
                                    isAuthorizationServerNonceErrorInHeader ||
                                    isResourceServerNonceErrorInBody ||
                                    isResourceServerNonceErrorInHeader)
                                {
                                    // We have an error indicating that the DPoP nonce is invalid, and we have a new nonce in the header,
                                    // so update the nonce in the credentials and retry the request with the new nonce.

                                    string? updatedDPoPNonce = httpResponseMessage.GetDPoPNonce();

                                    if (!string.IsNullOrEmpty(updatedDPoPNonce))
                                    {
                                        // The nonce this response carried was already applied when the response was first
                                        // seen, so the credential is holding it and the retry will send a proof built from it.

                                        _metrics.DPoPRetries.Add(1, new KeyValuePair<string, object?>("server", service.Host.ToString()));

                                        RecordDuration();

                                        // Retry
                                        return await MakeRequest(
                                            service: service,
                                            endpoint: endpoint,
                                            record: record,
                                            httpMethod: httpMethod,
                                            requestHeaders: requestHeaders,
                                            contentHeaders: contentHeaders,
                                            credentials: credentials,
                                            httpClient: httpClient,
                                            retry: false,
                                            onCredentialsUpdated: onCredentialsUpdated,
                                            subscribedLabelers: subscribedLabelers,
                                            jsonSerializerOptions: jsonSerializerOptions,
                                            cancellationToken: cancellationToken).ConfigureAwait(false);
                                    }
                                    else
                                    {
                                        Logger.AtProtoClientEncounteredDPoPNonceErrorWithoutANonceHeader(_logger, service, httpMethod);
                                    }
                                }
                            }

                            // An OAuth resource server reports an expired or revoked access token with an RFC 6750 invalid_token
                            // challenge rather than the XRPC ExpiredToken error, so both share the same bounded refresh.
                            bool isOAuthInvalidToken = credentials is IDPoPBoundCredential &&
                                httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized &&
                                httpResponseMessage.Headers.HasDPoPChallengeError(DPoPInvalidTokenError);

                            if (credentials is IAccessCredential &&
                                onCredentialsUpdated?.Target is AtProtoAgent agent &&
                                (string.Equals(atErrorDetail.Error, "ExpiredToken", StringComparison.Ordinal) || isOAuthInvalidToken))
                            {
                                atErrorDetail.CredentialRefresh = await agent.RefreshRejectedCredentials(
                                    rejectedCredential: credentials,
                                    accessToken: httpRequestMessage.Headers.Authorization?.Parameter,
                                    cancellationToken: cancellationToken).ConfigureAwait(false);
                            }

                            result.AtErrorDetail = atErrorDetail;

                            if (typeof(TResult) == typeof(string))
                            {
                                result.Result = atErrorDetail.RawContent as TResult;
                            }

                            Logger.AtProtoClientRequestFailed
                                (_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method, httpResponseMessage.StatusCode, result.AtErrorDetail.Error, result.AtErrorDetail.Message);

                        }

                        result.HttpResponseHeaders = httpResponseMessage.Headers;

                        return result;
                    }
                    finally
                    {
                        if (!responseOwnershipTransferred)
                        {
                            httpResponseMessage.Dispose();
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Logger.AtProtoClientRequestCancelled
                        (_logger, httpRequestMessage.RequestUri!, httpRequestMessage.Method);

                    throw;
                }
                finally
                {
                    if (callerSuppliedContent)
                    {
                        // The content belongs to the caller, who may want to reuse or dispose it themselves, so detach it before
                        // the request message is disposed. Disposing a request message disposes whatever content is attached to it.
                        httpRequestMessage.Content = null;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        catch (Exception) when (outcome is not "cancelled" and not "transport_error")
        {
            outcome = "exception";
            throw;
        }
        finally
        {
            RecordDuration();
        }
    }

#pragma warning disable S2094 // Classes should not be empty
    private sealed record EmptyRequestBody
#pragma warning restore S2094 // Classes should not be empty
    {
    }

    private static class ErrorMapChain
    {
        public static ReadOnlyCollection<Func<AtErrorDetail?, AtErrorDetail?>> Default => new(list: [AtProtoError.Map]);
    }
}
