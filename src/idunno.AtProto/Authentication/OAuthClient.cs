// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.DPoP;
using Duende.IdentityModel.OidcClient.Results;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Helper methods for oauth authentication.
/// </summary>
/// <remarks>
/// <para>
///   An instance carries the state of a single login: the DPoP proof key, the authorize state holding the PKCE code
///   verifier, and the authority and service the issued token is validated against. Starting a second login on the same
///   instance replaces all of it, so an instance must not be shared between logins or between users. Every login starts
///   with a new instance, and a login which is completed in a later request is resumed by restoring <see cref="State"/>
///   onto a new instance.
/// </para>
/// <para>
///   The state is published and read as a set, so a caller reading <see cref="State"/> whilst another thread is starting
///   a login sees either all of the previous login or all of the new one, never a proof key from one paired with the
///   authorize state of another.
/// </para>
/// </remarks>
public class OAuthClient
{
    /// <summary>
    /// The token type an authorization server issues for a DPoP bound access token.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   RFC 9449 requires the token type of a DPoP bound token to be <c>DPoP</c>. An authorization server which answers
    ///   with <c>Bearer</c> has issued a token which is not bound to the proof key, and which anything that steals it can
    ///   replay. Treating that as a DPoP credential would leave the SDK believing a token is sender constrained when it
    ///   is not.
    /// </para>
    /// </remarks>
    private const string DPoPTokenType = "DPoP";

    private readonly OAuthOptions? _options;
    private readonly TimeProvider _timeProvider;

#if NET9_0_OR_GREATER
    private readonly Lock _stateLock = new();
#else
    private readonly object _stateLock = new();
#endif

    // The cached OidcClient is held alongside the proof key and authority it was built for. An OidcClient signs the token
    // request with the key it was configured with, so one built for a previous login would bind the issued token to that
    // key whilst the credentials returned to the caller carry the key of the login actually being processed.
    private OidcClient? _oidcClient;
    private string? _oidcClientProofKey;
    private Uri? _oidcClientAuthority;
    private string? _oidcClientSigningKeyId;

    private readonly Func<HttpClient, HttpClient> _clientConfigurationHandler = (httpClient) => { return httpClient; };
    private readonly Func<HttpMessageHandler> _innerFactoryHandler = () => { throw new OAuthException("Handler factory not configured"); };
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<OAuthClient> _logger;

    // Internal state parameters
    private Guid _correlationId = Guid.NewGuid();
    // Each install gets a fresh identity, even when the same saved state is restored again.
    private object? _loginGeneration;
    private AuthorizeState? _authorizeState;
    private Uri? _expectedAuthority;
    private Uri? _expectedService;
    private Did? _expectedDid;
    private string? _expectedIssuer;
    private string? _proofKey;
    private IDictionary<string, string>? _stateExtraProperties;
    private string? _loginClientId;
    private string? _loginRequestedScope;
    private string? _loginSigningKeyId;
    private DPoPNonceStore? _loginNonces;

    private OAuthClient(ILoggerFactory? loggerFactory = null, OAuthOptions? options = null, TimeProvider? timeProvider = null)
    {
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<OAuthClient>();

        options?.Validate();
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal OAuthClient(
        Func<HttpClient, HttpClient> httpClientConfigurator,
        Func<HttpMessageHandler> innerHandlerFactory,
        ILoggerFactory? loggerFactory = null,
        OAuthOptions? options = null,
        TimeProvider? timeProvider = null) : this(loggerFactory, options, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClientConfigurator);
        ArgumentNullException.ThrowIfNull(innerHandlerFactory);
        _clientConfigurationHandler = httpClientConfigurator;
        _innerFactoryHandler = innerHandlerFactory;
    }

    /// <summary>
    /// Gets the default scopes an Oauth login or refresh will request.
    /// </summary>
    public static IEnumerable<string> DefaultScopes => ["atproto"];

    /// <summary>
    /// Resolves an identifier and verifies its PDS and authorization server using the protected OAuth transport.
    /// </summary>
    /// <param name="identifier">The account handle or DID.</param>
    /// <param name="cancellationToken">A token that cancels the resolution.</param>
    /// <param name="validatePds">An optional validator invoked after resolving the PDS and before contacting it.</param>
    /// <param name="validateAuthorizationServer">An optional validator invoked after resolving the authorization server.</param>
    /// <param name="allowInsecureProtocolsForDiscovery">Whether the discovery validators may allow HTTP.</param>
    /// <param name="allowLoopback">Whether the discovery validators may allow loopback addresses.</param>
    /// <returns>The verified DID, PDS and authorization server.</returns>
    internal Task<(Did Did, Uri Pds, Uri Authority)> ResolveIdentifier(
        AtIdentifier identifier,
        CancellationToken cancellationToken,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validatePds = null,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validateAuthorizationServer = null,
        bool allowInsecureProtocolsForDiscovery = false,
        bool allowLoopback = false)
    {
        ArgumentNullException.ThrowIfNull(identifier);

        return CreateIdentityValidator().ResolveIdentifier(
            identifier: identifier,
            cancellationToken: cancellationToken,
            validatePds: validatePds,
            validateAuthorizationServer: validateAuthorizationServer,
            allowInsecureProtocolsForDiscovery: allowInsecureProtocolsForDiscovery,
            allowLoopback: allowLoopback);
    }

    /// <summary>
    /// Gets the maximum number of bytes to read from an XRPC response body.
    /// </summary>
    internal int MaximumResponseSize { get; init; } = AtProtoHttpClient.DefaultMaximumResponseSize;

    internal int MaximumWellKnownResponseSize { get; init; } = AtProtoServer.DefaultMaximumWellKnownResponseSize;

    /// <summary>
    /// Gets the maximum number of HTTPS redirects to follow when resolving a login handle.
    /// </summary>
    internal int MaximumHandleResolutionRedirects { get; init; } = AtProtoServer.DefaultMaximumHandleResolutionRedirects;

    /// <summary>
    /// Gets a flag indicating whether login handle-resolution redirects must stay on the handle's own origin.
    /// </summary>
    internal bool RestrictHandleResolutionRedirectsToSameOrigin { get; init; }

    internal Uri PlcDirectory { get; init; } = idunno.DidPlcDirectory.DirectoryAgent.s_defaultDirectoryServer;

    /// <summary>
    /// Gets or sets the state the needs to be held between starting the authorize request and the parsing the response
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when setting to <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the <see cref="OAuthLoginState.ExpectedAuthority"/> or <see cref="OAuthLoginState.ExpectedService"/> of the
    /// value being set is not an absolute http or https uri.
    /// </exception>
    /// <exception cref="OAuthException">The saved state lacks valid identity-binding information.</exception>
    /// <remarks>
    /// <para>
    ///   <see cref="OAuthLoginState.ExpectedAuthority"/> identifies the authorization server used for the token exchange.
    ///   It is validated when state is restored, and the saved state must be protected against tampering.
    /// </para>
    /// </remarks>
    public OAuthLoginState? State
    {
        get
        {
            lock (_stateLock)
            {
                if (_authorizeState == null ||
                    _expectedAuthority == null ||
                    _expectedIssuer == null ||
                    _proofKey == null)
                {
                    return null;
                }
                else
                {
                    return new OAuthLoginState(
                        _authorizeState,
                        _expectedAuthority.ToString(),
                        _expectedService?.ToString(),
                        _proofKey,
                        _correlationId,
                        _stateExtraProperties)
                    {
                        OAuthClientId = _loginClientId,
                        RequestedScope = _loginRequestedScope,
                        ClientSigningKeyId = _loginSigningKeyId,
                        IdentityBindingVersion = 1,
                        IdentityBindingKind = _expectedDid is null ? "server" : "identifier",
                        ExpectedDid = _expectedDid?.ToString(),
                        ExpectedIssuer = _expectedIssuer,
                        DPoPNonces = _loginNonces?.Snapshot ?? new Dictionary<string, string>()
                    };
                }
            }
        }

        internal set
        {
            ArgumentNullException.ThrowIfNull(value);

            if (value.IdentityBindingVersion != 1 || string.IsNullOrEmpty(value.ExpectedIssuer))
            {
                throw new OAuthException("The saved OAuth login state lacks identity binding. Restart the login.");
            }

            Uri expectedAuthority = ParseLoginStateUri(value.ExpectedAuthority, nameof(OAuthLoginState.ExpectedAuthority));
            Uri? expectedService = value.ExpectedService is null ? null : ParseLoginStateUri(value.ExpectedService, nameof(OAuthLoginState.ExpectedService));
            CreateIdentityValidator().ValidateIssuer(expectedAuthority);
            if (expectedService is not null)
            {
                CreateIdentityValidator().ValidateOrigin(expectedService);
            }

            Did? expectedDid = null;
            if (value.ExpectedDid is not null && !Did.TryParse(value.ExpectedDid, out expectedDid))
            {
                throw new OAuthException("The saved OAuth login state contains an invalid expected DID.");
            }

            bool identifierBinding = string.Equals(value.IdentityBindingKind, "identifier", StringComparison.Ordinal) &&
                expectedDid is not null && expectedService is not null;
            bool serverBinding = string.Equals(value.IdentityBindingKind, "server", StringComparison.Ordinal) &&
                expectedDid is null;
            if (!string.Equals(value.ExpectedIssuer, OAuthIdentityValidator.GetIssuerIdentifier(expectedAuthority), StringComparison.Ordinal) ||
                (!identifierBinding && !serverBinding))
            {
                throw new OAuthException("The saved OAuth login state contains invalid identity binding.");
            }
            DPoPNonceStore nonces = new();
            nonces.Restore(value.DPoPNonces);

            lock (_stateLock)
            {
                ClearOidcClient();
                _loginGeneration = new object();
                _authorizeState = value;
                _expectedAuthority = expectedAuthority;
                _expectedService = expectedService;
                _expectedDid = expectedDid;
                _expectedIssuer = value.ExpectedIssuer;
                _proofKey = value.ProofKey;
                _correlationId = value.CorrelationId;
                _stateExtraProperties = value.ExtraProperties;
                _loginClientId = value.OAuthClientId;
                _loginRequestedScope = value.RequestedScope;
                _loginSigningKeyId = value.ClientSigningKeyId;
                _loginNonces = nonces;
            }
        }
    }

    /// <summary>
    /// Loads validated authorization metadata before generating a new session's proof key.
    /// </summary>
    private async Task<DiscoveryDocumentResponse> GetAuthorizationMetadata(Uri authority, CancellationToken cancellationToken)
    {
        using HttpClient httpClient = new(_innerFactoryHandler());
        using HttpClient configuredClient = _clientConfigurationHandler(httpClient);
        DiscoveryPolicy policy = new OidcClientOptions().Policy.Discovery;

        return await GetAuthorizationMetadata(configuredClient, authority, policy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads authorization metadata with the configured discovery policy and reports discovery errors before any token exchange.
    /// </summary>
    private static async Task<DiscoveryDocumentResponse> GetAuthorizationMetadata(
        HttpClient httpClient,
        Uri authority,
        DiscoveryPolicy policy,
        CancellationToken cancellationToken)
    {
        policy.Authority = OAuthIdentityValidator.GetIssuerIdentifier(authority);
        Uri metadataUri = OAuthIdentityValidator.GetAuthorizationMetadataUri(authority);
        policy.DiscoveryDocumentPath = OAuthIdentityValidator.GetAuthorizationMetadataPath(authority);
        using DiscoveryDocumentRequest request = new()
        {
            Address = metadataUri.GetLeftPart(UriPartial.Authority),
            Policy = policy
        };
        DiscoveryDocumentResponse metadata = await httpClient.GetDiscoveryDocumentAsync(request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (metadata.IsError)
        {
            string message = $"Could not load authorization server metadata: {metadata.Error}";
            throw metadata.Exception is { } exception
                ? new OAuthException(message, exception)
                : new OAuthException(message);
        }

        if (string.IsNullOrWhiteSpace(metadata.Issuer) ||
            string.IsNullOrWhiteSpace(metadata.AuthorizeEndpoint) ||
            string.IsNullOrWhiteSpace(metadata.TokenEndpoint) ||
            (policy.RequireKeySet && metadata.KeySet is null))
        {
            throw new OAuthException("Authorization server metadata is missing the issuer, a required endpoint, or the required key set.");
        }

        return metadata;
    }

    /// <summary>
    /// Configures discovery to request metadata from the issuer's RFC 8414 location while validating its original issuer identifier.
    /// </summary>
    private static void ConfigureOidcDiscovery(OidcClientOptions oidcOptions, Uri authority)
    {
        Uri metadataUri = OAuthIdentityValidator.GetAuthorizationMetadataUri(authority);
        oidcOptions.Authority = metadataUri.GetLeftPart(UriPartial.Authority);
        // AT Protocol issuers are origins, so Duende's endpoint validation checks endpoints against the issuer origin.
        oidcOptions.Policy.Discovery.Authority = OAuthIdentityValidator.GetIssuerIdentifier(authority);
        oidcOptions.Policy.Discovery.DiscoveryDocumentPath = OAuthIdentityValidator.GetAuthorizationMetadataPath(authority);
    }

    /// <summary>
    /// Supplies validated metadata to the OIDC client so it does not run discovery again.
    /// </summary>
    private static ProviderInformation CreateProviderInformation(DiscoveryDocumentResponse metadata) =>
        new()
        {
            IssuerName = metadata.Issuer,
            KeySet = metadata.KeySet,
            AuthorizeEndpoint = metadata.AuthorizeEndpoint,
            PushedAuthorizationRequestEndpoint = metadata.PushedAuthorizationRequestEndpoint,
            TokenEndpoint = metadata.TokenEndpoint,
            EndSessionEndpoint = metadata.EndSessionEndpoint,
            UserInfoEndpoint = metadata.UserInfoEndpoint,
            TokenEndPointAuthenticationMethods = metadata.TokenEndpointAuthenticationMethodsSupported
        };

    /// <summary>
    /// Generates a new proof key for a mutually supported algorithm, preferring P-256.
    /// </summary>
    private static string CreateProofKey(IEnumerable<string> algorithms)
    {
        HashSet<string> supported = new(algorithms, StringComparer.Ordinal);
        if (supported.Contains("ES256"))
        {
            return JsonWebKeys.CreateECDsaJson("ES256");
        }

        if (supported.Contains("PS256"))
        {
            return JsonWebKeys.CreateRsaJson("PS256");
        }

        if (supported.Contains("RS256"))
        {
            return JsonWebKeys.CreateRsaJson("RS256");
        }

        throw new OAuthException("The authorization server does not advertise a supported DPoP signing algorithm (ES256, PS256 or RS256).");
    }

    private static Uri ParseLoginStateUri(string uri, string propertyName)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsedUri) ||
            (!parsedUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.Ordinal) &&
             !parsedUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"{propertyName} is not an absolute http or https uri.", nameof(uri));
        }

        return parsedUri;
    }

    /// <summary>
    /// Builds an OAuth authorization URI for starting the OAuth flow.
    /// </summary>
    /// <param name="service">The service to acquire a token for.</param>
    /// <param name="authority">The authorization server to use.</param>
    /// <param name="returnUri">The redirect URI where the oauth server should send tokens back to.</param>
    /// <param name="clientId">The client ID</param>
    /// <param name="scopes">A collection of scopes to request. Defaults to "atproto".</param>
    /// <param name="handle">The handle to acquire a token for.</param>
    /// <param name="uriExtraParameters">Any extra parameters to attach to the URI.</param>
    /// <param name="stateExtraProperties">Any extra properties to attach to the state.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="clientId"/> is <see langword="null"/> or white space and no default <see cref="OAuthOptions.ClientId" /> has been set on <see cref="OAuthOptions"/>.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="returnUri"/>, <paramref name="authority"/> or <paramref name="scopes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="scopes"/> is empty.</exception>
    /// <exception cref="OAuthException">Thrown when the authorize state cannot be prepared or encounters an error during preparation.</exception>
    /// <remarks>
    /// <para>
    ///   The supplied <paramref name="service"/> is pinned to this login. The returned account's DID document must
    ///   identify that PDS. If <paramref name="handle"/> is supplied, the verified DID is also bound to the login.
    ///   Use <see cref="BuildOAuth2LoginUriFromAuthority"/> when the PDS is not known.
    /// </para>
    /// </remarks>
    public Task<Uri> BuildOAuth2LoginUri(
        Uri service,
        Uri authority,
        Uri returnUri,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        Handle? handle = null,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters = null,
        IDictionary<string, string>? stateExtraProperties = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);

        return BuildOAuth2LoginUriCore(
            service: service,
            authority: authority,
            returnUri: returnUri,
            clientId: clientId,
            scopes: scopes,
            identifier: handle,
            resolvedIdentity: null,
            uriExtraParameters: uriExtraParameters,
            stateExtraProperties: stateExtraProperties,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Builds an authorization URI from an identifier and identity that have already been verified together.
    /// </summary>
    /// <param name="service">The verified PDS.</param>
    /// <param name="authority">The verified authorization server.</param>
    /// <param name="returnUri">The redirect URI.</param>
    /// <param name="handle">The verified account handle to use as the login hint.</param>
    /// <param name="resolvedIdentity">The DID, PDS and authorization server resolved for <paramref name="handle"/>.</param>
    /// <param name="scopes">The requested scopes, or <see langword="null"/> to use the configured scopes.</param>
    /// <param name="uriExtraParameters">Additional authorization parameters.</param>
    /// <param name="stateExtraProperties">Additional properties to retain in the login state.</param>
    /// <param name="cancellationToken">A token that cancels the authorization request.</param>
    /// <returns>A URI for the authorization request.</returns>
    internal Task<Uri> BuildOAuth2LoginUriForResolvedIdentity(
        Uri service,
        Uri authority,
        Uri returnUri,
        Handle handle,
        (Did Did, Uri Pds, Uri Authority) resolvedIdentity,
        IEnumerable<string>? scopes,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters,
        IDictionary<string, string>? stateExtraProperties,
        CancellationToken cancellationToken)
    {
        return BuildOAuth2LoginUriCore(
            service: service,
            authority: authority,
            returnUri: returnUri,
            clientId: null,
            scopes: scopes,
            identifier: handle,
            resolvedIdentity: resolvedIdentity,
            uriExtraParameters: uriExtraParameters,
            stateExtraProperties: stateExtraProperties,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Builds an OAuth authorization URI for an authorization server without an initially known PDS.
    /// </summary>
    /// <param name="authority">The authorization server.</param>
    /// <param name="returnUri">The redirect URI.</param>
    /// <param name="clientId">The client identifier, or <see langword="null"/> to use the configured identifier.</param>
    /// <param name="scopes">The requested scopes, or <see langword="null"/> to use the configured scopes.</param>
    /// <param name="uriExtraParameters">Additional authorization parameters.</param>
    /// <param name="stateExtraProperties">Additional properties to retain in the login state.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A URI for the authorization request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="authority"/> or <paramref name="returnUri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client identifier is missing.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="scopes"/> is empty.</exception>
    /// <exception cref="OAuthException">The authorization server metadata or login request is invalid.</exception>
    /// <remarks>
    /// <para>
    ///   The PDS is discovered from the returned account DID after authorization. Its authorization server must
    ///   match <paramref name="authority"/> before credentials are returned.
    /// </para>
    /// </remarks>
    public Task<Uri> BuildOAuth2LoginUriFromAuthority(
        Uri authority,
        Uri returnUri,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters = null,
        IDictionary<string, string>? stateExtraProperties = null,
        CancellationToken cancellationToken = default) =>
        BuildOAuth2LoginUriCore(
            service: null,
            authority: authority,
            returnUri: returnUri,
            clientId: clientId,
            scopes: scopes,
            identifier: null,
            resolvedIdentity: null,
            uriExtraParameters: uriExtraParameters,
            stateExtraProperties: stateExtraProperties,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Builds an OAuth authorization URI for an account identified by <paramref name="did"/>.
    /// </summary>
    /// <param name="did">The expected account DID.</param>
    /// <param name="returnUri">The redirect URI.</param>
    /// <param name="clientId">The client identifier, or <see langword="null"/> to use the configured identifier.</param>
    /// <param name="scopes">The requested scopes, or <see langword="null"/> to use the configured scopes.</param>
    /// <param name="uriExtraParameters">Additional authorization parameters.</param>
    /// <param name="stateExtraProperties">Additional properties to retain in the login state.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A URI for the authorization request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="did"/> or <paramref name="returnUri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client identifier is missing.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="scopes"/> is empty.</exception>
    /// <exception cref="OAuthException">The account or authorization server cannot be verified, or the login request is invalid.</exception>
    public async Task<Uri> BuildOAuth2LoginUriForDid(
        Did did,
        Uri returnUri,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters = null,
        IDictionary<string, string>? stateExtraProperties = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(did);

        (Did resolvedDid, Uri service, Uri authority) = await CreateIdentityValidator().ResolveIdentifier(did, cancellationToken).ConfigureAwait(false);

        return await BuildOAuth2LoginUriCore(
            service: service,
            authority: authority,
            returnUri: returnUri,
            clientId: clientId,
            scopes: scopes,
            identifier: resolvedDid,
            resolvedIdentity: (resolvedDid, service, authority),
            uriExtraParameters: uriExtraParameters,
            stateExtraProperties: stateExtraProperties,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Prepares an authorization request and binds its verified identity context to the saved state.
    /// </summary>
    private async Task<Uri> BuildOAuth2LoginUriCore(
        Uri? service,
        Uri authority,
        Uri returnUri,
        string? clientId,
        IEnumerable<string>? scopes,
        AtIdentifier? identifier,
        (Did Did, Uri Pds, Uri Authority)? resolvedIdentity,
        IEnumerable<KeyValuePair<string, string>>? uriExtraParameters,
        IDictionary<string, string>? stateExtraProperties,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(returnUri);
        CreateIdentityValidator().ValidateIssuer(authority);
        if (service is not null)
        {
            CreateIdentityValidator().ValidateOrigin(service);
        }

        clientId ??= _options?.ClientId;
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

        string[]? requestedScopes = scopes is null ? null : [.. scopes];

        if (requestedScopes is not null)
        {
            ArgumentOutOfRangeException.ThrowIfZero(requestedScopes.Length);
        }

        requestedScopes ??= _options is null ? null : [.. _options.GetRequestedScopes()];
        requestedScopes ??= [.. DefaultScopes];

        string scopeString = string.Join(" ", requestedScopes.Where(s => !string.IsNullOrEmpty(s)));

        Did? expectedDid = null;
        if (resolvedIdentity is { } verifiedIdentity)
        {
            bool identifierMatchesDid = identifier switch
            {
                Did identifierDid => identifierDid == verifiedIdentity.Did,
                Handle => true,
                _ => false
            };
            if (!identifierMatchesDid ||
                service != verifiedIdentity.Pds ||
                !string.Equals(
                    OAuthIdentityValidator.GetIssuerIdentifier(authority),
                    OAuthIdentityValidator.GetIssuerIdentifier(verifiedIdentity.Authority),
                    StringComparison.Ordinal))
            {
                throw new OAuthException("The account's PDS or authorization server does not match the requested endpoints.");
            }

            expectedDid = verifiedIdentity.Did;
        }
        else if (identifier is not null)
        {
            (Did did, Uri pds, Uri resolvedAuthority) = await CreateIdentityValidator().ResolveIdentifier(identifier, cancellationToken, service).ConfigureAwait(false);
            if (service != pds ||
                !string.Equals(
                    OAuthIdentityValidator.GetIssuerIdentifier(authority),
                    OAuthIdentityValidator.GetIssuerIdentifier(resolvedAuthority),
                    StringComparison.Ordinal))
            {
                throw new OAuthException("The account's PDS or authorization server does not match the requested endpoints.");
            }

            expectedDid = did;
        }

        DiscoveryDocumentResponse metadata = await GetAuthorizationMetadata(authority, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(metadata.Issuer, OAuthIdentityValidator.GetIssuerIdentifier(authority), StringComparison.Ordinal))
        {
            throw new OAuthException("The authorization server metadata issuer does not match its origin.");
        }
        string proofKey = CreateProofKey(metadata.DPoPSigningAlgorithmsSupported);

        // Special case the client ID if it matches localhost to add the desired scope as query string parameters.
        // See Localhost Client Development at https://atproto.com/specs/oauth#clients.
        if (clientId == "http://localhost")
        {
            clientId = QueryHelpers.AddQueryString(clientId, "scope", scopeString);
        }

        string? signingKeyId = clientId.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) ? null : _options?.ClientSigningKey?.KeyId;
        if (signingKeyId is not null &&
            !metadata.TokenEndpointAuthenticationSigningAlgorithmsSupported.Contains(OAuthClientSigningKey.Algorithm, StringComparer.Ordinal))
        {
            throw new OAuthException("The authorization server does not support the configured ES256 client signing keys.");
        }

        DPoPNonceStore nonces = new();
        OidcClientOptions oidcClientOptions = BuildOidcClientOptions(
            proofKey: proofKey,
            authority: authority,
            clientId: clientId,
            returnUri: returnUri,
            scopes: requestedScopes,
            signingKeyId: signingKeyId,
            nonces: nonces);
        oidcClientOptions.ProviderInformation = CreateProviderInformation(metadata);

        OidcClient oidcClient = new(oidcClientOptions);

        Parameters? extraParameters = null;

        if (identifier is not null)
        {
            extraParameters = [KeyValuePair.Create("login_hint", identifier.ToString())];
        }

        if (uriExtraParameters is not null && uriExtraParameters.Any())
        {
            if (extraParameters is null)
            {
                extraParameters = [.. uriExtraParameters];
            }
            else
            {
                extraParameters.AddRange(uriExtraParameters);
            }
        }

        AuthorizeState authorizeState = await oidcClient.PrepareLoginAsync(extraParameters, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (authorizeState is null)
        {
            throw new OAuthException("state preparation failed");
        }
        else if (authorizeState.IsError)
        {
            throw new OAuthException(authorizeState.Error);
        }
        else
        {
            // Nothing on the instance has been touched until this point, so a login which fails to prepare leaves any
            // previously prepared login intact rather than pairing its authorize state with a new proof key.
            Guid correlationId = Guid.NewGuid();

            lock (_stateLock)
            {
                _loginGeneration = new object();
                _oidcClient = oidcClient;
                _oidcClientProofKey = proofKey;
                _oidcClientAuthority = authority;
                _oidcClientSigningKeyId = signingKeyId;

                _proofKey = proofKey;
                _expectedAuthority = authority;
                _expectedService = service;
                _expectedDid = expectedDid;
                _expectedIssuer = metadata.Issuer;
                _authorizeState = authorizeState;
                _loginClientId = clientId;
                _loginRequestedScope = scopeString;
                _loginSigningKeyId = signingKeyId;
                _loginNonces = nonces;
                _correlationId = correlationId;

                // Replaced rather than merged, and copied rather than aliased, so a second login on this instance neither
                // inherits the extra properties of the first nor tracks later changes to the caller's dictionary.
                _stateExtraProperties = stateExtraProperties is null
                    ? null
                    : new Dictionary<string, string>(stateExtraProperties, StringComparer.Ordinal);
            }

            Uri startUri = new(authorizeState.StartUrl);

            Logger.OAuthLoginUriGenerated(_logger, authority, startUri, correlationId);

            return startUri;
        }
    }

    /// <summary>
    /// Processes the login response received from the client URI generated from CreateOAuth2StartUri().
    /// </summary>
    /// <param name="callbackData">The data returned to the callback URI</param>
    /// <param name="clientId">The client ID</param>
    /// <param name="scopes">A collection of scopes to request. Defaults to "atproto".</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="clientId"/> is <see langword="null"/> or white space and no default <see cref="OAuthOptions.ClientId" /> has been set on <see cref="OAuthOptions"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="callbackData"/> is <see langword="null"/>.</exception>
    /// <exception cref="OAuthException">Thrown when the internal state of this instance is faulty.</exception>
    public async Task<DPoPAccessCredentials?> ProcessOAuth2LoginResponse(
        string callbackData,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callbackData);
        string proofKey;
        AuthorizeState authorizeState;
        Uri? expectedService;
        Uri expectedAuthority;
        Did? expectedDid;
        string expectedIssuer;
        Guid correlationId;
        object? loginGeneration;
        string? savedScope;
        string? signingKeyId;
        DPoPNonceStore nonces;
        TokenResponseCapture tokenResponse = new();

        // Snapshot the login state as a set, so the rest of the exchange works against one consistent login even if
        // another thread starts a new one part way through.
        lock (_stateLock)
        {
            if (_proofKey is null ||
                _authorizeState is null ||
                _expectedAuthority is null ||
                _expectedIssuer is null)
            {
                throw new OAuthException("There is no login in progress on this instance. Start one with BuildOAuth2LoginUri(), or restore a saved one by setting State.");
            }

            proofKey = _proofKey;
            authorizeState = _authorizeState;
            expectedService = _expectedService;
            expectedAuthority = _expectedAuthority;
            expectedDid = _expectedDid;
            expectedIssuer = _expectedIssuer;
            correlationId = _correlationId;
            loginGeneration = _loginGeneration;
            clientId ??= _loginClientId;
            savedScope = _loginRequestedScope;
            signingKeyId = _loginSigningKeyId;
            nonces = _loginNonces ?? new();
        }

        // This login's state is discarded however this call ends, without discarding a login installed since the snapshot.
        // The authorize state carries a single use PKCE code verifier
        // which the authorization server has spent by the time a response is processed, and the proof key is a private key,
        // so neither has any further use to this instance and both remain readable through State until they are cleared.
        try
        {
            int queryStart = callbackData.IndexOf('?', StringComparison.Ordinal);
            string query = queryStart >= 0 ? callbackData[queryStart..] : callbackData;
            Dictionary<string, Microsoft.Extensions.Primitives.StringValues> parameters = QueryHelpers.ParseQuery(query);
            if (!parameters.TryGetValue("iss", out Microsoft.Extensions.Primitives.StringValues issuers) ||
                issuers.Count != 1 ||
                !string.Equals(issuers[0], expectedIssuer, StringComparison.Ordinal))
            {
                throw new OAuthException("The authorization response issuer does not match the login.");
            }

            clientId ??= _options?.ClientId;
            ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

            signingKeyId ??= clientId.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) ? null : _options?.ClientSigningKey?.KeyId;
            if (signingKeyId is not null &&
                (_options is null || _options.GetClientSigningKey(signingKeyId, out bool found) is null || !found))
            {
                throw new OAuthException("The signing key used to start this login is no longer configured.");
            }

            string[]? requestedScopes = scopes is null ? null : [.. scopes];
            requestedScopes ??= savedScope?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            requestedScopes ??= _options is null ? null : [.. _options.GetRequestedScopes()];
            requestedScopes ??= [.. DefaultScopes];
            string scopeString = string.Join(" ", requestedScopes.Where(s => !string.IsNullOrEmpty(s)));

            if (clientId == "http://localhost")
            {
                clientId = QueryHelpers.AddQueryString(clientId, "scope", scopeString);
            }

            OidcClient oidcClient = GetOrCreateOidcClient(
                proofKey: proofKey,
                authority: expectedAuthority,
                clientId: clientId,
                scopes: requestedScopes,
                signingKeyId: signingKeyId,
                loginGeneration: loginGeneration,
                nonces: nonces,
                tokenResponse: tokenResponse);

            LoginResult loginResult = await oidcClient.ProcessResponseAsync(callbackData, authorizeState, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (loginResult.IsError)
            {
                Logger.OAuthLoginFailed(_logger, correlationId, loginResult.Error, loginResult.ErrorDescription);
                return null;
            }

            if (!DPoPTokenType.Equals(loginResult.TokenResponse.TokenType, StringComparison.OrdinalIgnoreCase))
            {
                throw new OAuthException($"Authorization server issued a '{loginResult.TokenResponse.TokenType}' token, not a DPoP bound token.");
            }

            if (loginResult.TokenResponse.DPoPNonce is null)
            {
                throw new OAuthException("login result has no dPoP nonce");
            }

            (Did did, DateTimeOffset? expiresOn, string effectiveScope) = ValidateTokenResponse(
                subject: tokenResponse.Subject,
                grantedScope: tokenResponse.Scope,
                expiresIn: tokenResponse.ExpiresIn,
                correlationId: correlationId);

            Uri service;
            if (expectedDid is not null)
            {
                if (did != expectedDid)
                {
                    throw new OAuthException("The authorization response identifies a different account.");
                }

                service = expectedService ?? throw new OAuthException("The expected PDS is missing from the login state.");
            }
            else
            {
                (Uri resolvedService, Uri resolvedAuthority) = await CreateIdentityValidator().ResolveSubject(did, expectedService, cancellationToken).ConfigureAwait(false);
                if ((expectedService is not null && expectedService != resolvedService) ||
                    !string.Equals(
                        OAuthIdentityValidator.GetIssuerIdentifier(expectedAuthority),
                        OAuthIdentityValidator.GetIssuerIdentifier(resolvedAuthority),
                        StringComparison.Ordinal))
                {
                    throw new OAuthException("The authorized account's PDS or authorization server does not match the login.");
                }

                DiscoveryDocumentResponse metadata = await GetAuthorizationMetadata(resolvedAuthority, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(metadata.Issuer, expectedIssuer, StringComparison.Ordinal))
                {
                    throw new OAuthException("The account's authorization server issuer does not match the login.");
                }

                service = resolvedService;
            }

            WarnOnScopesNotGranted(requestedScopes, effectiveScope, correlationId);

            Logger.OAuthLoginCompleted(_logger, correlationId);

            return new(
                service,
                loginResult.AccessToken,
                loginResult.RefreshToken,
                proofKey,
                loginResult.TokenResponse.DPoPNonce,
                did,
                expiresOn)
            {
                OAuthClientId = clientId,
                RequestedScope = scopeString,
                GrantedScope = effectiveScope,
                ClientSigningKeyId = signingKeyId,
                DPoPNonces = nonces.Snapshot
            };
        }
        finally
        {
            ClearLoginState(loginGeneration);
        }
    }

    /// <summary>
    /// Discards the state of the processed login if it is still installed.
    /// </summary>
    /// <param name="loginGeneration">The identity of the installed login being processed.</param>
    /// <remarks>
    /// <para>
    ///   The state is discarded as a set. Clearing only the proof key would leave the authorize state, and its single use
    ///   PKCE code verifier, available to a subsequent call which has no proof key to bind a token to.
    /// </para>
    /// </remarks>
    private void ClearLoginState(object? loginGeneration)
    {
        lock (_stateLock)
        {
            if (!ReferenceEquals(_loginGeneration, loginGeneration))
            {
                return;
            }

            _loginGeneration = null;
            _correlationId = Guid.Empty;
            _proofKey = null;
            _authorizeState = null;
            _expectedAuthority = null;
            _expectedService = null;
            _expectedDid = null;
            _expectedIssuer = null;
            _stateExtraProperties = null;
            _loginClientId = null;
            _loginRequestedScope = null;
            _loginSigningKeyId = null;
            _loginNonces = null;

            ClearOidcClient();
        }
    }

    private void ClearOidcClient()
    {
        _oidcClient = null;
        _oidcClientProofKey = null;
        _oidcClientSigningKeyId = null;
        _oidcClientAuthority = null;
    }

    /// <summary>
    /// Creates an identity resolver using the same protected transport as OAuth exchanges.
    /// </summary>
    private OAuthIdentityValidator CreateIdentityValidator() =>
        new(
            configureClient: _clientConfigurationHandler,
            createHandler: _innerFactoryHandler,
            plcDirectory: PlcDirectory,
            loggerFactory: _loggerFactory,
            maximumResponseSize: MaximumResponseSize,
            maximumWellKnownResponseSize: MaximumWellKnownResponseSize,
            maximumHandleResolutionRedirects: MaximumHandleResolutionRedirects,
            restrictHandleResolutionRedirectsToSameOrigin: RestrictHandleResolutionRedirectsToSameOrigin,
            allowInsecureProtocols: _options?.AllowInsecureProtocolsOnTheWire == true);

    internal void WarnOnScopesNotGranted(IEnumerable<string> requestedScopes, string? grantedScopes, Guid correlationId)
    {
        if (grantedScopes is null || grantedScopes.StartsWith("ref:", StringComparison.Ordinal))
        {
            return;
        }

        string[] granted = grantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Permission sets can be expanded into granular grants, so their include: strings cannot be compared literally.
        foreach (string requestedScope in requestedScopes.Where(s =>
            !string.IsNullOrEmpty(s) &&
            !s.StartsWith("include:", StringComparison.Ordinal) &&
            !granted.Contains(s, StringComparer.Ordinal)))
        {
            Logger.OAuthScopeNotGranted(_logger, correlationId, requestedScope, grantedScopes);
        }
    }

    /// <summary>
    /// Warns when a granted space authority may be changed by query-parameter decoding.
    /// </summary>
    /// <param name="grantedScopes">The effective granted scope string.</param>
    /// <param name="subject">The authenticated account's DID.</param>
    /// <param name="correlationId">The correlation identifier for the token exchange.</param>
    private void WarnOnSpaceScopeAuthorityEncoding(string grantedScopes, string subject, Guid correlationId)
    {
        if (!_logger.IsEnabled(LogLevel.Warning))
        {
            return;
        }

        string decodedSubject = WebUtility.UrlDecode(subject);
        foreach (string scope in grantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!scope.StartsWith("space:", StringComparison.Ordinal))
            {
                continue;
            }

            int queryStart = scope.IndexOf('?', StringComparison.Ordinal);
            if (queryStart < 0)
            {
                continue;
            }

            foreach (string parameter in scope[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = parameter.IndexOf('=', StringComparison.Ordinal);
                if (equals < 0 || !string.Equals(WebUtility.UrlDecode(parameter[..equals]), "authority", StringComparison.Ordinal))
                {
                    continue;
                }

                string authority = parameter[(equals + 1)..];
                string decodedAuthority = WebUtility.UrlDecode(authority);
                bool unprotectedDid = Did.TryParse(authority, out _) && ContainsUnprotectedPercentEscape(authority);
                bool decodedSelf = !string.Equals(subject, decodedSubject, StringComparison.Ordinal) &&
                    string.Equals(decodedAuthority, decodedSubject, StringComparison.Ordinal);

                if (unprotectedDid || decodedSelf)
                {
                    Logger.OAuthSpaceScopeAuthorityEncoding(_logger, authority, correlationId);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Detects percent escapes that are not protected as literal percent signs in a query parameter.
    /// </summary>
    /// <param name="value">The encoded query parameter value.</param>
    /// <returns><see langword="true"/> if an unprotected escape is present; otherwise, <see langword="false"/>.</returns>
    private static bool ContainsUnprotectedPercentEscape(string value)
    {
        for (int i = 0; i < value.Length - 2; i++)
        {
            if (value[i] == '%' &&
                char.IsAsciiHexDigit(value[i + 1]) &&
                char.IsAsciiHexDigit(value[i + 2]) &&
                (value[i + 1] != '2' || value[i + 2] != '5'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Processes the login response received from the client URI generated from CreateOAuth2StartUri().
    /// </summary>
    /// <param name="state">The state the needs to be hold between starting the authorize request and the response.</param>
    /// <param name="callbackData">The data returned to the callback URI</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="state"/> is <see langword="null"/>.</exception>
    /// <exception cref="OAuthException">Thrown when the internal state of this instance is faulty.</exception>
    public async Task<DPoPAccessCredentials?> ProcessOAuth2Response(OAuthLoginState state, string callbackData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        State = state;

        return await ProcessOAuth2LoginResponse(callbackData, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Prepares a logout URL for an interactive logout.
    /// </summary>
    /// <param name="credentials">The credentials to logout from.</param>
    /// <param name="authority">The expected authority URI.</param>
    /// <param name="clientId">The client ID for the application. If <see langword="null"/> will be taken from the configured OAuthOptions.</param>
    /// <param name="returnUri">The redirect URI where the oauth server should respond back to.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="credentials"/> or <paramref name="authority"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="clientId"/> is <see langword="null"/> or white space and no default <see cref="OAuthOptions.ClientId" /> has been set on <see cref="OAuthOptions"/>.</exception>
    /// <remarks>
    /// <para>
    ///   No <c>id_token_hint</c> is sent. The agent holds an access token rather than an ID token, and the hint travels in the
    ///   query string of an address handed to a browser, so sending it would write a live token into the address bar, the
    ///   browser history, the authorization server's logs and any <c>Referer</c> header the logout page goes on to send.
    /// </para>
    /// <para>
    ///   The login state of this instance is left untouched. Building a logout address is not a login, and overwriting the
    ///   proof key or authority would leave a login prepared on this instance holding a proof key its authorize state was
    ///   never bound to.
    /// </para>
    /// </remarks>
    internal async Task<Uri> BuildOAuth2LogoutUri(
        DPoPAccessCredentials credentials,
        Uri authority,
        string? clientId = null,
        Uri? returnUri = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(authority);

        clientId ??= _options?.ClientId;
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

        OidcClient oidcClient = GetOrCreateOidcClient(credentials.DPoPProofKey, authority, clientId, returnUri);

        string logoutUri = await oidcClient.PrepareLogoutAsync(
            new LogoutRequest(),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new Uri(logoutUri);
    }

    /// <summary>
    /// Refreshes tokens from the OidcClient
    /// </summary>
    /// <param name="refreshCredential">The refresh credential to use.</param>
    /// <param name="authority">The authority to refresh the tokens against.</param>
    /// <param name="clientId">The client identifier.</param>
    /// <param name="scopes">Any scopes to be requested when refreshing the credentials.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="refreshCredential"/>, the refresh credential's service, or <paramref name="authority"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the <paramref name="refreshCredential"/>'s refresh token is <see langword="null"/> or white space.</exception>
    /// <exception cref="CredentialException">Thrown when <paramref name="refreshCredential"/> was not issued via OAuth.</exception>
    /// <exception cref="OAuthException">Thrown when an error was returned from the refresh operation, or validation of the issued tokens has failed.</exception>
    public async Task<DPoPAccessCredentials?> RefreshCredentials(
        DPoPRefreshCredential refreshCredential,
        Uri authority,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        CancellationToken cancellationToken = default)
    {
        return await RefreshCredentialsCore(
            refreshCredential: refreshCredential,
            authority: authority,
            tokenResponse: new TokenResponseCapture(),
            clientId: clientId,
            scopes: scopes,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refreshes OAuth credentials while recording whether the token request entered the transport.
    /// </summary>
    internal async Task<DPoPAccessCredentials?> RefreshCredentialsCore(
        DPoPRefreshCredential refreshCredential,
        Uri authority,
        TokenResponseCapture tokenResponse,
        string? clientId = null,
        IEnumerable<string>? scopes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(refreshCredential);
        ArgumentNullException.ThrowIfNull(refreshCredential.Service);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshCredential.RefreshToken);
        if (refreshCredential.AuthenticationType != AuthenticationType.OAuth)
        {
            throw new CredentialException(refreshCredential);
        }

        ArgumentNullException.ThrowIfNull(authority);

        string[]? requestedScopes = scopes is null ? null : [.. scopes];
        requestedScopes ??= refreshCredential.RequestedScope?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        requestedScopes ??= _options is null ? null : [.. _options.GetRequestedScopes()];
        requestedScopes ??= [.. DefaultScopes];

        string scopeString = string.Join(" ", requestedScopes.Where(s => !string.IsNullOrEmpty(s)));

        clientId ??= refreshCredential.OAuthClientId ?? _options?.ClientId;

        ArgumentNullException.ThrowIfNull(clientId);

        // Special case the client ID if it matches localhost to add the desired scope as query string parameters.
        // See Localhost Client Development at https://atproto.com/specs/oauth#clients.
        if (clientId == "http://localhost")
        {
            clientId = QueryHelpers.AddQueryString(clientId, "scope", scopeString);
        }

        DPoPNonceStore nonces = ((IOriginBoundDPoPCredential)refreshCredential).NonceStore;

        OidcClientOptions oidcOptions = new()
        {
            ClientId = clientId,
            Authority = authority.GetLeftPart(UriPartial.Authority),
            Scope = scopeString,
            LoadProfile = false,
            DisablePushedAuthorization = false,
            LoggerFactory = _loggerFactory,
            HttpClientFactory = (oidcOptions) =>
            {
                HttpClient httpClient = new(
                    handler: new OAuthProofTokenHandler(
                        proofKey: refreshCredential.DPoPProofKey,
                        nonces: nonces,
                        assertionFactory: oidcOptions.GetClientAssertionAsync,
                        innerHandler: new TokenResponseCapturingHandler(tokenResponse, _innerFactoryHandler(), MaximumResponseSize),
                        maximumResponseSize: MaximumResponseSize),
                    disposeHandler: true);
                return _clientConfigurationHandler(httpClient);
            }
        };

        ConfigureOidcDiscovery(oidcOptions, authority);
        oidcOptions.ConfigureDPoP(refreshCredential.DPoPProofKey);
        string? signingKeyId = ConfigureClientAssertion(oidcOptions, clientId, authority, refreshCredential.ClientSigningKeyId);

        Guid correlationId = Guid.NewGuid();

        using (_logger.BeginScope($"OAuthClient refresh correlation {correlationId}"))
        {
            Logger.OAuthClientRefreshCalled(_logger, refreshCredential.Service, authority);

            using (HttpClient discoveryClient = oidcOptions.HttpClientFactory(oidcOptions))
            {
                DiscoveryDocumentResponse metadata = await GetAuthorizationMetadata(
                    httpClient: discoveryClient,
                    authority: authority,
                    policy: oidcOptions.Policy.Discovery,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                oidcOptions.ProviderInformation = CreateProviderInformation(metadata);
            }

            OidcClient client = new(oidcOptions);
            RefreshTokenResult refreshResult = await client.RefreshTokenAsync(
                refreshToken: refreshCredential.RefreshToken,
                backChannelParameters: null,
                scope: scopeString,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (refreshResult.IsError)
            {
                tokenResponse.Error = refreshResult.Error;
                tokenResponse.ErrorDescription = refreshResult.ErrorDescription;
                Logger.OAuthClientRefreshFailedByAuthority(_logger, refreshResult.Error, refreshResult.ErrorDescription);

                return null;
            }
            else
            {
                if (!DPoPTokenType.Equals(tokenResponse.TokenType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new OAuthException($"Authorization server issued a '{tokenResponse.TokenType}' token, not a DPoP bound token.");
                }

                if (string.IsNullOrWhiteSpace(refreshResult.AccessToken) || string.IsNullOrWhiteSpace(refreshResult.RefreshToken))
                {
                    throw new OAuthException("Token response does not contain usable access and refresh tokens.");
                }

                (Did did, DateTimeOffset? expiresOn, string effectiveScope) = ValidateTokenResponse(
                    subject: tokenResponse.Subject,
                    grantedScope: tokenResponse.Scope,
                    expiresIn: tokenResponse.ExpiresIn,
                    correlationId: correlationId);

                WarnOnScopesNotGranted(requestedScopes, effectiveScope, correlationId);

                Logger.OAuthClientRefreshSucceeded(_logger, authority);

                DPoPAccessCredentials refreshed = new(
                    refreshCredential.Service,
                    refreshResult.AccessToken,
                    refreshResult.RefreshToken,
                    refreshCredential.DPoPProofKey,
                    refreshCredential.DPoPNonce,
                    did,
                    expiresOn)
                {
                    OAuthClientId = clientId,
                    RequestedScope = scopeString,
                    GrantedScope = effectiveScope,
                    ClientSigningKeyId = signingKeyId
                };
                ((IOriginBoundDPoPCredential)refreshed).NonceStore = nonces;

                return refreshed;
            }
        }
    }

    /// <summary>
    /// Opens a browser to the specified <paramref name="uri"/>
    /// </summary>
    /// <param name="uri">The uri to open.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="uri"/> is relative, or its scheme is not <c>http</c> or <c>https</c>.</exception>
    /// <remarks>
    /// <para>
    ///   On Windows <paramref name="uri"/> is handed to the shell, and on Linux and macOS to <c>xdg-open</c> and <c>open</c>,
    ///   all three of which launch whichever handler is registered for the scheme rather than a browser specifically. A login
    ///   flow builds its address from the authorization endpoint of a discovered authorization server, so an application which
    ///   turns discovery validation off could otherwise reach an arbitrary registered protocol handler from nothing more than
    ///   a hostile handle. Only <c>http</c> and <c>https</c> are opened.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Vulnerability", "S4036:OS commands should not rely on PATH resolution", Justification = "Browser opening is platform-specific and relies on system commands, which may be installed anywhere.")]
    public static void OpenBrowser(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException("Uri must be absolute.", nameof(uri));
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.Ordinal) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Uri scheme '{uri.Scheme}' is not opened, only http and https are.", nameof(uri));
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.ToString(),
                UseShellExecute = true
            });
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            Process.Start("xdg-open", uri.ToString());
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            Process.Start("open", uri.ToString());
        }
    }

    /// <summary>
    /// Validates the identity, granted scope, and optional lifetime reported by an OAuth token endpoint.
    /// </summary>
    /// <param name="subject">The account DID returned in <c>sub</c>.</param>
    /// <param name="grantedScope">The scope returned by the token endpoint.</param>
    /// <param name="expiresIn">The lifetime returned by the token endpoint, in seconds.</param>
    /// <param name="correlationId">The correlation identifier used in logging.</param>
    /// <returns>The account DID, calculated expiry if provided, and granted scope.</returns>
    /// <exception cref="OAuthException">The response lacks a valid account DID or scope, or has an invalid lifetime.</exception>
    internal (Did did, DateTimeOffset? expiresOn, string grantedScope) ValidateTokenResponse(
        string? subject,
        string? grantedScope,
        long? expiresIn,
        Guid correlationId)
    {
        if (string.IsNullOrWhiteSpace(subject) || !Did.TryParse(subject, out Did? did))
        {
            throw new OAuthException("Token response does not contain a valid sub.");
        }

        if (string.IsNullOrWhiteSpace(grantedScope) ||
            (!grantedScope.StartsWith("ref:", StringComparison.Ordinal) &&
             !grantedScope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains("atproto", StringComparer.Ordinal)))
        {
            Logger.OAuthTokenScopeDoesNotContainAtProtoOrBeginWithReference(_logger, correlationId);
            throw new OAuthException("Token response scope does not contain atproto or begin with ref:.");
        }

        DateTimeOffset? expiresOn = null;
        if (expiresIn is not null)
        {
            if (expiresIn < 0)
            {
                throw new OAuthException("Token response expires_in is negative.");
            }

            try
            {
                expiresOn = _timeProvider.GetUtcNow().AddSeconds(expiresIn.Value);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                throw new OAuthException("Token response expires_in is outside the supported range.", exception);
            }
        }

        WarnOnSpaceScopeAuthorityEncoding(grantedScope, subject, correlationId);

        return (did, expiresOn, grantedScope);
    }

    /// <summary>
    /// Builds the <see cref="OidcClientOptions"/> for a request signed with the specified <paramref name="proofKey"/>.
    /// </summary>
    /// <param name="proofKey">The DPoP proof key the request is to be signed with.</param>
    /// <param name="authority">The authorization server the request is to be made against.</param>
    /// <param name="clientId">The client ID.</param>
    /// <param name="returnUri">The redirect uri, if the flow needs one.</param>
    /// <param name="scopes">The scopes to request, if any.</param>
    /// <param name="signingKeyId">The signing key ID retained for this login, if any.</param>
    /// <param name="nonces">The nonce state for this login, if available.</param>
    /// <param name="tokenResponse">The captured token response values, if requested.</param>
    /// <returns>The <see cref="OidcClientOptions"/> to build an <see cref="OidcClient"/> from.</returns>
    /// <remarks>
    /// <para>
    ///   The proof key and authority are taken as parameters rather than read from the instance fields, so that the options,
    ///   the proof token handler they install, and the caller's view of which login is being processed all describe the same
    ///   key. Reading the fields would let a login starting on another thread change the key the handler signs with after
    ///   the options have already captured a different one.
    /// </para>
    /// </remarks>
    private OidcClientOptions BuildOidcClientOptions(
        string proofKey,
        Uri authority,
        string? clientId = null,
        Uri? returnUri = null,
        IEnumerable<string>? scopes = null,
        string? signingKeyId = null,
        DPoPNonceStore? nonces = null,
        TokenResponseCapture? tokenResponse = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(proofKey);
        ArgumentNullException.ThrowIfNull(authority);
        nonces ??= new();

        OidcClientOptions oidcOptions = new()
        {
            Authority = authority.GetLeftPart(UriPartial.Authority),
            LoadProfile = false,
            DisablePushedAuthorization = false,
            LoggerFactory = _loggerFactory,
            HttpClientFactory = (oidcOptions) =>
            {
                HttpMessageHandler innerHandler = _innerFactoryHandler();
                if (tokenResponse is not null)
                {
                    innerHandler = new TokenResponseCapturingHandler(tokenResponse, innerHandler, MaximumResponseSize);
                }

                HttpClient httpClient = new(
                    handler: new OAuthProofTokenHandler(
                        proofKey: proofKey,
                        nonces: nonces,
                        assertionFactory: oidcOptions.GetClientAssertionAsync,
                        innerHandler: innerHandler,
                        maximumResponseSize: MaximumResponseSize),
                    disposeHandler: true);
                return _clientConfigurationHandler(httpClient);
            }
        };

        if (clientId is not null)
        {
            oidcOptions.ClientId = clientId;
            ConfigureClientAssertion(oidcOptions, clientId, authority, signingKeyId);
        }

        if (returnUri is not null)
        {
            oidcOptions.RedirectUri = returnUri.ToString();
        }

        if (scopes is not null)
        {
            string scopeString = string.Join(" ", scopes.Where(s => !string.IsNullOrEmpty(s)));
            oidcOptions.Scope = scopeString;
        }

        ConfigureOidcDiscovery(oidcOptions, authority);
        oidcOptions.ConfigureDPoP(proofKey);

        return oidcOptions;
    }

    /// <summary>
    /// Configures <paramref name="oidcOptions"/> to authenticate with a JWT client assertion when a client signing key is configured.
    /// </summary>
    /// <param name="oidcOptions">The options to configure.</param>
    /// <param name="clientId">The client ID the assertion is issued for.</param>
    /// <param name="authority">The authorization server the assertion is for.</param>
    /// <param name="signingKeyId">
    /// The identifier of the key the session started with, or <see langword="null"/> to use the active client signing key.
    /// </param>
    /// <returns>The identifier of the key the assertion is signed with, or <see langword="null"/> if no assertion is configured.</returns>
    /// <remarks>
    /// <para>
    ///   The assertion is created by a callback rather than once, so each pushed authorization, token and refresh request,
    ///   including a retry after a DPoP nonce challenge, carries a fresh <c>jti</c>. Localhost development client IDs are
    ///   always public clients, so they never carry an assertion.
    /// </para>
    /// <para>
    ///   A <paramref name="signingKeyId"/> which matches no configured key fails locally rather than silently
    ///   authenticating an existing session with a different key.
    /// </para>
    /// </remarks>
    internal string? ConfigureClientAssertion(OidcClientOptions oidcOptions, string clientId, Uri authority, string? signingKeyId = null)
    {
        if (clientId.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        OAuthClientSigningKey? signingKey = _options?.GetClientSigningKey(signingKeyId, out _);
        if (signingKeyId is not null && (signingKey is null || !string.Equals(signingKey.KeyId, signingKeyId, StringComparison.Ordinal)))
        {
            throw new OAuthException("The signing key used to start this session is no longer configured.");
        }

        if (signingKey is null)
        {
            return null;
        }

        oidcOptions.GetClientAssertionAsync = () => Task.FromResult(new ClientAssertion
        {
            Type = OAuthClientSigningKey.JwtBearerClientAssertionType,
            Value = signingKey.CreateClientAssertion(
                clientId: clientId,
                authority: authority,
                now: _timeProvider.GetUtcNow(),
                clockSkew: _options?.ClientAssertionClockSkew ?? OAuthOptions.DefaultClientAssertionClockSkew)
        });

        return signingKey.KeyId;
    }

    /// <summary>
    /// Gets the cached <see cref="OidcClient"/> if it was built for the specified <paramref name="proofKey"/> and
    /// <paramref name="authority"/>, otherwise builds a new one and caches it.
    /// </summary>
    /// <param name="proofKey">The DPoP proof key the request is to be signed with.</param>
    /// <param name="authority">The authorization server the request is to be made against.</param>
    /// <param name="clientId">The client ID.</param>
    /// <param name="returnUri">The redirect uri, if the flow needs one.</param>
    /// <param name="scopes">The scopes to request, if any.</param>
    /// <param name="signingKeyId">The signing key ID retained for this login, if any.</param>
    /// <param name="loginGeneration">The identity of the installed login being processed, if any.</param>
    /// <param name="nonces">The nonce state restored for this login, if available.</param>
    /// <param name="tokenResponse">The captured token response values, if requested.</param>
    /// <returns>An <see cref="OidcClient"/> configured for the specified <paramref name="proofKey"/> and <paramref name="authority"/>.</returns>
    /// <remarks>
    /// <para>
    ///   A cached client is reused only when it was built for the same key and authority. Reusing one built for a different
    ///   login would sign the token request with that login's key, so the issued token would be bound to a key the returned
    ///   credentials do not carry and every request made with them would be rejected. A token exchange uses a fresh client
    ///   so its response metadata is captured for that exchange rather than shared with another operation.
    /// </para>
    /// </remarks>
    private OidcClient GetOrCreateOidcClient(
        string proofKey,
        Uri authority,
        string? clientId = null,
        Uri? returnUri = null,
        IEnumerable<string>? scopes = null,
        string? signingKeyId = null,
        object? loginGeneration = null,
        DPoPNonceStore? nonces = null,
        TokenResponseCapture? tokenResponse = null)
    {
        lock (_stateLock)
        {
            if (tokenResponse is null &&
                _oidcClient is not null &&
                string.Equals(_oidcClientProofKey, proofKey, StringComparison.Ordinal) &&
                _oidcClientAuthority == authority &&
                string.Equals(_oidcClientSigningKeyId, signingKeyId, StringComparison.Ordinal))
            {
                return _oidcClient;
            }

            OidcClient oidcClient = new(BuildOidcClientOptions(
                proofKey: proofKey,
                authority: authority,
                clientId: clientId,
                returnUri: returnUri,
                scopes: scopes,
                signingKeyId: signingKeyId,
                nonces: nonces,
                tokenResponse: tokenResponse));

            // An older exchange can reach this point after another login has replaced it. It can use its own client,
            // but must not leave that client's private key cached on the instance.
            if (ReferenceEquals(_loginGeneration, loginGeneration))
            {
                _oidcClient = oidcClient;
                _oidcClientProofKey = proofKey;
                _oidcClientAuthority = authority;
                _oidcClientSigningKeyId = signingKeyId;
            }

            return oidcClient;
        }
    }
}
