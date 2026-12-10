// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates the credential to call an authenticated service API.
/// Service credentials only have an access token, and have no refresh token.
/// </summary>
/// <remarks>
/// <para>
///   The access token is treated as an opaque string. It is not parsed, so its audience and expiry are not exposed.
///   Callers that need them should use the audience and expiry they requested; the issuing service may shorten the lifetime.
/// </para>
/// </remarks>
public class ServiceCredential : AtProtoCredential
{
    /// <summary>
    /// Creates a new instance of <see cref="ServiceCredential"/> with the specified <paramref name="accessToken"/>.
    /// </summary>
    /// <param name="service">The <see cref="Uri"/> of the service the credentials were issued from.</param>
    /// <param name="accessToken">The opaque access token to use when making authenticated requests.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="accessToken"/> is <see langword="null"/> or whitespace.</exception>
    public ServiceCredential(Uri service, string accessToken) : base(service, AuthenticationType.Service)
    {
        ArgumentNullException.ThrowIfNull(service);

        AccessToken = accessToken;
    }

    /// <summary>
    /// Gets or sets the opaque access token to use when making authenticated requests.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when setting the value and the value is <see langword="null"/> or whitespace.</exception>
    public string AccessToken
    {
        get => Volatile.Read(ref field);

        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            Volatile.Write(ref field, value);
        }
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