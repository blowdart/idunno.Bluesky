// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates the credentials and supporting values necessary to call an authenticated API.
/// </summary>
public class AccessCredentials : RefreshCredential, IAccessCredential
{
#if NET9_0_OR_GREATER
    private readonly Lock _accessCredentialsLock = new();
#else
    private readonly object _accessCredentialsLock = new();
#endif

    private string _accessToken;

    /// <summary>
    /// Initializes a new instance of the <see cref="AccessCredentials"/> class.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service the credentials were issued from.</param>
    /// <param name="authenticationType">The type of authentication used to acquire the credentials.</param>
    /// <param name="accessToken">The opaque access token to use when making authenticated access requests.</param>
    /// <param name="refreshToken">A string representation of the token to use when a new access token is required.</param>
    /// <param name="did">The DID supplied by the authentication response, if available.</param>
    /// <param name="expiresOn">The expiry supplied by the authentication response, if available.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="accessToken"/> or <paramref name="refreshToken"/> is <see langword="null"/> or whitespace.
    /// </exception>
    public AccessCredentials(
        Uri service,
        AuthenticationType authenticationType,
        string accessToken,
        string refreshToken,
        Did? did = null,
        DateTimeOffset? expiresOn = null) : base(service, authenticationType, refreshToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        _accessToken = accessToken;
        Did = did;
        ExpiresOn = expiresOn ?? DateTimeOffset.MaxValue;
    }

    /// <summary>
    /// Gets or sets the opaque access token to use when making authenticated access requests.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Thrown when setting the value and the value is <see langword="null"/> or whitespace.
    /// </exception>
    /// <remarks>
    /// <para>
    ///   The token is opaque. Its identity and expiry are supplied separately from the authentication response and are
    ///   not inferred from the token.
    /// </para>
    /// </remarks>
    public string AccessToken
    {
        get
        {
            lock (_accessCredentialsLock)
            {
                return _accessToken;
            }
        }

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            lock (_accessCredentialsLock)
            {
                _accessToken = value;
            }
        }
    }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> the <see cref="AccessToken"/> expires on.
    /// </summary>
    /// <remarks>
    /// <para>If the response does not provide an expiry, <see cref="DateTimeOffset.MaxValue">MaxValue</see> is returned.</para>
    /// <para>
    ///   This value comes from the authentication response and is never inferred from the opaque access token.
    /// </para>
    /// </remarks>
    public DateTimeOffset ExpiresOn
    {
        get
        {
            lock (_accessCredentialsLock)
            {
                return field;
            }
        }

        private set;
    }

    /// <summary>
    /// Gets the <see cref="AtProto.Did"/> supplied by the authentication response, if available.
    /// </summary>
    public Did? Did
    {
        get
        {
            lock (_accessCredentialsLock)
            {
                return field;
            }
        }

        private set;
    }

    /// <summary>
    /// Add authentication headers to the specified <paramref name="httpRequestMessage"/>.
    /// </summary>
    /// <param name="httpRequestMessage">The <see cref="HttpRequestMessage"/> to add authentication headers to.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpRequestMessage"/> is <see langword="null"/>.</exception>
    public override void SetAuthenticationHeaders(HttpRequestMessage httpRequestMessage)
    {
        ArgumentNullException.ThrowIfNull(httpRequestMessage);

        httpRequestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
    }
}
