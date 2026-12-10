// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Authentication;

/// <summary>
/// Properties for a credential that has an opaque access token.
/// </summary>
public interface IAccessCredential
{
    /// <summary>
    /// Gets the opaque access token to use when making authenticated access requests.
    /// </summary>
    public string AccessToken { get; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> the <see cref="AccessToken"/> expires on.
    /// </summary>
    /// <remarks>
    /// <para>This value is supplied by the authentication response; it is not read from the opaque access token.</para>
    /// </remarks>
    public DateTimeOffset ExpiresOn { get; }

    /// <summary>
    /// Gets a value indicating whether the access token is expired.
    /// </summary>
    public bool IsExpired => IsExpiredAt(TimeProvider.System);

    /// <summary>
    /// Determines whether the access token is expired using the specified time provider.
    /// </summary>
    /// <param name="timeProvider">The time provider used to get the current time.</param>
    /// <returns><see langword="true"/> if the access token has expired; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException">The time provider is <see langword="null"/>.</exception>
    public bool IsExpiredAt(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        return timeProvider.GetUtcNow() >= ExpiresOn;
    }

    /// <summary>
    /// Gets the <see cref="AtProto.Did"/> the access token was issued for.
    /// </summary>
    public Did? Did { get; }
}