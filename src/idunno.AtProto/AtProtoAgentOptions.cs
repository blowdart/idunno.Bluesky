// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

/// <summary>
/// Configurable properties to use when creating a new instance of <see cref="AtProtoAgent"/>.
/// </summary>
public class AtProtoAgentOptions
{
    /// <summary>
    /// The default refresh interval used when token expiry is not supplied by the authentication response.
    /// </summary>
    internal static readonly TimeSpan s_defaultCredentialRefreshFallbackInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// The minimum allowed refresh interval used when token expiry is not supplied by the authentication response.
    /// </summary>
    internal static readonly TimeSpan s_minimumCredentialRefreshFallbackInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Default configuration key.
    /// </summary>
    public const string AtProtoAgent = "AtProtoAgent";

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoAgentOptions"/>"/>
    /// </summary>
    public AtProtoAgentOptions()
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoAgentOptions"/>"/>
    /// </summary>
    /// <param name="loggerFactory">The <see cref="ILoggerFactory"/>, if any, to use when creating loggers.</param>
    /// <param name="enableBackgroundTokenRefresh">Flag indicating whether credential refreshes should happen in the background.</param>
    /// <param name="plcDirectoryServer">The server to use when resolving plc DIDs.</param>
    /// <param name="oAuthOptions">Any <see cref="OAuthOptions"/> for the agent.</param>
    /// <param name="httpClientOptions">The HttpClient options for the agent.</param>
    public AtProtoAgentOptions(
        ILoggerFactory? loggerFactory,
        bool enableBackgroundTokenRefresh = true,
        Uri? plcDirectoryServer = null,
        OAuthOptions? oAuthOptions = null,
        HttpClientOptions? httpClientOptions = null) : this()
    {
        LoggerFactory = loggerFactory;
        EnableBackgroundTokenRefresh = enableBackgroundTokenRefresh;

        if (plcDirectoryServer is not null)
        {
            PlcDirectoryServer = plcDirectoryServer;
        }

        OAuthOptions = oAuthOptions;
        HttpClientOptions = httpClientOptions;
    }

    /// <summary>
    /// Creates a new instance of <see cref="AtProtoAgentOptions"/>"/>
    /// </summary>
    /// <param name="loggerFactory">The <see cref="ILoggerFactory"/>, if any, to use when creating loggers.</param>
    /// <param name="httpJsonOptions">Any <see cref="JsonOptions"/> to use during serialization and deserialization.</param>
    /// <param name="oAuthOptions">Any <see cref="OAuthOptions"/> for the agent.</param>
    /// <param name="httpClientOptions">The HttpClient options for the agent.</param>
    /// <param name="enableBackgroundTokenRefresh">Flag indicating whether credential refreshes should happen in the background.</param>
    /// <param name="plcDirectoryServer">The server to use when resolving plc DIDs.</param>
    public AtProtoAgentOptions(
        ILoggerFactory? loggerFactory,
        JsonOptions httpJsonOptions,
        OAuthOptions? oAuthOptions = null,
        HttpClientOptions? httpClientOptions = null,
        bool enableBackgroundTokenRefresh = true,
        Uri? plcDirectoryServer = null) : this(loggerFactory, enableBackgroundTokenRefresh, plcDirectoryServer, oAuthOptions, httpClientOptions)
    {
        HttpJsonOptions = httpJsonOptions;
    }

    /// <summary>
    /// Gets or sets the <see cref="ILoggerFactory"/>, if any, to use when creating loggers.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>
    /// Specifies whether to enable background access token refresh.
    /// </summary>
    public bool EnableBackgroundTokenRefresh { get; set; } = true;

    /// <summary>
    /// Gets or sets the fallback interval between refreshes when the token response does not provide an expiry.
    /// </summary>
    /// <value>The fallback interval. The default is one hour.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 15 minutes.</exception>
    public TimeSpan CredentialRefreshFallbackInterval
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, s_minimumCredentialRefreshFallbackInterval);
            field = value;
        }
    } = s_defaultCredentialRefreshFallbackInterval;

    /// <summary>
    /// Gets or sets the maximum number of background attempts when the refresh request was not sent.
    /// </summary>
    /// <value>The maximum number of attempts, including the first attempt. The default is three.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than one.</exception>
    public int CredentialRefreshMaximumAttempts
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 3;

    /// <summary>
    /// Gets or sets the <see cref="TimeProvider"/> used for time-sensitive operations.
    /// </summary>
    /// <value>The time provider. The default is <see cref="TimeProvider.System"/>.</value>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public TimeProvider TimeProvider
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = TimeProvider.System;

    /// <summary>
    /// Specifies the server to use when resolving plc DIDs.
    /// </summary>
    public Uri PlcDirectoryServer { get; set; } = new("https://plc.directory");

    /// <summary>
    /// Gets or sets any <see cref="JsonOptions"/> to use during serialization and deserialization."/>
    /// </summary>
    /// <remarks>
    /// <para>The agent copies and finalizes these options during construction, after caller configuration.
    /// The agent's serializer options are read-only; the supplied options remain unchanged.</para>
    /// </remarks>
    public JsonOptions? HttpJsonOptions { get; set; }

    internal virtual JsonOptions? GetHttpJsonOptions() => HttpJsonOptions;

    /// <summary>
    /// Gets or sets any OAuth options for the agent.
    /// </summary>
    public OAuthOptions? OAuthOptions { get; set; }

    /// <summary>
    /// Gets or sets any HttpClient options for the agent.
    /// </summary>
    /// <para>
    /// Setting <see cref="HttpClientOptions.CheckCertificateRevocationList"/>to <see langword="false" /> can introduce security vulnerabilities. Only set this value to
    /// <see langword="false"/> if you are using a debugging proxy which does not support CRLs.
    /// </para>
    public HttpClientOptions? HttpClientOptions { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response when resolving a handle.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   The host a handle is resolved through is chosen by whoever owns the handle, so its response is untrusted and the
    ///   amount read from it is limited. Raise this only if you need to resolve handles through a host which pads its response.
    /// </para>
    /// </remarks>
    public int MaximumWellKnownResponseSize
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = AtProtoServer.DefaultMaximumWellKnownResponseSize;

    /// <summary>
    /// Gets or sets the maximum number of HTTPS redirects to follow when resolving a handle through <c>/.well-known/atproto-did</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is negative.</exception>
    /// <remarks>
    /// <para>The default is one redirect. Set this property to zero to disable redirects for handle resolution.</para>
    /// </remarks>
    public int MaximumHandleResolutionRedirects
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = AtProtoServer.DefaultMaximumHandleResolutionRedirects;

    /// <summary>
    /// Gets or sets a flag indicating whether handle-resolution redirects must stay on the handle's own origin.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   When <see langword="true"/>, a <c>/.well-known/atproto-did</c> redirect is followed only if its scheme, host and port
    ///   match <c>https://{handle}</c>. When <see langword="false"/>, the default, redirects to other HTTPS hosts are also followed.
    ///   A redirect from HTTPS to any other scheme is always rejected, whatever this setting.
    /// </para>
    /// </remarks>
    public bool RestrictHandleResolutionRedirectsToSameOrigin { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of bytes buffered from an XRPC response body. Defaults to <see cref="AtProtoHttpClient.DefaultMaximumResponseSize"/>.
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
    ///   Successful streamed responses, such as chat account exports and repository CAR downloads, are not limited
    ///   by this setting. Their callers must dispose the streams and bound consumption as needed. Error bodies remain
    ///   bounded. An HTTP client's configured response callback buffers responses under its limit before invocation,
    ///   including streamed responses, and rejects larger responses without invoking the callback.
    /// </para>
    /// </remarks>
    public int MaximumResponseSize
    {
        get;

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = AtProtoHttpClient.DefaultMaximumResponseSize;
}
