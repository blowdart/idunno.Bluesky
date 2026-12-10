// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto.Authentication.Models;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates a session on a PDS created by a handle/password login.
/// </summary>
public record Session
{
    internal Session(CreateSessionResponse createSessionResponse)
    {
        ArgumentNullException.ThrowIfNull(createSessionResponse);

        Handle = createSessionResponse.Handle;
        Did = createSessionResponse.Did;
        DidDoc = createSessionResponse.DidDoc;
        Active = createSessionResponse.Active;

        // Attempting to avoid the trimming errors with enum use
        // See https://github.com/dotnet/runtime/issues/114307
        StatusValue = createSessionResponse.Status;

        AccessJwt = createSessionResponse.AccessJwt;
        RefreshJwt = createSessionResponse.RefreshJwt;
        Email = createSessionResponse.Email;
        EmailConfirmed = createSessionResponse.EmailConfirmed;
        EmailAuthFactor = createSessionResponse.EmailAuthFactor;
    }

    internal Session(RefreshSessionResponse refreshSessionResponse)
    {
        ArgumentNullException.ThrowIfNull(refreshSessionResponse);

        Handle = refreshSessionResponse.Handle;
        Did = refreshSessionResponse.Did;
        DidDoc = refreshSessionResponse.DidDoc;
        Active = refreshSessionResponse.Active;
        StatusValue = refreshSessionResponse.Status;
        AccessJwt = refreshSessionResponse.AccessJwt;
        RefreshJwt = refreshSessionResponse.RefreshJwt;
    }

    internal Session(GetSessionResponse getSessionResponse, AccessCredentials accessCredentials)
    {
        ArgumentNullException.ThrowIfNull(getSessionResponse);

        Handle = getSessionResponse.Handle;
        Did = getSessionResponse.Did;
        DidDoc = getSessionResponse.DidDoc;
        Active = getSessionResponse.Active;

        StatusValue = getSessionResponse.Status;

        AccessJwt = accessCredentials.AccessToken;
        RefreshJwt = accessCredentials.RefreshToken;
        Email = getSessionResponse.Email;
        EmailConfirmed = getSessionResponse.EmailConfirmed;
        EmailAuthFactor = getSessionResponse.EmailAuthFactor;
    }

    // Written as a switch over strings rather than an enum parse to avoid the trimming errors with enum use.
    // See https://github.com/dotnet/runtime/issues/114307.
    private static AccountStatus? ParseAccountStatus(string? status)
    {
        if (status is null)
        {
            return null;
        }

        return status.ToUpperInvariant() switch
        {
            "TAKENDOWN" => AccountStatus.Takendown,
            "SUSPENDED" => AccountStatus.Suspended,
            "DEACTIVATED" => AccountStatus.Deactivated,
            "DELETED" => AccountStatus.Deleted,
            "THROTTLED" => AccountStatus.Throttled,
            _ => AccountStatus.Unknown
        };
    }

    /// <summary>
    /// The <see cref="AtProto.Handle">Handle</see> the session belongs to.
    /// </summary>
    public Handle Handle { get; init; }

    /// <summary>
    /// The <see cref="AtProto.Did">Did</see> the newly created session belongs to.
    /// </summary>
    public Did Did { get; init; }

    /// <summary>
    /// The <see cref="DidDocument">DidDocument</see> for the <see cref="Did"/> that the session belongs to.
    /// </summary>
    public DidDocument? DidDoc { get; init; }

    /// <summary>
    /// A flag indicating whether the account associated with the session is active.
    /// </summary>
    public bool? Active { get; init; }

    /// <summary>
    /// If <see cref="Active"/> is <see langword="false"/>, a possible reason the account is inactive.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set has no known wire representation.</exception>
    /// <remarks>
    /// <para>If <see cref="Active"/> and no status is supplied, then the host makes no claim for why the repository is no longer being hosted.</para>
    /// <para>Unrecognized statuses are represented by <see cref="AccountStatus.Unknown"/> and retained in <see cref="StatusValue"/>.</para>
    /// </remarks>
    [JsonIgnore]
    [JsonPropertyName("statusProjection")]
    public AccountStatus? Status
    {
        get => ParseAccountStatus(StatusValue);
        init => StatusValue = value is null ? null : AccountStatusConverter.ToWireValue(value.Value);
    }

    /// <summary>Gets the service's original account status, including unrecognized values.</summary>
    [JsonPropertyName("status")]
    public string? StatusValue { get; init; }

    /// <summary>
    /// The opaque access token for the session, named after the protocol's <c>accessJwt</c> field.
    /// </summary>
    public string AccessJwt { get; init; }

    /// <summary>
    /// The opaque refresh token for the session, named after the protocol's <c>refreshJwt</c> field.
    /// </summary>
    public string RefreshJwt { get; init; }

    /// <summary>
    /// The email associated with <see cref="Handle">Handle</see> the session belongs to.
    /// </summary>
    public string? Email { get; init; }

    /// <summary>
    /// A flag indicating whether the <see cref="Email"/> is confirmed or not.
    /// </summary>
    public bool? EmailConfirmed { get; init; }

    /// <summary>
    /// A flag indicating whether the session required an email based authentication token.
    /// </summary>
    public bool? EmailAuthFactor { get; init; }

    /// <summary>
    /// Creates <see cref="AccessCredentials"/> from the session's tokens and <paramref name="service"/>.
    /// </summary>
    /// <param name="service">The service <see cref="Uri"/> the credential was issued from.</param>
    /// <param name="authenticationType">The type of authentication that was used to acquire the credentials.</param>
    /// <returns>An <see cref="AccessCredentials"/> instance.</returns>
    public AccessCredentials ToAccessCredentials(Uri service, AuthenticationType authenticationType = AuthenticationType.Unknown)
    {
        return new AccessCredentials(service, authenticationType, AccessJwt, RefreshJwt, Did);
    }

    /// <summary>
    /// Creates an <see cref="AccessTokenCredential"/> from the session's access token.
    /// </summary>
    /// <param name="service">The service <see cref="Uri"/> the credential was issued from.</param>
    /// <returns>An <see cref="AccessTokenCredential"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> is <see langword="null"/>.</exception>
    public AccessTokenCredential ToAccessTokenCredential(Uri service)
    {
        ArgumentNullException.ThrowIfNull(service);

        return new AccessTokenCredential(service, Did, AccessJwt);
    }
}