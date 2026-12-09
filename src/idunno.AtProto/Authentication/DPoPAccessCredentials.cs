// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient.DPoP;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates the credentials and supporting values necessary to call an authenticated API, with proof of possession.
/// </summary>
public sealed class DPoPAccessCredentials : AccessCredentials, IDPoPBoundCredential, IOriginBoundDPoPCredential
{
    /// <summary>
    /// Gets or sets nonce state shared with refresh requests for this session.
    /// </summary>
    internal DPoPNonceStore NonceStore { get; set; } = new();

    DPoPNonceStore IOriginBoundDPoPCredential.NonceStore { get => NonceStore; set => NonceStore = value; }

    /// <summary>
    /// Gets a snapshot of DPoP nonces keyed by HTTP origin, or restores a saved snapshot during initialization.
    /// </summary>
    /// <remarks>
    /// <para>Persist this alongside the proof key. Older credentials without this property remain usable and collect fresh nonces on demand.</para>
    /// </remarks>
    public IReadOnlyDictionary<string, string> DPoPNonces
    {
        get => NonceStore.Snapshot;
        init
        {
            DPoPNonceStore restored = new();
            restored.Restore(value);
            NonceStore = restored;
        }
    }

    /// <summary>
    /// Gets the effective OAuth client identifier used to obtain these credentials, or <see langword="null"/> for older credentials.
    /// </summary>
    public string? OAuthClientId { get; init; }

    /// <summary>
    /// Gets the space-separated scopes originally requested, or <see langword="null"/> for older credentials.
    /// </summary>
    public string? RequestedScope { get; init; }

    /// <summary>
    /// Gets the scope granted by the authorization server, or <see langword="null"/> for credentials saved without it.
    /// </summary>
    /// <remarks>
    /// <para>Persist this value with the credentials. A requested scope does not establish that it was granted.</para>
    /// </remarks>
    public string? GrantedScope { get; init; }

    /// <summary>
    /// Gets the identifier of the client signing key the session authenticates with, or <see langword="null"/> for a public client or older credentials.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Save this with the session so that, after the client signing key is rotated, refreshing or revoking the session uses
    ///   the key it started with. See <see cref="OAuthOptions.AdditionalClientSigningKeys"/>.
    /// </para>
    /// </remarks>
    public string? ClientSigningKeyId { get; init; }

#if NET9_0_OR_GREATER
    private readonly Lock _dPoPAccessCredentialsLock = new();
#else
    private readonly object _dPoPAccessCredentialsLock = new();
#endif

    private string _dPoPProofKey;
    private string _dPoPNonce;
    private DefaultDPoPProofTokenFactory? _proofTokenFactory;

    /// <summary>
    /// Creates a new instance of <see cref="DPoPAccessCredentials"/> with the specified <paramref name="accessToken"/>, <paramref name="refreshToken"/>,
    /// <paramref name="dPoPProofKey"/> and <paramref name="dPoPNonce"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service the credentials were issued from.</param>
    /// <param name="accessToken">The opaque access token to use when making authenticated access requests.</param>
    /// <param name="refreshToken">A string representation of the refresh token to use when a new access token is required.</param>
    /// <param name="dPoPProofKey">An optional string representation of the DPoP proof key to use when signing requests.</param>
    /// <param name="dPoPNonce">An optional string representation of the DPoP nonce to use when signing requests.</param>
    /// <param name="did">The DID supplied by the authentication response.</param>
    /// <param name="expiresOn">The expiry supplied by the authentication response, if available.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="accessToken"/>, <paramref name="refreshToken"/>, <paramref name="dPoPProofKey"/> or <paramref name="dPoPNonce"/> is <see langword="null"/> or whitespace.
    /// </exception>
    public DPoPAccessCredentials(
        Uri service,
        string accessToken,
        string refreshToken,
        string dPoPProofKey,
        string dPoPNonce,
        Did? did = null,
        DateTimeOffset? expiresOn = null) : base(service, AuthenticationType.OAuth, accessToken, refreshToken, did, expiresOn)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(dPoPProofKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(dPoPNonce);

        _dPoPProofKey = dPoPProofKey;
        _dPoPNonce = dPoPNonce;
        NonceStore.Set(service, dPoPNonce);
    }

    /// <summary>
    /// Gets or sets a string representation of the DPoP proof key to use when signing requests.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when setting the value and the value is <see langword="null"/> or whitespace.</exception>
    public string DPoPProofKey
    {
        get
        {
            lock (_dPoPAccessCredentialsLock)
            {
                return _dPoPProofKey;
            }
        }

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            lock (_dPoPAccessCredentialsLock)
            {
                _dPoPProofKey = value;
                _proofTokenFactory = null;
            }
        }
    }

    /// <summary>
    /// Gets or sets a string representation of the DPoP nonce to use when signing requests.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when setting the value and the value is <see langword="null"/> or whitespace.</exception>
    public string DPoPNonce
    {
        get
        {
            lock (_dPoPAccessCredentialsLock)
            {
                return NonceStore.Get(Service) ?? _dPoPNonce;
            }
        }

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            lock (_dPoPAccessCredentialsLock)
            {
                _dPoPNonce = value;
                NonceStore.Set(Service, value);
            }
        }
    }

    /// <summary>
    /// Add authentication headers to the specified <paramref name="httpRequestMessage"/>.
    /// </summary>
    /// <param name="httpRequestMessage">The <see cref="HttpRequestMessage"/> to add authentication headers to.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpRequestMessage"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The <see cref="AccessCredentials.AccessToken">access token</see> is read once so that the proof token's <c>ath</c>
    ///   claim and the token presented in the authorization header are always bound to the same value.
    /// </para>
    /// <para>
    ///   The proof token factory is cached and rebuilt only when the <see cref="DPoPProofKey"/> changes. Building it imports
    ///   the key, which every request sharing this credential would otherwise pay for whilst holding the lock.
    /// </para>
    /// <para>
    ///   The access token is read before the DPoP lock is taken rather than inside it. This type and its base class guard
    ///   their state with separate locks, and taking one whilst holding the other establishes an ordering between them which
    ///   nothing else enforces.
    /// </para>
    /// </remarks>
    public override void SetAuthenticationHeaders(HttpRequestMessage httpRequestMessage)
    {
        ArgumentNullException.ThrowIfNull(httpRequestMessage);

        string accessToken = AccessToken;

        lock (_dPoPAccessCredentialsLock)
        {
            DPoPProofRequest dPoPProofRequest = new()
            {
                AccessToken = accessToken,
                DPoPNonce = NonceStore.Get(httpRequestMessage.RequestUri!),
                Method = httpRequestMessage.Method.ToString(),
                Url = httpRequestMessage.GetDPoPUrl()
            };

            _proofTokenFactory ??= new DefaultDPoPProofTokenFactory(_dPoPProofKey);
            DPoPProof proofToken = _proofTokenFactory.CreateProofToken(dPoPProofRequest);

            httpRequestMessage.SetDPoPToken(accessToken, proofToken.ProofToken);
        }
    }
}
