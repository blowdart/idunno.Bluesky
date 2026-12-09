// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates the minimum credentials to call an authenticated API.
/// </summary>
public sealed class AccessTokenCredential : AtProtoCredential, IAccessCredential
{
#if NET9_0_OR_GREATER
    private readonly Lock _accessTokenCredentialLock = new();
#else
    private readonly object _accessTokenCredentialLock = new();
#endif

    private string _accessToken;

    /// <summary>
    /// Creates a new instance of <see cref="AccessTokenCredential"/> with the specified access token and <paramref name="did"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service the credentials were issued from.</param>
    /// <param name="did">The DID supplied by the authentication response.</param>
    /// <param name="accessToken">The opaque access token to use when making authenticated access requests.</param>
    /// <param name="expiresOn">The expiry supplied by the authentication response, if available.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="accessToken"/> is <see langword="null"/> or whitespace.</exception>
    public AccessTokenCredential(Uri service, Did? did, string accessToken, DateTimeOffset? expiresOn = null) : base(service, AuthenticationType.Unknown)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        Did = did;
        ExpiresOn = expiresOn ?? DateTimeOffset.MaxValue;
        _accessToken = accessToken;
    }

    /// <summary>
    /// Gets or sets the opaque access token to use when making authenticated access requests.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when setting the value and the value is <see langword="null"/> or whitespace.</exception>
    public string AccessToken
    {
        get
        {
            lock (_accessTokenCredentialLock)
            {
                return _accessToken;
            }
        }

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            lock (_accessTokenCredentialLock)
            {
                _accessToken = value;
            }
        }
    }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> the access token expires on.
    /// </summary>
    public DateTimeOffset ExpiresOn { get; }

    /// <summary>
    /// Gets the <see cref="AtProto.Did"/> supplied by the authentication response, if available.
    /// </summary>
    public Did? Did { get; }

    /// <summary>
    /// Adds authentication headers to the specified <paramref name="httpRequestMessage"/>.
    /// </summary>
    /// <param name="httpRequestMessage">The <see cref="HttpRequestMessage"/> to add authentication headers to.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpRequestMessage"/> is <see langword="null"/>.</exception>
    public override void SetAuthenticationHeaders(HttpRequestMessage httpRequestMessage)
    {
        ArgumentNullException.ThrowIfNull(httpRequestMessage);

        httpRequestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
    }
}
